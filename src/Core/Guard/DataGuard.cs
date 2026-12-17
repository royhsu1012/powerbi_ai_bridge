using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

        // =====================================================================
        // 資料保護：欄位層級管制
        // =====================================================================

        /// <summary>
        /// 攔截會把敏感「值」送進 AI context 的查詢。
        ///
        /// 前提是一條分界線：欄位的「名稱」不是機密（AI 要靠它寫程式），欄位的「內容」才是。
        /// 所以 /api/schema 照常全開，被管的只有 /api/query 與 /api/dmv 的回傳值。
        ///
        /// 每個欄位是四個等級之一（見 Level）：
        ///   開放       — 只受回傳列數上限管制。
        ///   只能彙總   — 數值（金額）。可用任何數值聚合，但不得逐列取值。
        ///   換成代號   — 可以當分組鍵，值在回傳前換成穩定代號。
        ///   只能計數   — 只准出現在「計數類」函式內，因為那類函式的回傳值必定是數字。
        ///                刻意不含 MAX/MIN/CONCATENATEX —— 對文字欄位 MAX 會直接吐出一個真實的值。
        ///
        /// 為什麼要兩道掃描（CheckQuery + CheckResultColumns）：兩者的盲點互補。
        ///   · 查詢文字掃描抓得到改名／別名（SELECTCOLUMNS(x,"a",[customer_name])），
        ///     因為欄名一定會出現在文字裡；但抓不到整表 EVALUATE（文字裡沒有欄名）。
        ///   · 結果欄位掃描剛好相反：整表 EVALUATE 的結果欄名是 'Table'[Column]，一抓就中。
        /// 少任何一道都有洞。
        /// </summary>
        public static class DataGuard {
            public static bool     Enabled          = false;
            public static string[] DenyColumns      = Array.Empty<string>();
            public static string[] MoneyColumns     = Array.Empty<string>();
            public static int      MaxRowsWithMoney = 100;
            public static string   AuditPath        = "";

            // 明確標記為安全的欄位：優先於 DenyColumns / MoneyColumns。
            // 樣式比對難免誤傷（*owner* 會打到 process_owner），這裡是解法 ——
            // 不必為了一個誤判就把整條樣式拿掉。
            public static string[] AllowColumns     = Array.Empty<string>();

            // 回傳列數的硬上限。由伺服器決定，呼叫端只能更保守。
            //   MaxDetailRows    逐列明細 —— 真實資料，額度要小
            //   MaxAggregateRows 彙總結果 —— 統計量不是資料細節，可以放寬
            public static int      MaxDetailRows    = 50;
            public static int      MaxAggregateRows = 300;

            // 回傳值必定是數字（或是／否）的函式 ——「只能計數」欄位唯一的合法容身處。
            // DISTINCTCOUNT(客戶[名稱]) 回傳的是個數，是結構資訊，該放行；
            // MAX(客戶[名稱]) 回傳一個真實的名稱，不在此列。
            static readonly HashSet<string> CountingFuncs = new(StringComparer.OrdinalIgnoreCase) {
                "COUNTROWS", "COUNT", "COUNTA", "COUNTAX", "COUNTX", "COUNTBLANK",
                "DISTINCTCOUNT", "DISTINCTCOUNTNOBLANK",
                "ISBLANK", "ISEMPTY", "HASONEVALUE", "ISFILTERED", "ISCROSSFILTERED"
            };

            // 數值聚合 ——「只能彙總」欄位的合法容身處：把一整欄收成一個數字的函式。
            // MAX / MIN 可以在這裡，因為數值的極值是統計量（文字欄位不會被歸到這一級，見 Policy）。
            // DIVIDE 與 RANKX 曾經在這份清單裡，那是錯的 —— 它們不是聚合：
            // SELECTCOLUMNS(Sales, "v", DIVIDE(Sales[amount], 1)) 就是逐列把金額原樣取出來。
            static readonly HashSet<string> NumericAggFuncs = new(StringComparer.OrdinalIgnoreCase) {
                "SUM", "SUMX", "AVERAGE", "AVERAGEX", "MIN", "MINX", "MAX", "MAXX",
                "MEDIAN", "MEDIANX", "PERCENTILE.INC", "PERCENTILE.EXC",
                "STDEV.P", "STDEV.S", "VAR.P", "VAR.S",
                "PRODUCT", "PRODUCTX", "GEOMEAN", "GEOMEANX"
            };

            /// <summary>
            /// 欄位名比對前的正規化：忽略大小寫、空白、底線、連字號。
            ///
            /// 為什麼非有不可 —— 同一個語意的欄位在不同資料表裡拼法不同：
            /// Customers[account name] 與 Opportunities[account_name]
            /// 是同一批客戶，逐字比對只擋得住其中一種，另一種整批漏出去。
            /// </summary>
            public static string Norm(string s) {
                if (string.IsNullOrEmpty(s)) return "";
                var sb = new System.Text.StringBuilder(s.Length);
                foreach (char ch in s)
                    if (ch != ' ' && ch != '_' && ch != '-') sb.Append(char.ToLowerInvariant(ch));
                return sb.ToString();
            }

            static readonly Dictionary<string, Regex> _globCache = new();

            /// <summary>把 *foo*bar* 形式的樣式轉成 Regex。比對對象是正規化後的字串。</summary>
            static Regex GlobRegex(string glob) {
                lock (_globCache) {
                    if (_globCache.TryGetValue(glob, out var re)) return re;
                    re = new Regex("^" + string.Join(".*", glob.Split('*').Select(Regex.Escape)) + "$",
                                   RegexOptions.Compiled);
                    _globCache[glob] = re;
                    return re;
                }
            }

            /// <summary>
            /// 清單項目可以是完整欄名，也可以是含 * 的樣式。
            /// 樣式才是主力：大模型的欄位上千個，而且會一直新增 ——
            /// 逐一列舉永遠追不上，而漏掉的那一個不會有人發現。
            /// 第一個符合的樣式會從 rule 傳回去（給設定畫面顯示「是哪一條規則決定的」）。
            /// </summary>
            static bool Matches(string token, string[] cols, out string? rule) {
                rule = null;
                string t = Norm(token);
                if (t.Length == 0) return false;
                foreach (var c in cols) {
                    if (string.IsNullOrWhiteSpace(c)) continue;
                    bool hit = c.IndexOf('*') >= 0 ? GlobRegex(Norm(c)).IsMatch(t) : t == Norm(c);
                    if (hit) { rule = c; return true; }
                }
                return false;
            }

            // ── 保護等級 ──────────────────────────────────────────────────────
            // 四個等級不是一條由鬆到緊的直線：AggregateOnly 與 Pseudonym 不能比大小（一個不准分組、
            // 一個不准聚合以外的取值）。程式只做相等比較（見 IsLoosening、Combine），不依賴數值大小。
            public enum Level { Open = 0, AggregateOnly = 1, Pseudonym = 2, CountOnly = 3 }

            public static string LevelKey(Level l) => l switch {
                Level.Open => "open", Level.AggregateOnly => "aggregateOnly", Level.Pseudonym => "pseudonym", _ => "countOnly"
            };
            public static string LevelName(Level l) => l switch {
                Level.Open => "開放", Level.AggregateOnly => "只能彙總", Level.Pseudonym => "換成代號", _ => "只能計數"
            };
            public static bool TryParseLevel(string? s, out Level level) {
                switch ((s ?? "").Trim().ToLowerInvariant()) {
                    case "open":          level = Level.Open;          return true;
                    case "aggregateonly": level = Level.AggregateOnly; return true;
                    case "pseudonym":     level = Level.Pseudonym;     return true;
                    case "countonly":     level = Level.CountOnly;     return true;
                    default:              level = Level.CountOnly;     return false;
                }
            }

            /// <summary>
            /// 從 from 改成 to，AI 讀得到的東西會不會變多。會的話要使用者本人確認。
            /// 只有兩種情況確定不會變多：改成最嚴的「只能計數」，或原本就是開放。
            /// 「換成代號 ↔ 只能彙總」互相不能比較，一律當成放寬。
            /// </summary>
            public static bool IsLoosening(Level from, Level to) =>
                to != from && to != Level.CountOnly && from != Level.Open;

            /// <summary>同一個名稱可能指到好幾個資料行時，取最嚴的；受限的方式不一致就當成「只能計數」。</summary>
            static Level Combine(IEnumerable<Level> levels) {
                Level? acc = null;
                foreach (var l in levels) {
                    if (l == Level.Open) continue;
                    if (acc == null) acc = l;
                    else if (acc != l) return Level.CountOnly;
                }
                return acc ?? Level.Open;
            }

            // 「換成代號」欄位唯一被允許的取值方式：當分組鍵／取相異值。
            // 這些函式會讓欄位以 Table[Column] 的原名出現在結果欄位裡，結果欄位那一關認得出來，
            // 也就換得掉。反過來 MAX / CONCATENATEX / SELECTCOLUMNS 會讓真名躲在別名底下，
            // 欄名比對看不見 —— 那些用法一律擋。
            static readonly HashSet<string> GroupingShapes = new(StringComparer.OrdinalIgnoreCase) {
                "SUMMARIZECOLUMNS", "SUMMARIZE", "GROUPBY",
                "VALUES", "DISTINCT", "ALL", "ALLSELECTED", "ALLNOBLANKROW"
            };

            // TOPN 只有「第二個引數（資料表）」算分組位置：TOPN(20, SUMMARIZECOLUMNS(客戶[名稱], …), [額])。
            // 排序用的引數是逐列計算的，放在那裡等於可以拿欄位去跟任意值比較 —— 不算。
            // 沒有 TOPN 的話「前 N 大客戶」寫不出來，而金額查詢超過列數上限又會整個被擋，代號就形同虛設。
            static bool IsGroupingFrame(Frame f) =>
                GroupingShapes.Contains(f.Func) || (f.Arg == 1 && f.Func.Equals("TOPN", StringComparison.OrdinalIgnoreCase));

            // 不必指名欄位就能把整張表的內容帶出來的函式 —— 欄位層級的掃描看不到它們，只能整個禁用。
            //   TOCSV / TOJSON     把資料表整個序列化成一個字串
            //   COLUMNSTATISTICS   回傳模型裡每一個資料行的最小值與最大值（文字欄位的極值就是真實內容）
            // INFO.* 另外處理（見 CheckQuery）：那一族會回傳 M 腳本與運算式原文。
            //   DETAILROWS         回傳量值的「詳細資料列運算式」算出來的資料表，那份運算式不在量值的公式裡，展開看不到
            static readonly HashSet<string> BannedCalls = new(StringComparer.OrdinalIgnoreCase) {
                "TOCSV", "TOJSON", "COLUMNSTATISTICS", "DETAILROWS"
            };

            // 會「重新指定輸出欄位」的函式：經過它們之後，流出去的每一欄都有明寫的來源運算式可以檢查。
            // 用來判斷不帶中括號的資料表引用會不會原封不動流進 UNION（見 CheckQuery ③）。
            // 不在清單上的函式一律當成「原樣傳遞資料列」—— 認不出來就往嚴的方向判。
            static readonly HashSet<string> ProjectingFuncs = new(StringComparer.OrdinalIgnoreCase) {
                "SELECTCOLUMNS", "SUMMARIZE", "SUMMARIZECOLUMNS", "GROUPBY", "ROW", "CONCATENATEX"
            };

            static byte[] _pseudoKey = Array.Empty<byte>();

            /// <summary>代號金鑰由 API Key 衍生 —— 只存在這台機器上，永遠不會離開。</summary>
            public static void InitPseudonymKey(string? apiKey) {
                using var sha = System.Security.Cryptography.SHA256.Create();
                _pseudoKey = sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes((apiKey ?? "") + "|pseudonym|v1"));
            }

            /// <summary>
            /// 把一個真實值換成穩定代號。
            ///
            /// 用 HMAC 而不是流水號，是為了「同一個值永遠對到同一個代號」——
            /// 分組、去重、跨查詢串接才還能用（先查前 20 大客戶，再查這些客戶的月趨勢，
            /// 兩次的代號會對得起來）。代價是同一個代號在雲端會累積屬性，
            /// 但沒有金鑰就推不回原值，而金鑰不會離開這台機器。
            ///
            /// 取 10 個十六進位字元（40 bit）。以前只取 6 個：1,500 個客戶就有約 6.5% 的機率
            /// 出現兩個客戶撞同一個代號；10 個字元要到五十萬個相異值才會到那個機率。
            /// </summary>
            public static string? Pseudonym(object? value) {
                if (value == null) return null;
                string v = value.ToString() ?? "";
                if (v.Length == 0) return v;
                using var h = new System.Security.Cryptography.HMACSHA256(_pseudoKey);
                return "ID_" + Convert.ToHexString(
                    h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(v)), 0, 5);
            }

            // =================================================================
            // 掃描：把 DAX 文字拆成「欄位參考 + 它所在的上下文」
            // =================================================================

            /// <summary>包住某個參考的一層函式，以及那個參考落在它的第幾個引數（0 起算）。</summary>
            public readonly record struct Frame(string Func, int Arg);

            /// <summary>一個中括號參考，或是一個不帶中括號的資料表／變數引用（Name 就是那個名稱、Table 為 null）。</summary>
            public sealed class Tok {
                public string  Name = "";
                public string? Table;                         // 緊鄰在 [ 之前的表名；沒有就是 null
                public Frame[] Enclosing = Array.Empty<Frame>();   // 由外到內
                public bool    InDefinition;                  // 位於 VAR…RETURN、DEFINE…EVALUATE，或展開進來的模型定義裡
            }

            public sealed class Scan {
                public List<Tok> Tokens = new();              // [欄位] 參考
                public List<Tok> Bare   = new();              // 不帶中括號的識別字／'引號名稱'（資料表或變數）
                public HashSet<string> Calls    = new(StringComparer.OrdinalIgnoreCase);   // 出現過的函式呼叫
                public HashSet<string> VarNames = new(StringComparer.OrdinalIgnoreCase);   // VAR 與 DEFINE TABLE 定義的名稱，以及自訂函式的參數
                public HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase);  // 查詢自己用 DEFINE FUNCTION 定義的函式
                public List<Tok> CallSites = new();           // 每一個函式呼叫的位置（Name 是函式名）
            }

            static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.';

            /// <summary>取得緊接在左括號之前的識別字（函式名）。沒有就回空字串。</summary>
            static string IdentifierBefore(string s, int parenIndex, int start) {
                int j = parenIndex - 1;
                while (j >= start && char.IsWhiteSpace(s[j])) j--;
                int end = j;
                while (j >= start && IsIdentChar(s[j])) j--;
                return end > j ? s.Substring(j + 1, end - j) : "";
            }

            /// <summary>
            /// 把 start 到 end 之間的註解換成等長的空白，字串常值、'引號名稱'、[中括號名稱] 裡面的不動。
            /// 之後的掃描只看換過的文字：往回找函式名稱時，才不會把註解裡的字當成函式，也不會被註解隔開而漏認。
            /// 單行註解到 CR 或 LF 為止，兩個引擎都認。只認 LF 的話，CR 後面的內容引擎會執行、掃描卻看不到。
            /// </summary>
            static void BlankComments(char[] s, int start, int end) {
                for (int i = start; i < end; ) {
                    char c = s[i];
                    if (c == '"' || c == '\'' || c == '[') {
                        char close = c == '[' ? ']' : c;
                        int j = i + 1;
                        while (j < end && !(s[j] == close && !(j + 1 < end && s[j + 1] == close))) j += s[j] == close ? 2 : 1;
                        i = j < end ? j + 1 : c == '[' ? i + 1 : end;      // 沒收尾的 [ 當成普通字元，和掃描時一致
                        continue;
                    }
                    char next = i + 1 < end ? s[i + 1] : '\0';
                    int stop = i;
                    if (c == '/' && next == '*') {
                        stop = i + 2;
                        while (stop < end && !(s[stop] == '*' && stop + 1 < end && s[stop + 1] == '/')) stop++;
                        stop = Math.Min(stop + 2, end);
                    } else if ((c == '/' && next == '/') || (c == '-' && next == '-')) {
                        while (stop < end && s[stop] != '\r' && s[stop] != '\n') stop++;
                    }
                    if (stop == i) { i++; continue; }
                    while (i < stop) s[i++] = ' ';
                }
            }

            /// <summary>
            /// 掃過 DAX 文字。字串常值、註解都跳過 —— 裡頭的括號會打亂堆疊，而堆疊一亂，
            /// 「這個欄位有沒有被聚合包住」的判斷就跟著錯。
            ///
            /// 每個參考記三件事：
            ///   · 表名：只有「緊鄰」在 [ 前面才算（Sales[amount]、'Dim 產品'[類別]）。中間有空白就當成沒有表名，
            ///     之後會用同名資料行裡最嚴的等級 —— 寧可多擋，也不要把參考算到錯的表上
            ///   · 包住它的函式，以及它落在各層的第幾個引數
            ///   · 是不是在「定義」裡。變數會切斷文字上的包覆關係：
            ///       VAR v = VALUES(客戶[名稱]) RETURN ROW("x", v)
            ///     從 VALUES 看是合法的取相異值，實際上卻經由變數變成一個沒有名字的純量流出去。
            ///     所以定義裡的參考不適用「當分組鍵」那條放行規則。
            ///
            /// definitionsFrom：這個位置之後是 ExpandDerivations 接上來的模型定義，整段都算定義。
            /// boundaries：每一份接上來的定義的起點。查詢本體與每一份定義**各自獨立掃描** ——
            ///   某一份定義裡沒收尾的字串、註解或括號，不會把後面的定義一起吃掉。
            ///   （否則建一個結尾是「/*」的量值，排在它後面的定義就全部變成註解、不被檢查。）
            ///   分界用的是位置而不是分隔字元，因為字元可以被寫進查詢裡。
            /// </summary>
            public static Scan ScanDax(string? dax, int definitionsFrom = int.MaxValue, IEnumerable<int>? boundaries = null) {
                var scan = new Scan();
                string s = dax ?? "";
                var cuts = new List<int> { 0 };
                if (boundaries != null) cuts.AddRange(boundaries.Where(b => b > 0 && b < s.Length).OrderBy(b => b));
                cuts.Add(s.Length);
                var text = s.ToCharArray();
                for (int n = 0; n + 1 < cuts.Count; n++) BlankComments(text, cuts[n], cuts[n + 1]);
                s = new string(text);
                for (int n = 0; n + 1 < cuts.Count; n++)
                    ScanSegment(s, cuts[n], cuts[n + 1], cuts[n] >= definitionsFrom, scan);
                return scan;
            }

            static void ScanSegment(string s, int start, int end, bool isDefinition, Scan scan) {
                var frames = new List<Frame>();
                var inVar  = new List<bool> { false };       // 每一層括號深度：是否位於 VAR 與它的 RETURN 之間
                bool inDefine = false;                       // DEFINE … EVALUATE 之間
                bool expectName = false;                     // 前一個字是 VAR（或 DEFINE 裡的 TABLE）：下一個名稱是被定義的名字
                bool expectFunction = false;                 // 前一個字是 DEFINE 裡的 FUNCTION：下一個名稱是自訂函式
                var words = new List<string>();              // 出現過的識別字，用來取出自訂函式的參數
                var openedAt = new List<int>();              // 每一層括號開始時 words 的長度
                int groupFrom = 0, groupTo = 0;              // 最近一個收尾的括號裡的識別字
                string? pendingTable = null; int pendingEnd = -1;
                int i = start;

                Tok Make(string name, string? table) => new Tok {
                    Name = name, Table = table, Enclosing = frames.ToArray(),
                    InDefinition = isDefinition || inDefine || inVar.Contains(true)
                };

                while (i < end) {
                    char c = s[i];

                    if (c == '"') {                                   // 字串常值（"" 為跳脫）
                        i++;
                        while (i < end) {
                            if (s[i] == '"') {
                                if (i + 1 < end && s[i + 1] == '"') { i += 2; continue; }
                                i++; break;
                            }
                            i++;
                        }
                        continue;
                    }
                    if (c == '\'') {                                  // 'Table Name'（'' 為跳脫）
                        int j = i + 1;
                        var sb = new System.Text.StringBuilder();
                        while (j < end) {
                            if (s[j] == '\'') {
                                if (j + 1 < end && s[j + 1] == '\'') { sb.Append('\''); j += 2; continue; }
                                break;
                            }
                            sb.Append(s[j]); j++;
                        }
                        int after = Math.Min(j + 1, end);             // 結尾引號的下一格
                        string name = sb.ToString();
                        if (expectName) { scan.VarNames.Add(name); expectName = false; }
                        else if (after < end && s[after] == '[') { pendingTable = name; pendingEnd = after; }
                        else scan.Bare.Add(Make(name, null));
                        i = after;
                        continue;
                    }

                    if (c == '[') {                                   // [欄位或量值]（]] 為跳脫）
                        int j = i + 1;
                        var sb = new System.Text.StringBuilder();
                        bool closed = false;
                        while (j < end) {
                            if (s[j] == ']') {
                                if (j + 1 < end && s[j + 1] == ']') { sb.Append(']'); j += 2; continue; }
                                closed = true; break;
                            }
                            sb.Append(s[j]); j++;
                        }
                        if (!closed) { i++; continue; }
                        scan.Tokens.Add(Make(sb.ToString().Trim(), pendingEnd == i ? pendingTable : null));
                        pendingTable = null; pendingEnd = -1;
                        i = j + 1;
                        continue;
                    }

                    if (char.IsLetter(c) || c == '_') {               // 函式名、關鍵字、未加引號的表名、變數名
                        int j = i;
                        while (j < end && IsIdentChar(s[j])) j++;
                        string id = s.Substring(i, j - i);
                        int k = j;
                        while (k < end && char.IsWhiteSpace(s[k])) k++;
                        bool isCall = k < end && s[k] == '(';
                        bool isFunctionName = expectFunction && k < end && s[k] == '=';
                        expectFunction = false;
                        words.Add(id);

                        if (expectName)                    { scan.VarNames.Add(id); expectName = false; }
                        else if (isFunctionName)           { scan.Functions.Add(id); }
                        else if (isCall)                   { scan.Calls.Add(id); scan.CallSites.Add(Make(id, null)); }   // 堆疊在遇到 ( 的時候推
                        else if (j < end && s[j] == '[')   { pendingTable = id; pendingEnd = j; }
                        else switch (id.ToUpperInvariant()) {
                            case "VAR":      inVar[inVar.Count - 1] = true; expectName = true; break;
                            case "RETURN":   inVar[inVar.Count - 1] = false; break;
                            case "DEFINE":   inDefine = true; break;
                            case "EVALUATE": inDefine = false; if (frames.Count == 0) inVar[0] = false; break;
                            case "TABLE":    if (inDefine) expectName = true; else scan.Bare.Add(Make(id, null)); break;
                            case "MEASURE": case "COLUMN": case "FUNCTION":
                            case "ORDER": case "BY": case "ASC": case "DESC": case "START": case "AT":
                            case "IN": case "NOT": case "AND": case "OR": case "TRUE": case "FALSE":
                                expectFunction = inDefine && frames.Count == 0 && id.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase);
                                if (scan.VarNames.Contains(id)) scan.Bare.Add(Make(id, null));   // 參數取了和關鍵字一樣的名字
                                break;
                            default:         scan.Bare.Add(Make(id, null)); break;
                        }
                        i = j;
                        continue;
                    }

                    if (c == '(' || c == '{') {
                        frames.Add(new Frame(c == '{' ? "{" : IdentifierBefore(s, i, start), 0));
                        inVar.Add(false);
                        openedAt.Add(words.Count);
                        i++; continue;
                    }
                    if (c == ')' || c == '}') {
                        if (frames.Count > 0) {
                            frames.RemoveAt(frames.Count - 1); inVar.RemoveAt(inVar.Count - 1);
                            groupFrom = openedAt[^1]; groupTo = words.Count; openedAt.RemoveAt(openedAt.Count - 1);
                        }
                        expectName = false;                  // 參數型別 (t : TABLE) 的 TABLE 後面沒有名字
                        i++; continue;
                    }
                    // 自訂函式「(參數 : 型別, …) => 內容」：參數可以裝任何東西，和變數一樣看待
                    if (c == '=' && i + 1 < end && s[i + 1] == '>') {
                        for (int w = groupFrom; w < groupTo; w++) scan.VarNames.Add(words[w]);
                        expectName = false;
                        i += 2; continue;
                    }
                    if (c == ',') {
                        expectName = false;
                        if (frames.Count > 0) frames[^1] = frames[^1] with { Arg = frames[^1].Arg + 1 };
                        i++; continue;
                    }
                    i++;
                }
            }

            // 真正做聚合的函式。刻意不含 ISBLANK / ISEMPTY / HASONEVALUE 這類布林述詞 ——
            // 它們雖然回傳純量（所以在 CheckQuery 裡算合法的容身處），卻常出現在
            // FILTER 的條件裡，而 FILTER 回傳的是**原始資料列**。把它們當成
            // 「這是彙總查詢」，EVALUATE FILTER(表, ISBLANK(欄)) 就會拿到彙總額度，
            // 明細上限整個失效。這是實測抓到的，不是假想。
            static readonly Regex _aggCall = new Regex(
                @"\b(SUMX?|AVERAGEX?|MINX?|MAXX?|MEDIANX?|PRODUCTX?|GEOMEANX?|COUNTX?|COUNTAX?"
              + @"|COUNTROWS|COUNTA|COUNTBLANK|DISTINCTCOUNT|DISTINCTCOUNTNOBLANK"
              + @"|PERCENTILE\.(INC|EXC)|STDEV\.[PS]|VAR\.[PS])\s*\(",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);

            // 會產出「每列一組統計量」的表格函式。查詢最外層必須是這些之一，
            // 才有資格套用比較寬的彙總額度。FILTER / TOPN / SELECTCOLUMNS / VALUES
            // 一律不在此列 —— 它們吐的是資料列。
            // UNION 也不在：UNION(ROW("c", SUM(…)), SELECTCOLUMNS(大表, "c", 大表[欄])) 只要其中一支
            // 有聚合，整句就會被當成彙總，另一支的明細跟著拿到 300 列的額度。
            static readonly HashSet<string> AggregateShapes = new(StringComparer.OrdinalIgnoreCase) {
                "SUMMARIZECOLUMNS", "SUMMARIZE", "GROUPBY", "ROW", "DATATABLE"
            };

            /// <summary>取 EVALUATE 之後最外層的函式名。整表取出（沒有函式）回空字串。</summary>
            static string OuterFunction(string dax) {
                string s = dax ?? "";
                int e = s.IndexOf("EVALUATE", StringComparison.OrdinalIgnoreCase);
                if (e < 0) return "";
                int i = e + 8;
                while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '(')) i++;
                int start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.')) i++;
                string name = s.Substring(start, i - start);
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                return (i < s.Length && s[i] == '(') ? name : "";
            }

            /// <summary>
            /// 這句查詢是不是「彙總型」—— 只用來決定回傳列數上限，不決定放不放行。
            ///
            /// 兩個條件都要成立：
            ///   ① 最外層是會產出統計量的表格函式（SUMMARIZECOLUMNS / SUMMARIZE / GROUPBY / ROW）
            ///   ② 查詢裡真的有聚合呼叫（SUM( / COUNTROWS( …）
            ///
            /// 只看 ① 會讓 SUMMARIZECOLUMNS(表[欄]) —— 其實只是取相異值 —— 拿到寬額度；
            /// 只看 ② 會讓 FILTER(表, [額] > SUM(...)) 這種回傳原始列的查詢拿到寬額度。
            /// 兩個都要，判定才會偏保守：認不出來就當明細。
            ///
            /// 傳入的必須是「已展開量值定義」的文字，否則
            /// SUMMARIZECOLUMNS(日期[月], "額", [銷售總額]) 會因為看不到量值裡的 SUM
            /// 而被誤判成明細，正常的趨勢分析就會被卡在明細的列數上限。
            /// </summary>
            public static bool IsAggregateQuery(string dax) {
                var text = (dax ?? "").ToCharArray();
                BlankComments(text, 0, text.Length);
                dax = new string(text);
                if (!AggregateShapes.Contains(OuterFunction(dax))) return false;
                // 字串常值裡的 "SUM(" 不算數
                string bare = Regex.Replace(dax ?? "", "\"(?:[^\"]|\"\")*\"", "\"\"");
                return _aggCall.IsMatch(bare);
            }

            /// <summary>模型的中繼資料：DAX 衍生定義（量值、計算資料行、計算表）與欄位目錄。</summary>
            public sealed class Derivations {
                // 以中括號參考的（量值名、計算資料行名）。一個名稱可以對到不只一份定義：
                // 不同資料表的計算資料行可以同名，量值也可以和別張表的資料行同名。
                // 只留一份的話，後讀到的會蓋掉先讀到的 —— 被蓋掉的那份定義就不會被掃描。
                public Dictionary<string, List<string>> ByToken = new(StringComparer.OrdinalIgnoreCase);
                // 以表名參考的（計算表的定義、計算群組的各個計算項目）—— 表名不帶中括號，只能用字串包含比對
                public Dictionary<string, List<string>> ByTable = new(StringComparer.OrdinalIgnoreCase);
                // 使用者定義的 DAX 函式（名稱 → 函式內容，例如 "(t : TABLE) => COUNTROWS(t)"）
                public Dictionary<string, List<string>> ByFunction = new(StringComparer.OrdinalIgnoreCase);
                public int Count => ByToken.Values.Sum(v => v.Count) + ByTable.Values.Sum(v => v.Count) + ByFunction.Values.Sum(v => v.Count);

                // 模型裡全部的量值名與資料行名，用來分辨 [X] 指的是量值還是資料行。
                // ColumnNames 存的是正規化後的名稱（比對刻意放寬，寧可少豁免）。
                public HashSet<string> MeasureNames = new(StringComparer.OrdinalIgnoreCase);
                public HashSet<string> ColumnNames  = new(StringComparer.Ordinal);
                public bool NamesLoaded;      // 兩份名單都完整讀到才是 true

                // 欄位目錄：資料表 → (資料行 → 是不是數值型別)。不含系統的 RowNumber。
                // 逐欄設定是記在「哪張表的哪一欄」上的，要靠這份目錄才知道 Sales[name] 與 Customers[name] 是兩回事。
                public Dictionary<string, Dictionary<string, bool>> Catalog = new(StringComparer.OrdinalIgnoreCase);
                public bool CatalogLoaded;    // 目錄完整讀到才是 true；讀不到時改用比較嚴的判法（見 Policy.Resolve）

                // 有任何一份定義沒讀到（量值、資料行、計算表、計算群組）。沒讀到的定義就沒被檢查 ——
                // 呼叫端必須把查詢擋下來，不能當成「這個模型沒有那些東西」。
                public bool    LoadFailed;
                public string? LoadProblem;   // 第一個讀不到的系統檢視

                // 資料行的 LineageTag → 它現在叫什麼。LineageTag 是 Power BI 給每個資料行的固定代號，
                // 改名、搬到別張表都不會變 —— 逐欄設定靠它跟著欄位走，使用者把欄位改個名字保護不會掉。
                public Dictionary<string, (string Table, string Column)> TagToColumn = new(StringComparer.OrdinalIgnoreCase);

                Dictionary<string, List<string>>? _owners;
                /// <summary>有這個資料行名稱的所有資料表。</summary>
                public List<string> TablesWithColumn(string column) {
                    if (_owners == null) {
                        _owners = new(StringComparer.OrdinalIgnoreCase);
                        foreach (var t in Catalog)
                            foreach (var c in t.Value.Keys) {
                                if (!_owners.TryGetValue(c, out var list)) _owners[c] = list = new List<string>();
                                list.Add(t.Key);
                            }
                    }
                    return _owners.TryGetValue(column, out var hit) ? hit : new List<string>();
                }

                /// <summary>
                /// [token] 在這個模型裡只可能是量值：有這個名字的量值，而且沒有任何資料行叫這個名字。
                ///
                /// 第二個條件不能省。量值可以和「別張表」的資料行同名 —— 只看「有這個量值」就豁免的話，
                /// 建一個叫 [amount] 的量值，就能讓 SELECTCOLUMNS(Sales, "x", Sales[amount]) 逐列取出金額。
                /// 名單沒讀完整時一律回 false：寧可像以前一樣誤擋，也不要因為少讀一份名單而放行。
                /// </summary>
                public bool IsMeasureOnly(string token) =>
                    NamesLoaded && MeasureNames.Contains(token) && !ColumnNames.Contains(Norm(token));
            }

            /// <summary>查詢文字加上它引用到的所有衍生定義。</summary>
            public sealed class Expanded {
                public string       Text = "";
                public int          DefinitionsFrom = int.MaxValue;   // 這個位置之後是接上來的定義
                public HashSet<int> Boundaries = new();               // 每一份定義的起點
                public bool         Incomplete;                       // 定義多到沒展開完 —— 呼叫端必須擋下查詢
            }

            /// <summary>
            /// 把查詢引用到的衍生定義接在文字後面，讓查詢掃描看得到藏在下游定義裡的欄位。
            /// 不展開的話，「建一個新量值／新資料行去複製敏感欄位」就能整個繞過管制。
            ///
            /// 一直展開到沒有新的定義為止。以前只展開 6 層：建一串 [L0]=[L1]、[L1]=[L2] … 的量值，
            /// 把真正取值的那一個放在第 7 層，掃描就看不到它。每個名稱只會被接一次，所以一定會停；
            /// 文字長到不合理時不再繼續，並回報「沒展開完」讓呼叫端擋下來 —— 沒看完的東西不能當成沒問題。
            /// </summary>
            public static Expanded ExpandDerivations(string? dax, Derivations d) {
                var sb   = new System.Text.StringBuilder(dax ?? "");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var x    = new Expanded { DefinitionsFrom = sb.Length };
                const int MaxChars = 4_000_000;

                void Append(string definition) {
                    sb.Append('\n');
                    x.Boundaries.Add(sb.Length);
                    sb.Append(definition);
                }

                while (true) {
                    bool added = false;
                    string cur = sb.ToString();

                    var found = ScanDax(cur, x.DefinitionsFrom, x.Boundaries);
                    // 自訂函式：呼叫的，或只提到名字的都接進來
                    foreach (var name in found.Calls.Concat(found.Bare.Select(b => b.Name))) {
                        if (!d.ByFunction.TryGetValue(name, out var bodies) || !seen.Add("\f" + name)) continue;
                        foreach (var body in bodies) Append(body);
                        added = true;
                    }
                    foreach (var tok in found.Tokens) {
                        if (!seen.Add(tok.Name)) continue;
                        if (d.ByToken.TryGetValue(tok.Name, out var exprs)) {
                            foreach (var expr in exprs) Append(expr);
                            added = true;
                        }
                    }
                    // 表名沒有中括號可循，只能看查詢文字有沒有提到它。
                    // 寧可過度納入 —— 多接一段定義只會讓掃描更嚴，不會放水。
                    foreach (var kv in d.ByTable) {
                        if (seen.Contains("\t" + kv.Key)) continue;
                        if (cur.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        seen.Add("\t" + kv.Key);
                        foreach (var def in kv.Value) Append(def);
                        added = true;
                    }
                    if (!added) break;
                    if (sb.Length > MaxChars) { x.Incomplete = true; break; }
                }
                x.Text = sb.ToString();
                return x;
            }

            /// <summary>
            /// 這次查詢適用的保護規則：這個模型的逐欄設定 ＞ 通用樣式（appsettings.json）＞ 開放。
            /// </summary>
            public sealed class Policy {
                readonly Dictionary<string, Level> _explicit;
                readonly Derivations? _model;

                /// <summary>
                /// 使用者在儀表板把這個模型的保護整個關掉了（全開放）：每一欄都當成「開放」，逐欄設定與通用規則暫停生效。
                /// 只影響欄位等級 —— 列數上限、整個不能用的寫法（TOCSV、INFO.*）、DMV 白名單照舊。
                /// 逐欄設定還留在設定檔裡，恢復保護時原樣回來（見 ProtectionStore.Match.AllOpen）。
                /// </summary>
                public bool AllOpen { get; }

                public Policy(Dictionary<string, Level>? explicitLevels, Derivations? model, bool allOpen = false) {
                    _explicit = explicitLevels ?? new Dictionary<string, Level>();
                    _model    = model;
                    AllOpen   = allOpen;
                }

                public static string Key(string table, string column) =>
                    table.Trim().ToUpperInvariant() + "\u0001" + column.Trim().ToUpperInvariant();

                /// <summary>
                /// 通用樣式給這個欄名的等級。numeric：已知是數值欄位 true、已知不是 false、不知道（別名）null。
                /// 金額樣式只對數值欄位給「只能彙總」—— 文字欄位的 MAX / MIN 回傳的是一個真實的值，不是統計量，
                /// 所以名稱像金額的文字欄位（amount_note 之類）歸到「只能計數」。
                /// </summary>
                public static Level PatternLevel(string column, bool? numeric, out string? rule) {
                    if (Matches(column, AllowColumns, out rule)) return Level.Open;
                    if (Matches(column, DenyColumns,  out rule)) return Level.CountOnly;
                    if (Matches(column, MoneyColumns, out rule)) return numeric == false ? Level.CountOnly : Level.AggregateOnly;
                    rule = null;
                    return Level.Open;
                }

                bool? IsNumeric(string table, string column) =>
                    _model != null && _model.Catalog.TryGetValue(table, out var cols) && cols.TryGetValue(column, out var n) ? n : null;

                /// <summary>模型裡的某一欄的等級，以及這個等級是誰決定的（全開放時 source 是 allOpen）。</summary>
                public Level OfColumn(string table, string column, out string source, out string? rule) {
                    if (AllOpen) { source = "allOpen"; rule = null; return Level.Open; }
                    return UnderlyingOfColumn(table, column, out source, out rule);
                }
                public Level OfColumn(string table, string column) => OfColumn(table, column, out _, out _);

                /// <summary>不管全開放的旗標，這一欄照逐欄設定與通用規則算出來的等級 —— 恢復保護之後會回到的等級。</summary>
                public Level UnderlyingOfColumn(string table, string column, out string source, out string? rule) {
                    bool? numeric = IsNumeric(table, column);
                    if (_explicit.TryGetValue(Key(table, column), out var set)) {
                        source = "explicit"; rule = null;
                        // 設定檔被手動改成「文字欄位只能彙總」的話，照樣當成只能計數（理由同 PatternLevel）
                        return set == Level.AggregateOnly && numeric == false ? Level.CountOnly : set;
                    }
                    var level = PatternLevel(column, numeric, out rule);
                    source = rule != null ? "pattern" : "default";
                    return level;
                }

                /// <summary>
                /// 查詢文字或結果欄位裡的一個參考，適用哪個等級。
                ///   · 表名明確、而且那張表真的有這一欄 → 那一欄的等級
                ///   · 沒有表名（或表名不是模型的資料表）→ 所有同名資料行裡最嚴的
                ///   · 模型裡沒有這個欄名（別名、查詢自己定義的欄位）→ 只看通用樣式
                /// </summary>
                public Level Resolve(string? table, string column) {
                    if (AllOpen) return Level.Open;
                    if (_model != null && _model.CatalogLoaded) {
                        if (table != null && _model.Catalog.TryGetValue(table, out var cols) && cols.ContainsKey(column))
                            return OfColumn(table, column);
                        var owners = _model.TablesWithColumn(column);
                        if (owners.Count > 0) return Combine(owners.Select(t => OfColumn(t, column)));
                        return PatternLevel(column, null, out _);
                    }
                    // 欄位目錄讀不到：分不出這個參考是哪張表的欄位 —— 同名的逐欄設定全部算進來取最嚴的。
                    // 逐欄設成「開放」的在這裡不會放寬任何東西（Combine 會略過開放）。
                    var levels = new List<Level> { PatternLevel(column, null, out _) };
                    string suffix = "\u0001" + column.Trim().ToUpperInvariant();
                    foreach (var kv in _explicit)
                        if (kv.Key.EndsWith(suffix, StringComparison.Ordinal)) levels.Add(kv.Value);
                    return Combine(levels);
                }

                /// <summary>這張表有沒有任何一欄不是開放的。</summary>
                public bool HasRestrictedColumn(string table) =>
                    _model != null && _model.Catalog.TryGetValue(table, out var cols)
                    && cols.Keys.Any(c => OfColumn(table, c) != Level.Open);
            }

            // ── 建議 ──────────────────────────────────────────────────────────
            // 給設定畫面的提示：目前是「開放」、但欄名看起來像敏感資料的欄位。
            // 只是提示 —— 不影響查詢的判定，使用者沒按套用就什麼都不會變。
            // 通用樣式（appsettings.json）預設只認得英文；這裡補上中文欄名，讓第一次設定不必從零開始。
            static readonly string[] IdentityWords = {
                "客戶", "顧客", "客人", "公司名", "廠商", "供應商", "經銷", "代理商", "聯絡", "姓名", "人名", "員工",
                "業務員", "業務代表", "業務姓名", "負責人", "窗口", "電話", "手機", "信箱", "郵件", "地址",
                "統編", "統一編號", "身分證", "護照", "帳號", "帳戶",
                "customer", "client", "account", "contact", "partner", "vendor", "supplier", "dealer", "distributor",
                "owner", "person", "employee", "staff", "salesrep", "salesperson", "email", "phone", "mobile", "address", "passport"
            };
            static readonly string[] FreeTextWords = {
                "備註", "註記", "說明", "描述", "意見", "留言", "memo", "comment", "remark", "note", "description"
            };
            static readonly string[] MoneyWords = {
                "金額", "單價", "價格", "售價", "成本", "毛利", "營收", "收入", "薪資", "薪水", "費用",
                "amount", "amt", "price", "revenue", "cost", "margin", "salary", "profit"
            };

            public static Level? Suggest(string column, bool numeric, out string? why) {
                string n = Norm(column);
                foreach (var w in IdentityWords)
                    if (n.Contains(w)) { why = $"欄名有「{w}」，看起來是可以辨識出特定人或公司的資料"; return Level.CountOnly; }
                foreach (var w in FreeTextWords)
                    if (n.Contains(w)) { why = $"欄名有「{w}」，自由填寫的文字裡常夾著姓名與細節"; return Level.CountOnly; }
                if (numeric)
                    foreach (var w in MoneyWords)
                        if (n.Contains(w)) { why = $"欄名有「{w}」，看起來是金額"; return Level.AggregateOnly; }
                why = null;
                return null;
            }

            static string Shown(Tok t) => t.Table != null ? $"'{t.Table}'[{t.Name}]" : $"[{t.Name}]";

            // 篩選條件的位置：FILTER 的條件、CALCULATE / CALCULATETABLE 的篩選引數。
            // 寫在那裡的運算式只決定留下哪些列，本身不會變成輸出。
            static readonly HashSet<string> FilterFuncs = new(StringComparer.OrdinalIgnoreCase) { "FILTER", "CALCULATE", "CALCULATETABLE" };
            static bool IsFilterSlot(Frame f) => f.Arg >= 1 && FilterFuncs.Contains(f.Func);

            /// <summary>
            /// 查詢連同它展開出來的所有定義的指紋。使用者在確認視窗同意的是「這些定義當下的內容」——
            /// 視窗開著的期間有人把量值換掉，指紋就對不上，那次同意不算數。
            /// 定義先排序再算：系統檢視回傳的順序不保證每次一樣。
            /// </summary>
            public static string Fingerprint(Expanded x) {
                var cuts  = x.Boundaries.Where(b => b <= x.Text.Length).OrderBy(b => b).ToList();
                var parts = new List<string>();
                int head  = cuts.Count > 0 ? cuts[0] : x.Text.Length;
                for (int i = 0; i < cuts.Count; i++) {
                    int end = i + 1 < cuts.Count ? cuts[i + 1] : x.Text.Length;
                    parts.Add(x.Text.Substring(cuts[i], end - cuts[i]));
                }
                parts.Sort(StringComparer.Ordinal);
                using var sha = System.Security.Cryptography.SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    x.Text.Substring(0, head) + "\u0001" + string.Join("\u0001", parts))));
            }

            /// <summary>
            /// 引擎的錯誤訊息會引用資料：型別轉換失敗時，訊息裡就是那個轉不過去的值。
            /// 查詢碰到受限欄位時，訊息裡用引號括起來的片段只留「查詢自己寫的」與「模型裡的名稱」，其餘換掉 ——
            /// 錯誤的種類、位置、函式名都還在，改公式夠用；原文印在服務主控台。
            /// </summary>
            public static string RedactError(string? message, string? query, Derivations? model) {
                string q = query ?? "";
                static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
                // 必須是查詢裡「完整的一個字」：短的值（例如 TW）剛好是某個欄名的一部分不算
                bool InQuery(string s) {
                    for (int i = q.IndexOf(s, StringComparison.OrdinalIgnoreCase); i >= 0;
                         i = i + 1 < q.Length ? q.IndexOf(s, i + 1, StringComparison.OrdinalIgnoreCase) : -1) {
                        bool left  = i == 0 || !IsWordChar(q[i - 1]) || !IsWordChar(s[0]);
                        bool right = i + s.Length >= q.Length || !IsWordChar(q[i + s.Length]) || !IsWordChar(s[^1]);
                        if (left && right) return true;
                    }
                    return false;
                }
                bool Known(string s) =>
                    s.Length == 0 || !s.Any(char.IsLetterOrDigit) || InQuery(s)
                    || (model != null && (model.MeasureNames.Contains(s) || model.Catalog.ContainsKey(s)
                                          || model.ColumnNames.Contains(Norm(s))));
                string masked = Regex.Replace(message ?? "",
                    @"'([^'\r\n]*)'|""([^""\r\n]*)""|「([^」\r\n]*)」|‘([^’\r\n]*)’|“([^”\r\n]*)”", m => {
                        string inner = "";
                        for (int g = 1; g < m.Groups.Count; g++) if (m.Groups[g].Success) { inner = m.Groups[g].Value; break; }
                        return Known(inner) ? m.Value : $"{m.Value[0]}‹已遮蔽›{m.Value[^1]}";
                    });
                // 值本身帶引號（O'Brien）時，上面只配到前半段，後半段會露在引號外面 —— 遮罩後面緊接著的字一起遮掉
                return Regex.Replace(masked, @"(‹已遮蔽›['""」’”])[\p{L}\p{N}_][^\s'""」’”]*(['""」’”])?", "$1");
            }

            /// <summary>
            /// 確認視窗用：這句查詢（含展開的定義）提到了哪些受限欄位。
            /// 不帶中括號引用的資料表，底下每一個受限欄位都算 —— 整表 EVALUATE 的查詢文字裡沒有任何欄名。
            /// </summary>
            public static List<string> RestrictedMentions(Scan scan, Policy policy, Derivations? model) {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var list = new List<string>();
                void Add(string? table, string name, Level level) {
                    string shown = table != null ? $"'{table}'[{name}]" : $"[{name}]";
                    if (seen.Add(shown)) list.Add($"{shown}（{LevelName(level)}）");
                }
                foreach (var t in scan.Tokens) {
                    if (model != null && model.IsMeasureOnly(t.Name)) continue;
                    var level = policy.Resolve(t.Table, t.Name);
                    if (level != Level.Open) Add(t.Table, t.Name, level);
                }
                if (model != null && model.CatalogLoaded)
                    foreach (var b in scan.Bare)
                        if (model.Catalog.TryGetValue(b.Name, out var cols))
                            foreach (var c in cols.Keys) {
                                var level = policy.OfColumn(b.Name, c);
                                if (level != Level.Open) Add(b.Name, c, level);
                            }
                return list;
            }

            /// <summary>
            /// 第一關：執行前掃描查詢文字（scan 必須是「已展開定義」的掃描結果）。null 表示放行。
            /// </summary>
            /// hard：被擋的原因是「這種寫法本身」（整個禁用的函式、ERROR），不是某個欄位的等級 —— 使用者的單次同意也不放行，
            /// 因為那些寫法帶出去的量不受「最多幾列」限制（TOCSV 一格就是整張表）。
            public static string? CheckQuery(Scan scan, Policy policy, Derivations? model, out bool touchesMoney, out bool hard) {
                touchesMoney = false;
                hard = false;
                if (!Enabled) return null;
                hard = true;        // ① 與 ERROR 那兩段回傳的都算；過了之後在 ② 之前改回 false

                // ── ① 整個禁用的函式 ─────────────────────────────────────────
                foreach (var call in scan.Calls) {
                    if (BannedCalls.Contains(call))
                        return $"{call.ToUpperInvariant()}() 在資料保護啟用時不能用：它不必指名欄位就能把資料表的內容帶出來，"
                             + "欄位層級的管制看不到它。要看結構請用 /api/schema，要看數字請用彙總查詢。";
                    if (call.StartsWith("INFO.", StringComparison.OrdinalIgnoreCase))
                        return $"{call.ToUpperInvariant()}() 在資料保護啟用時不能用：INFO 系列函式會回傳 M 腳本與運算式原文。"
                             + "模型結構請用 /api/schema、/api/validate。";
                }

                // 自訂函式：有定義的已經展開在後面一起檢查。看不到內容的名稱不能當成沒問題。
                bool IsUserFunction(string name) =>
                    scan.Functions.Contains(name) || (model != null && model.ByFunction.ContainsKey(name));
                foreach (var call in scan.Calls.Concat(scan.Functions)) {
                    if (IsUserFunction(call) && KnownFunctions.IsBuiltIn(call))
                        return $"自訂函式 {call}() 和內建的 DAX 函式同名，分不出執行的是哪一個，在資料保護啟用時不能用。請把它改名。";
                    if (!IsUserFunction(call) && !KnownFunctions.IsRecognized(call))
                        return $"{call}() 不是已知的 DAX 函式，模型裡也沒有它的定義，沒辦法檢查它會帶出什麼。"
                             + "先確認名稱有沒有打錯；如果是 Power BI 新增的內建函式，請更新橋接服務。";
                }

                // ERROR() 會把任意文字放進引擎的錯誤訊息，而錯誤訊息會回給呼叫端 ——
                // COUNTROWS(FILTER(客戶, ERROR(客戶[名稱]))) 外面有計數函式，下面的逐欄檢查會放行，名稱卻從錯誤訊息出去了。
                // 用變數轉一手就看不出 ERROR 的引數是什麼，所以查詢（含展開的定義）只要碰到受限欄位，就整個不准用。
                if (scan.Calls.Contains("ERROR") && RestrictedMentions(scan, policy, model).Count > 0)
                    return "ERROR() 不能和受限欄位出現在同一句查詢裡（包含查詢引用到的量值）："
                         + "它會把任意文字放進錯誤訊息，受限欄位的內容可以從那裡出去。";

                hard = false;

                // ── ② 每一個欄位參考 ─────────────────────────────────────────
                var refs = new List<(Tok Tok, bool Implicit)>(scan.Tokens.Count);
                foreach (var t in scan.Tokens) refs.Add((t, false));
                // 只有一個資料行的資料表：不帶中括號引用它，等於引用那個資料行 ——
                // 1×1 的資料表會自動轉成純量，VAR v = TOPN(1, 單欄表) RETURN ROW("x", v) 一個中括號都不用寫。
                if (model != null && model.CatalogLoaded)
                    foreach (var b in scan.Bare)
                        if (model.Catalog.TryGetValue(b.Name, out var cols) && cols.Count == 1)
                            refs.Add((new Tok { Table = b.Name, Name = cols.Keys.First(),
                                                Enclosing = b.Enclosing, InDefinition = b.InDefinition }, true));

                foreach (var (t, isImplicit) in refs) {
                    // 量值參考不是欄位。[Total Revenue]、[Customer Rank] 這種名稱會符合管制樣式，
                    // 但量值回傳的是它的定義算出來的純量 —— 而那份定義已經由 ExpandDerivations
                    // 接在後面，會在這個迴圈裡逐一檢查，真正碰到敏感欄位的地方照樣受管制。
                    if (!isImplicit && model != null && model.IsMeasureOnly(t.Name)) continue;

                    var level = policy.Resolve(t.Table, t.Name);
                    if (level == Level.Open) continue;
                    bool counted = t.Enclosing.Any(f => CountingFuncs.Contains(f.Func));
                    string what  = isImplicit ? $"資料表 '{t.Table}'（它唯一的資料行 [{t.Name}]）" : Shown(t);
                    // 模型裡沒有這個資料行：多半是查詢自己取的別名，剛好長得像受限欄位。講清楚，否則訊息會誤導成「你沒聚合」
                    string aliasHint = !isImplicit && t.Table == null && model != null && model.CatalogLoaded
                                       && model.TablesWithColumn(t.Name).Count == 0
                        ? $"（模型裡沒有叫 [{t.Name}] 的資料行。如果它是你在查詢裡取的別名，這個名稱符合通用規則的樣式 —— "
                        + "換一個不像受限欄位的別名即可，例如 \"值\"。）" : "";

                    switch (level) {
                        case Level.CountOnly:
                            if (!counted)
                                return $"{what} 設為「只能計數」，不能當分組鍵或直接取值。"
                                     + "只能用計數類函式取統計量，例如 DISTINCTCOUNT / COUNTROWS / COUNTBLANK。"
                                     + "（MAX / MIN / CONCATENATEX 不算 —— 它們會回傳真實內容。）" + aliasHint;
                            break;

                        case Level.Pseudonym:
                            if (counted) break;
                            // 當分組鍵：必須直接寫在查詢本體裡（不能藏在變數或定義裡），而且一路往外都是分組函式 ——
                            // 這樣它才會以原名出現在結果欄位，值才換得成代號。沒有任何函式包住（例如 ORDER BY）也不算。
                            if (t.InDefinition || t.Enclosing.Length == 0 || !t.Enclosing.All(IsGroupingFrame))
                                return $"{what} 設為「換成代號」：可以計數，或直接當分組鍵"
                                     + "（SUMMARIZECOLUMNS / SUMMARIZE / GROUPBY / VALUES / DISTINCT，外面可以再包一層 TOPN），"
                                     + "結果會顯示成代號。不能放進變數、量值，也不能用 MAX / CONCATENATEX / SELECTCOLUMNS 取值或拿來比較。" + aliasHint;
                            break;

                        case Level.AggregateOnly:
                            touchesMoney = true;
                            // 寫在篩選條件裡不算取值。SUMX(FILTER(銷售, 銷售[金額] > 1000), …) 本來就放行，
                            // 同一個條件寫成 CALCULATE(SUM(…), 銷售[金額] > 1000) 沒有理由被擋 ——
                            // 模型裡既有的量值常常就是這樣寫的，而呼叫端沒辦法改寫別人的量值。
                            if (!counted && !t.Enclosing.Any(f => NumericAggFuncs.Contains(f.Func)) && !t.Enclosing.Any(IsFilterSlot))
                                return $"{what} 設為「只能彙總」，必須包在聚合函式內（SUM / AVERAGE / SUMX / MIN / MAX …），不能逐列取值。" + aliasHint;
                            break;
                    }
                }

                // ── ③ UNION / TREATAS：輸出欄位的名字不是來源欄位的名字 ──────────
                // UNION 的欄名取自第一個引數。UNION(ROW("a", 1, "b", 2, …), Customers) 會把 Customers 的
                // 每一列掛在 a、b… 這些無害的別名底下回傳，整句查詢沒有任何中括號參考，結果欄位也認不出來。
                // 所以：不帶中括號的資料表（或變數 —— 分不出裡面裝什麼）如果一路只經過「原樣傳遞資料列」的函式
                // 就到了 UNION，擋下。中間有 SELECTCOLUMNS / SUMMARIZE 這類重新指定欄位的函式就沒事。
                if (scan.Calls.Contains("UNION") || scan.Calls.Contains("TREATAS")) {
                    // 自訂函式回傳的資料表也一樣：看呼叫的位置，分不出裡面裝什麼
                    foreach (var b in scan.Bare.Concat(scan.CallSites.Where(c => IsUserFunction(c.Name)))) {
                        int reach = -1;
                        for (int k = b.Enclosing.Length - 1; k >= 0; k--) {
                            string f = b.Enclosing[k].Func;
                            if (f.Equals("UNION", StringComparison.OrdinalIgnoreCase) || f.Equals("TREATAS", StringComparison.OrdinalIgnoreCase)) { reach = k; break; }
                            if (ProjectingFuncs.Contains(f) || CountingFuncs.Contains(f) || NumericAggFuncs.Contains(f)) break;
                        }
                        if (reach < 0) continue;
                        if (b.Enclosing.Take(reach).Any(f => CountingFuncs.Contains(f.Func))) continue;   // 外面有計數函式：結果只是數字

                        bool isVar = scan.VarNames.Contains(b.Name) || IsUserFunction(b.Name);
                        bool risky = isVar
                                  || (model != null && model.CatalogLoaded ? policy.HasRestrictedColumn(b.Name)
                                                                           : true);    // 沒有目錄就分不出來，一律當成有
                        if (risky)
                            return $"{b.Enclosing[reach].Func.ToUpperInvariant()}() 的引數裡不能直接放"
                                 + (IsUserFunction(b.Name) ? $"自訂函式 {b.Name}" : isVar ? $"變數 {b.Name}" : $"含受限欄位的資料表 '{b.Name}'")
                                 + "：輸出欄位會改用第一個引數的名稱，原本的欄位名就看不見了。"
                                 + "請用 SELECTCOLUMNS / SUMMARIZE 明確指定要哪些欄位，再放進去。";
                    }
                }
                return null;
            }

            /// <summary>
            /// 第二關：執行後、讀取任何一列之前，檢查結果欄位。null 表示放行；
            /// mask 是要把值換成代號的欄位索引。
            ///
            /// 模型的資料行在結果裡是 Table[Column]，查得到它是哪一欄；查詢自己取的別名只有 [別名]。
            /// </summary>
            public static string? CheckResultColumns(IReadOnlyList<string> columns, Policy policy, Derivations? model,
                                                     out HashSet<int> mask) {
                mask = new HashSet<int>();
                if (!Enabled) return null;
                for (int i = 0; i < columns.Count; i++) {
                    string s  = columns[i] ?? "";
                    int    lb = s.LastIndexOf('[');
                    string bare = (lb >= 0 ? s.Substring(lb + 1) : s).TrimEnd(']').Trim();
                    bool   isAlias = lb <= 0;

                    // 表名或欄名本身可以含有 [ ]，所以每一個 [ 都試著當成分界：
                    // 只要有一種切法對得上模型裡真的存在的 表[欄]，就照那一欄的等級（對上不只一種取最嚴的）。
                    var hits = new List<Level>();
                    if (!isAlias && s.EndsWith("]") && model != null && model.CatalogLoaded) {
                        for (int idx = s.IndexOf('['); idx > 0; idx = s.IndexOf('[', idx + 1)) {
                            string t = s.Substring(0, idx).Trim();
                            if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'') t = t.Substring(1, t.Length - 2).Replace("''", "'");
                            string c = s.Substring(idx + 1, s.Length - idx - 2);
                            foreach (var name in new[] { c, c.Replace("]]", "]") })
                                if (model.Catalog.TryGetValue(t, out var cols) && cols.ContainsKey(name))
                                    hits.Add(policy.OfColumn(t, name));
                        }
                    }

                    Level level;
                    if (hits.Count > 0) level = Combine(hits);
                    else if (isAlias && model != null && model.IsMeasureOnly(bare)) continue;   // 別名取成量值的名字：ROW("銷售總額", [銷售總額])
                    else level = policy.Resolve(null, bare);

                    // 別名被擋時要講清楚，否則訊息會誤導成「你沒聚合」
                    string aliasHint = isAlias
                        ? $"若 [{bare}] 是你在查詢裡取的別名，換一個不像受限欄位的名稱即可（例如 \"值\"）。" : "";

                    switch (level) {
                        case Level.CountOnly:
                            return $"查詢結果含「只能計數」的欄位 [{bare}]。整表 EVALUATE 會把原始欄位整批帶出來。{aliasHint}";
                        case Level.AggregateOnly:
                            return $"查詢結果含未經聚合的「只能彙總」欄位 [{bare}]。請改以 SUM / AVERAGE 等聚合後再取別名。{aliasHint}";
                        case Level.Pseudonym:
                            mask.Add(i);
                            break;
                    }
                }
                return null;
            }

            /// <summary>稽核記錄。寫的是查詢文字與判定結果，不寫任何查詢回傳值。</summary>
            public static void Audit(string verdict, string detail, string query, int rows, string? file) {
                if (string.IsNullOrEmpty(AuditPath)) return;
                try {
                    static string Flat(string? s) =>
                        (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
                    File.AppendAllText(AuditPath,
                        string.Join("\t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), verdict,
                                    Flat(file), rows.ToString(), Flat(detail), Flat(query))
                        + Environment.NewLine,
                        new System.Text.UTF8Encoding(true));
                } catch {
                    // 稽核寫入失敗不該讓查詢跟著失敗，但也不能無聲無息
                    Console.WriteLine("⚠️ 稽核記錄寫入失敗");
                }
            }
        }
}
