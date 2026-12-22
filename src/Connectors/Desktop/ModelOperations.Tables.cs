using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

        public static string OpAddColumn(Model model, AddColumnRequest req) {
            var table = FindTable(model, req.TableName);
            if (string.IsNullOrWhiteSpace(req.ColumnName)) throw new OpException("❌ ColumnName 不可為空");

            // ── 來源資料行：M 腳本新輸出的欄位 ────────────────────────────────
            // 用 API 改 M 讓查詢多輸出一欄時，模型不會自己長出那個資料行 ——
            // 結構偵測是 Desktop「套用查詢」時才做的事。沒有這一步，新欄位就只能從 M 裡拿掉。
            if (!string.IsNullOrWhiteSpace(req.SourceColumn)) {
                if (!string.IsNullOrWhiteSpace(req.Expression))
                    throw new OpException("❌ SourceColumn 與 Expression 只能擇一：前者對應 M 輸出的欄位，後者是 DAX 計算資料行");
                if (!table.Partitions.Any(p => p.Source is MPartitionSource))
                    throw new OpException($"❌ 資料表 '{req.TableName}' 沒有 M 分割區（計算表／計算群組沒有來源資料行）");
                if (table.Columns.Find(req.ColumnName) != null)
                    throw new OpException($"❌ '{req.TableName}'[{req.ColumnName}] 已存在");
                if (string.IsNullOrWhiteSpace(req.DataType))
                    throw new OpException("❌ 來源資料行必須指定 DataType（text / int / decimal / currency / bool / date），要與 M 輸出的型別一致");
                table.Columns.Add(new DataColumn {
                    Name = req.ColumnName, DataType = ParseDataType(req.DataType), SourceColumn = req.SourceColumn
                });
                return $"來源資料行 '{req.TableName}'[{req.ColumnName}] 已新增（對應 M 輸出的 [{req.SourceColumn}]）。"
                     + "⚠️ 要重新整理這張表才會有資料；M 沒有輸出這個欄位的話重新整理會失敗，屆時請刪掉這個資料行";
            }
            if (string.IsNullOrWhiteSpace(req.Expression))
                throw new OpException("❌ 計算資料行需要 Expression（DAX）。要對應 M 輸出的新欄位請改給 SourceColumn");

            // 同名計算資料行已存在 → 覆蓋公式
            var existingCol = table.Columns.Find(req.ColumnName);
            if (existingCol is CalculatedColumn calcCol) {
                calcCol.Expression = req.Expression;
                if (!string.IsNullOrWhiteSpace(req.DataType)) calcCol.DataType = ParseDataType(req.DataType);
                return $"計算資料行 '{req.TableName}'[{req.ColumnName}] 已覆蓋更新";
            }
            if (existingCol != null)
                throw new OpException($"❌ '{req.TableName}'[{req.ColumnName}] 已存在且不是計算資料行（類型：{existingCol.Type}），無法覆寫");

            table.Columns.Add(new CalculatedColumn {
                Name = req.ColumnName, Expression = req.Expression, DataType = ParseDataType(req.DataType)
            });
            return $"計算資料行 '{req.TableName}'[{req.ColumnName}] 已新增";
        }

        // ── 表格結構 ──────────────────────────────────────────────────────────

        /// <summary>沒寫 Kind 就是計算表。端點用它決定要不要回報列數，和 OpCreateTable 的判斷是同一個。</summary>
        public static bool IsCalculatedKind(string? kind) => (kind ?? "calculated").ToLower() is "calculated" or "dax";

        public static string OpCreateTable(Model model, CreateTableRequest req) {
            if (string.IsNullOrWhiteSpace(req.TableName)) throw new OpException("❌ TableName 不可為空");
            if (model.Tables.Find(req.TableName) != null) throw new OpException($"❌ 表格 '{req.TableName}' 已存在");

            string kind = (req.Kind ?? "calculated").ToLower();
            Table t;

            switch (kind) {
                case "calculated" or "dax":
                    if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 計算表需要 Expression（DAX）");
                    t = new Table { Name = req.TableName };
                    // 計算表的資料行由引擎依 DAX 結果自動推導，不要手動指定
                    t.Partitions.Add(new Partition {
                        Name = req.TableName,
                        Source = new CalculatedPartitionSource { Expression = req.Expression }
                    });
                    break;

                case "m" or "powerquery":
                    if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ M 表格需要 Expression（M 腳本）");
                    if (req.Columns == null || req.Columns.Length == 0)
                        throw new OpException("❌ M 表格必須明確指定 Columns（引擎不會自動推導 TOM 建立的 M 表結構）");
                    t = new Table { Name = req.TableName };
                    foreach (var c in req.Columns) {
                        t.Columns.Add(new DataColumn {
                            Name         = c.Name,
                            DataType     = ParseDataType(c.DataType),
                            SourceColumn = string.IsNullOrWhiteSpace(c.SourceColumn) ? c.Name : c.SourceColumn
                        });
                    }
                    t.Partitions.Add(new Partition {
                        Name = req.TableName,
                        Source = new MPartitionSource { Expression = req.Expression }
                    });
                    break;

                case "measureholder" or "holder":
                    t = CreateMeasureHolderTable(req.TableName);
                    break;

                default:
                    throw new OpException($"❌ 不支援的 Kind: {req.Kind}（可用 calculated / m / measureHolder）");
            }

            t.IsHidden = req.IsHidden ?? false;
            model.Tables.Add(t);
            if (IsCalculatedKind(kind)) {
                // TOM 建的計算表不會自己算：沒有資料列，查詢報「需要重新計算」，直到有人重新整理它。
                // 引用它的量值若在那之前寫進去，Desktop 曾經卡在「執行中」、存不了檔（P-047）。
                // 所以在同一次存檔裡一併計算（批次也一樣）。計算表沒有資料來源，full 只是照公式重算這張表。
                // 沒連到引擎的模型（單元測試的假模型）不能要求重新整理：TOM 會丟「disconnected object … cannot be refreshed」。
                if (model.Server == null) return $"計算表 '{req.TableName}' 已建立（沒連到引擎，沒有計算）";
                t.RequestRefresh(RefreshType.Full);
                return $"計算表 '{req.TableName}' 已建立，寫入時一併計算";
            }
            return $"表格 '{req.TableName}' 已建立（{kind}）";
        }

        /// <summary>
        /// 計算表建好、存檔（含計算）之後的檢查與回報。公式有錯時引擎照樣存進去，留下一張沒有資料行的表（P-048），
        /// 所以重新連線，從引擎讀這張表的狀態；壞掉的就拿掉再回失敗：留著的話，改好公式重建會撞到「已存在」。
        /// </summary>
        /// <param name="live">建表那條連線上的模型，用來拿掉壞掉的表。</param>
        public static object AfterCreateCalculatedTable(Model live, int port, string table, long elapsedMs) {
            string? problem, checkNote = null;
            try { problem = CalculatedTableProblemOnEngine(port, table); }
            catch (Exception ex) { problem = null; checkNote = $"沒能確認公式有沒有錯（{ex.Message}），跑 Test-PbiModel -Text 看一下"; }

            if (problem != null) {
                string removed;
                try {
                    live.Tables.Remove(live.Tables[table]);
                    live.SaveChanges();
                    removed = "已經拿掉這張表，改好公式再建一次";
                } catch (Exception ex) {
                    removed = $"這張表沒能拿掉（{ex.Message}），請 Remove-PbiTable '{table}' 之後再重建";
                }
                // 引擎的訊息自己就以句號結尾，不拿掉會變成「。。」
                throw new OpException($"❌ 計算表 '{table}' 的公式有錯：{problem.TrimEnd('。', '.', ' ')}。{removed}");
            }

            try {
                long rows = CountRows(port, table);
                string? note = rows == 0 ? "算出來是 0 列。先用 Invoke-Dax 單獨跑這段公式，確認篩選條件沒有篩掉全部資料，再寫引用它的量值" : null;
                return new {
                    message = $"計算表 '{table}' 已建立並計算完成：{rows:N0} 列",
                    Calculated = true, Rows = (long?)rows, ElapsedMs = elapsedMs, note = note ?? checkNote
                };
            } catch (Exception ex) {
                // 表已經建好也算完了，只是列數沒讀到：不能回失敗，否則會被當成沒建、再建一次
                return new {
                    message = $"計算表 '{table}' 已建立並計算完成",
                    Calculated = true, Rows = (long?)null, ElapsedMs = elapsedMs,
                    note = (string?)$"列數沒有讀到（{ex.Message}）。用 Invoke-Dax 查 COUNTROWS 確認"
                };
            }
        }

        /// <summary>
        /// 另開一條連線讀引擎上的這張表：看的是引擎存下來的狀態（推導出來的資料行、分割區上的錯誤），
        /// 不靠建表那條連線上的物件有沒有同步回來。
        /// </summary>
        static string? CalculatedTableProblemOnEngine(int port, string table) {
            using var server = new Server();
            server.Connect($"Data Source=localhost:{port};");
            var model = server.Databases[0].Model;
            var t = model.Tables.Find(table);
            return t == null ? "存檔之後在引擎上找不到這張表"
                             : ModelValidation.CalculatedTableProblem(t, DerivationLoader.FromModel(model));
        }

        /// <summary>
        /// 計算表算完之後的列數。這個數字本來就看得到（儲存統計 DISCOVER_STORAGE_TABLES 的列數在白名單裡），
        /// 整張表的 COUNTROWS 不碰任何資料行，所以不經過查詢檢查。
        /// </summary>
        public static long CountRows(int port, string table) {
            using var conn = new Microsoft.AnalysisServices.AdomdClient.AdomdConnection($"Data Source=localhost:{port};");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"EVALUATE ROW(\"n\", COUNTROWS('{table.Replace("'", "''")}'))";
            using var reader = cmd.ExecuteReader();
            // 空表的 COUNTROWS 是 BLANK，不是 0
            return reader.Read() && !reader.IsDBNull(0) ? Convert.ToInt64(reader.GetValue(0)) : 0;
        }

        // 改計算表的 DAX 公式。刪掉重建會連帶丟掉計算資料行、關聯、格式與說明，所以就地改 CalculatedPartitionSource。
        // 引擎依新公式重新推導資料行：同名的資料行保留設定，消失的資料行若還被引用，Test-PbiModel 會看到。
        // 不需要確認視窗：DAX 每次查詢都會展開掃描（M 才要，見 DataShapeGate）。
        public static string OpSetTableExpression(Model model, TableExpressionRequest req) {
            var table = FindTable(model, req.TableName);
            if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 計算表需要 Expression（DAX）");
            var src = table.Partitions.Select(p => p.Source).OfType<CalculatedPartitionSource>().FirstOrDefault()
                ?? throw new OpException($"❌ '{req.TableName}' 不是計算表（M 表請用 Set-PbiMQuery，計算群組請用 Set-PbiCalcItem）");
            if (src.Expression == req.Expression) return $"計算表 '{req.TableName}' 的公式沒有變";
            src.Expression = req.Expression;
            return $"計算表 '{req.TableName}' 的公式已更新。要 Invoke-PbiRefresh -Table '{req.TableName}' 才會依新公式重算";
        }

        public static string OpDeleteTable(Model model, TableRefRequest req) {
            var table = FindTable(model, req.TableName);

            // 先擋掉還有關聯線指著它的情況 —— 直接刪會讓模型進入不一致狀態
            var refs = model.Relationships.OfType<SingleColumnRelationship>()
                            .Where(r => r.FromTable.Name == req.TableName || r.ToTable.Name == req.TableName)
                            .Select(r => $"'{r.FromTable.Name}'[{r.FromColumn.Name}] → '{r.ToTable.Name}'[{r.ToColumn.Name}]")
                            .ToList();
            if (refs.Count > 0)
                throw new OpException($"❌ 表格 '{req.TableName}' 仍有 {refs.Count} 條關聯線，請先刪除：{string.Join("; ", refs)}");

            int measureCount = table.Measures.Count;
            model.Tables.Remove(table);
            return $"表格 '{req.TableName}' 已刪除（含 {measureCount} 個量值）";
        }

        public static string OpDeleteColumn(Model model, ColumnRefRequest req) {
            var table = FindTable(model, req.TableName);
            var col   = FindColumn(table, req.ColumnName);

            var refs = model.Relationships.OfType<SingleColumnRelationship>()
                            .Where(r => (r.FromTable.Name == req.TableName && r.FromColumn.Name == req.ColumnName) ||
                                        (r.ToTable.Name   == req.TableName && r.ToColumn.Name   == req.ColumnName))
                            .ToList();
            if (refs.Count > 0)
                throw new OpException($"❌ 資料行 '{req.TableName}'[{req.ColumnName}] 仍被 {refs.Count} 條關聯線使用，請先刪除關聯");

            string kind = col.Type.ToString();
            table.Columns.Remove(col);
            return $"資料行 '{req.TableName}'[{req.ColumnName}] 已刪除（類型：{kind}）" +
                   (col.Type == ColumnType.Data ? "。⚠️ 這是來源資料行，下次重新整理時可能會依 M 腳本重新出現" : "");
        }

        public static string OpSetColumnProps(Model model, ColumnPropsRequest req) {
            var table = FindTable(model, req.TableName);
            var col   = FindColumn(table, req.ColumnName);
            var changed = new List<string>();

            // 先檢查完再動手：批次設成「失敗也繼續」時，改到一半的內容會跟著存進去
            var sortBy = string.IsNullOrEmpty(req.SortByColumn) ? null : FindColumn(table, req.SortByColumn);
            AggregateFunction? summarizeBy = req.SummarizeBy?.ToLower() switch {
                null            => null,
                "none"          => AggregateFunction.None,
                "default"       => AggregateFunction.Default,
                "sum"           => AggregateFunction.Sum,
                "min"           => AggregateFunction.Min,
                "max"           => AggregateFunction.Max,
                "count"         => AggregateFunction.Count,
                "average"       => AggregateFunction.Average,
                "distinctcount" => AggregateFunction.DistinctCount,
                _ => throw new OpException($"❌ 不支援的 SummarizeBy: {req.SummarizeBy}")
            };
            if (req.DataType != null && col is not CalculatedColumn)
                throw new OpException("❌ 只有計算資料行能改資料類型；來源資料行的類型由 Power Query 決定，請改 M 腳本");
            var dataType = ParseDataType(req.DataType ?? "");

            if (req.FormatString  != null) { col.FormatString  = req.FormatString;  changed.Add("FormatString"); }
            if (req.DisplayFolder != null) { col.DisplayFolder = req.DisplayFolder; changed.Add("DisplayFolder"); }
            if (req.Description   != null) { col.Description   = req.Description;   changed.Add("Description"); }
            if (req.DataCategory  != null) { col.DataCategory  = req.DataCategory;  changed.Add("DataCategory"); }
            if (req.IsHidden.HasValue)     { col.IsHidden      = req.IsHidden.Value; changed.Add("IsHidden"); }

            if (req.SortByColumn != null) {
                col.SortByColumn = sortBy;
                changed.Add("SortByColumn");
            }
            if (req.SummarizeBy != null) {
                col.SummarizeBy = summarizeBy!.Value;
                changed.Add("SummarizeBy");
            }
            if (req.DataType != null) {
                col.DataType = dataType;
                changed.Add("DataType");
            }

            if (changed.Count == 0) throw new OpException("❌ 沒有指定任何要變更的屬性");
            return $"資料行 '{req.TableName}'[{req.ColumnName}] 已更新：{string.Join(", ", changed)}";
        }
        }
}
