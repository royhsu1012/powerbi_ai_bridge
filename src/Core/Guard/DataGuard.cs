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
        public static partial class DataGuard {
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

        }
}
