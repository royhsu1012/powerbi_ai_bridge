using Microsoft.AnalysisServices.Tabular;
// 只引入需要的型別：AdomdClient 與 Tabular 都有 Measure 型別，整個引入會模稜兩可
using AdomdConnection = Microsoft.AnalysisServices.AdomdClient.AdomdConnection;
using static PBIBridgeCSharp.DataGuard;

namespace PBIBridgeCSharp {

        /// <summary>從執行中的模型載入 DataGuard 要檢查的定義與欄位目錄。判定本身在 Core。</summary>
        public static class DerivationLoader {
                /// <summary>從 TOM 模型建立欄位目錄（設定畫面用；查詢路徑走的是 DMV 版的 LoadDerivations）。</summary>
                public static Derivations FromModel(Model model) {
                    var d = new Derivations();
                    foreach (var t in model.Tables) {
                        var cols = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                        foreach (var c in t.Columns) {
                            if (c.Type == ColumnType.RowNumber) continue;
                            cols[c.Name] = c.DataType == DataType.Int64 || c.DataType == DataType.Double || c.DataType == DataType.Decimal;
                            d.ColumnNames.Add(Norm(c.Name));
                            if (!string.IsNullOrEmpty(c.LineageTag)) d.TagToColumn[c.LineageTag] = (t.Name, c.Name);
                        }
                        d.Catalog[t.Name] = cols;
                        foreach (var m in t.Measures) d.MeasureNames.Add(m.Name);
                    }
                    d.CatalogLoaded = true;
                    d.NamesLoaded   = true;
                    return d;
                }

            /// <summary>
            /// 讀取模型的衍生定義與欄位目錄。
            ///
            /// ⚠️ 這裡刻意「不做快取」。曾經放過 60 秒快取，那是個漏洞：
            ///    /api/upsert-measure 不受本管制（它是寫入端點），所以可以先建一個
            ///    [x] = MAX(Customers[account name])，再趁快取沒更新時查詢它 ——
            ///    展開查不到新量值，結果欄位又是別名，兩道掃描都會放行。
            ///    而且快取連正常流程都是錯的：Set-PbiMeasure 後馬上驗算是日常操作。
            ///    一次 DMV 往返只有幾毫秒，拿它換掉一個繞道通道非常划算。
            /// </summary>
            public static Derivations LoadDerivations(AdomdConnection conn) {
                var d = new Derivations();

                bool Slurp(string sql, Action<System.Data.IDataRecord> take) {
                    try {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = sql;
                        using var rd = cmd.ExecuteReader();
                        while (rd.Read()) take(rd);
                        return true;
                    } catch {
                        return false;       // 缺了要不要緊由呼叫端決定（見 Fail）
                    }
                }
                // 少讀到一份定義不是「比較嚴」，而是比較鬆：量值沒讀到，[某量值] 就不會被展開，
                // 藏在裡面的 MAX(客戶[名稱]) 也就沒人檢查。所以記下來，由呼叫端把查詢擋掉。
                void Fail(string view) { d.LoadFailed = true; d.LoadProblem ??= view; }
                void AddDef(string? name, string? expr) {
                    if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(expr)) return;
                    if (!d.ByToken.TryGetValue(name!, out var list)) d.ByToken[name!] = list = new List<string>();
                    list.Add(expr!);
                }

                bool okMeasures = Slurp("SELECT [Name], [Expression] FROM $SYSTEM.TMSCHEMA_MEASURES", r => {
                    string? n = r[0]?.ToString();
                    if (!string.IsNullOrWhiteSpace(n)) d.MeasureNames.Add(n!.Trim());
                    AddDef(n, r[1]?.ToString());
                });
                if (!okMeasures) Fail("TMSCHEMA_MEASURES");

                var tableNames  = new Dictionary<string, string>();         // 資料表 ID → 名稱
                var columnNames = new Dictionary<string, (string Table, string Column)>();   // 資料行 ID → 位置
                bool okTables = Slurp("SELECT [ID], [Name] FROM $SYSTEM.TMSCHEMA_TABLES", r => {
                    string? id = r[0]?.ToString(), n = r[1]?.ToString();
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(n)) {
                        tableNames[id!] = n!;
                        if (!d.Catalog.ContainsKey(n!)) d.Catalog[n!] = new(StringComparer.OrdinalIgnoreCase);
                    }
                });
                if (!okTables) Fail("TMSCHEMA_TABLES");

