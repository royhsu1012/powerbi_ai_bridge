namespace PBIBridgeCSharp {

        public static partial class DataGuard {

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
        }
}
