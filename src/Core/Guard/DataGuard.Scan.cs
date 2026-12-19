using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

        public static partial class DataGuard {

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
        }
}