                // 計算資料行：把客戶名稱複製到一個不在管制清單裡的新欄名，是最直覺的洗資料手法。
                // 一般資料行的 Expression 是空的，AddDef 會濾掉；但名稱全部都要記（見 IsMeasureOnly）。
                // 計算表的資料行名稱在 InferredName，不在 ExplicitName —— 兩個都收。
                // Type：1 一般、2 計算、3 RowNumber（系統用，不算）、4 計算表的資料行。
                // DataType：6 整數、8 小數、10 貨幣是數值；1（自動）與 19（未知）要改看 Inferred。
                static bool IsNumericType(string? code) => code == "6" || code == "8" || code == "10";
                bool okColumns = Slurp(
                    "SELECT [TableID], [ExplicitName], [InferredName], [Expression], [Type], [ExplicitDataType], [InferredDataType], [ID] "
                  + "FROM $SYSTEM.TMSCHEMA_COLUMNS", r => {
                    string? explicitName = r[1]?.ToString(), inferred = r[2]?.ToString();
                    string? name = string.IsNullOrEmpty(explicitName) ? inferred : explicitName;
                    if (!string.IsNullOrWhiteSpace(explicitName)) d.ColumnNames.Add(Norm(explicitName!));
                    if (!string.IsNullOrWhiteSpace(inferred))     d.ColumnNames.Add(Norm(inferred!));
                    AddDef(name, r[3]?.ToString());
                    if (r[4]?.ToString() == "3" || string.IsNullOrEmpty(name)) return;
                    if (tableNames.TryGetValue(r[0]?.ToString() ?? "", out var table)) {
                        string? type = r[5]?.ToString();
                        if (string.IsNullOrEmpty(type) || type == "1" || type == "19") type = r[6]?.ToString();
                        d.Catalog[table][name!] = IsNumericType(type);
                        columnNames[r[7]?.ToString() ?? ""] = (table, name!);
                    }
                });
                d.CatalogLoaded = okTables && okColumns;
                // LineageTag 另外查：舊的相容性層級沒有這個欄位，查不到就算了（逐欄設定改用名稱對應），
                // 不能因為它讓整份目錄讀取失敗。
                if (d.CatalogLoaded)
                    Slurp("SELECT [ID], [LineageTag] FROM $SYSTEM.TMSCHEMA_COLUMNS", r => {
                        string? tag = r[1]?.ToString();
                        if (!string.IsNullOrEmpty(tag) && columnNames.TryGetValue(r[0]?.ToString() ?? "", out var where))
                            d.TagToColumn[tag!] = where;
                    });
                if (!okColumns) {
                    // 退回舊的查詢：沒有目錄（判定改用比較嚴的那一套），但名單與計算資料行的定義照樣要有
                    d.Catalog.Clear();
                    okColumns = Slurp("SELECT [ExplicitName], [InferredName], [Expression] FROM $SYSTEM.TMSCHEMA_COLUMNS", r => {
                        string? explicitName = r[0]?.ToString(), inferred = r[1]?.ToString();
                        if (!string.IsNullOrWhiteSpace(explicitName)) d.ColumnNames.Add(Norm(explicitName!));
                        if (!string.IsNullOrWhiteSpace(inferred))     d.ColumnNames.Add(Norm(inferred!));
                        AddDef(string.IsNullOrEmpty(explicitName) ? inferred : explicitName, r[2]?.ToString());
                    });
                    if (!okColumns) Fail("TMSCHEMA_COLUMNS");
                }
                d.NamesLoaded = okMeasures && okColumns;

