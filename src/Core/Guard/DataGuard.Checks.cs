using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

        public static partial class DataGuard {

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