                // 計算表：同理，但參考時不帶中括號。
                //
                // ⚠️ 這裡必須只取 Type = 2（Calculated），**絕對不能連 M 分割區一起拿**。
                //    曾經全拿過，結果是把 M 腳本接進 DAX 掃描文字 —— M 同樣用 [欄位]
                //    中括號語法，卻沒有 SUM/DISTINCTCOUNT 這種 DAX 聚合脈絡，於是
                //    M 裡每個欄位參考都被判成「裸露引用」，任何碰到該表的合法查詢
                //    全部誤擋（實測：SUM([amount]) 被回報成 [opportunity id] 違規）。
                //    過度納入在這裡不是「比較嚴」，是直接壞掉。
                try {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT [Name], [QueryDefinition], [Type] FROM $SYSTEM.TMSCHEMA_PARTITIONS";
                    using var rd = cmd.ExecuteReader();
                    while (rd.Read()) {
                        string? n = rd[0]?.ToString();
                        string? e = rd[1]?.ToString();
                        if (string.IsNullOrEmpty(n) || string.IsNullOrWhiteSpace(e)) continue;
                        if (!int.TryParse(rd[2]?.ToString(), out int type) || type != 2) continue; // 2 = Calculated
                        if (!d.ByTable.TryGetValue(n!, out var defs)) d.ByTable[n!] = defs = new List<string>();
                        defs.Add(e!);
                    }
                } catch {
                    // 計算表的定義沒讀到：EVALUATE 計算表 回來的是計算表自己的欄名，
                    // 結果欄位那一關認不出它是從哪個受限欄位複製來的
                    Fail("TMSCHEMA_PARTITIONS");
                }

                // 計算群組：計算項目的運算式會「取代」量值的計算，卻不屬於任何量值的定義。
                // 建一個內容是 MAX(客戶[名稱]) 的計算項目，再用 CALCULATE([任何量值], 計算群組[項目] = "那一項")
                // 套用它，取值的運算式就完全不在查詢文字裡，也不在任何量值的定義裡。
                // 所以查詢只要提到計算群組（表名，或它的資料行），就把那個群組每個項目的運算式接進來檢查。
                var groupTable = new Dictionary<string, string>();          // 計算群組 ID → 資料表名稱
                bool okGroups = Slurp("SELECT [ID], [TableID] FROM $SYSTEM.TMSCHEMA_CALCULATION_GROUPS", r => {
                    if (tableNames.TryGetValue(r[1]?.ToString() ?? "", out var t)) groupTable[r[0]?.ToString() ?? ""] = t;
                });
                // 相容性層級確定低於 level。讀不到層級時一律回 false：不確定就當成失敗。
                bool IsOlderThan(int level) {
                    int compat = 0;
                    bool okCompat = Slurp("SELECT [COMPATIBILITY_LEVEL] FROM $SYSTEM.DBSCHEMA_CATALOGS",
                                          r => { if (int.TryParse(r[0]?.ToString(), out int c) && c > compat) compat = c; });
                    return okCompat && compat != 0 && compat < level;
                }
                // 相容性層級低於 1470 的模型不可能有計算群組，引擎也可能連這個檢視都不給查 —— 那種情況不算失敗。
                if (!okGroups && !IsOlderThan(1470)) Fail("TMSCHEMA_CALCULATION_GROUPS");
                if (groupTable.Count > 0 &&
                    !Slurp("SELECT [CalculationGroupID], [Expression] FROM $SYSTEM.TMSCHEMA_CALCULATION_ITEMS", r => {
                        string? expr = r[1]?.ToString();
                        if (string.IsNullOrWhiteSpace(expr) || !groupTable.TryGetValue(r[0]?.ToString() ?? "", out var t)) return;
                        if (!d.ByTable.TryGetValue(t, out var defs)) d.ByTable[t] = defs = new List<string>();
                        defs.Add(expr!);
                        if (d.Catalog.TryGetValue(t, out var cols))
                            foreach (var c in cols.Keys) AddDef(c, expr);
                    })) Fail("TMSCHEMA_CALCULATION_ITEMS");

                // 使用者定義函式：查詢呼叫 TopName() 時，取值的運算式只在函式的定義裡。
                // 相容性層級低於 1702 的模型不可能有函式。
                bool okFunctions = Slurp("SELECT [Name], [Expression] FROM $SYSTEM.TMSCHEMA_FUNCTIONS", r => {
                    string? n = r[0]?.ToString(), body = r[1]?.ToString();
                    if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(body)) return;
                    if (!d.ByFunction.TryGetValue(n!.Trim(), out var bodies)) d.ByFunction[n!.Trim()] = bodies = new List<string>();
                    bodies.Add(body!);
                });
                if (!okFunctions && !IsOlderThan(1702)) Fail("TMSCHEMA_FUNCTIONS");

                return d;
            }
        }
}
