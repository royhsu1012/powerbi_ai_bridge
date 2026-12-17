using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static class ModelOperations {

        // =====================================================================
        // 寫入操作（Op*）—— 單一端點與 /api/batch 共用同一份實作
        //   · 一律只改動模型物件，不呼叫 SaveChanges（由呼叫端決定何時存）
        //   · 找不到物件或參數不合法時丟 OpException
        // =====================================================================

        public static string OpUpsertMeasure(Model model, UpsertMeasureRequest req) {
            var table = FindTable(model, req.TableName);
            if (string.IsNullOrWhiteSpace(req.MeasureName)) throw new OpException("❌ MeasureName 不可為空");

            var existing = table.Measures.Find(req.MeasureName);
            string verb;
            if (existing != null) {
                if (!string.IsNullOrWhiteSpace(req.Expression)) existing.Expression = req.Expression;
                if (!string.IsNullOrEmpty(req.FormatString))  existing.FormatString  = req.FormatString;
                if (!string.IsNullOrEmpty(req.Description))   existing.Description   = req.Description;
                if (req.DisplayFolder != null)                existing.DisplayFolder = req.DisplayFolder;
                if (req.IsHidden.HasValue)                    existing.IsHidden      = req.IsHidden.Value;
                verb = "已覆蓋更新";
            } else {
                if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 新增量值時 Expression 不可為空");
                table.Measures.Add(new Measure {
                    Name          = req.MeasureName,
                    Expression    = req.Expression,
                    FormatString  = req.FormatString  ?? "",
                    Description   = req.Description   ?? "",
                    DisplayFolder = req.DisplayFolder ?? "",
                    IsHidden      = req.IsHidden ?? false
                });
                verb = "已全新建立";
            }
            return $"量值 '{req.TableName}'[{req.MeasureName}] {verb}";
        }

        public static string OpDeleteMeasure(Model model, DeleteMeasureRequest req) {
            var table   = FindTable(model, req.TableName);
            var measure = table.Measures.Find(req.MeasureName)
                          ?? throw new OpException($"找不到量值: {req.MeasureName}", 404);
            table.Measures.Remove(measure);
            return $"量值 '{req.TableName}'[{req.MeasureName}] 已刪除";
        }

        public static string OpMoveMeasure(Model model, MoveMeasureRequest req) {
            var fromTable = model.Tables.Find(req.FromTable)
                            ?? throw new OpException($"找不到來源表格: {req.FromTable}", 404);
            var measure = fromTable.Measures.Find(req.MeasureName)
                          ?? throw new OpException($"找不到量值: {req.MeasureName}", 404);

            string expr = measure.Expression, fmt = measure.FormatString,
                   desc = measure.Description, folder = measure.DisplayFolder;
            bool hidden = measure.IsHidden;

            // 目標表格不存在時，自動建立一張「量值專用表」（單一隱藏欄位的空殼表）
            var toTable = model.Tables.Find(req.ToTable);
            if (toTable == null) {
                toTable = CreateMeasureHolderTable(req.ToTable);
                model.Tables.Add(toTable);
            }

            fromTable.Measures.Remove(measure);
            toTable.Measures.Add(new Measure {
                Name = req.MeasureName, Expression = expr, FormatString = fmt,
                Description = desc, DisplayFolder = folder, IsHidden = hidden
            });
            return $"量值 [{req.MeasureName}] 已搬移：'{req.FromTable}' → '{req.ToTable}'";
        }

        static Table CreateMeasureHolderTable(string name) {
            var t = new Table { Name = name };
            t.Columns.Add(new DataColumn { Name = "_dummy", DataType = DataType.Int64, IsHidden = true, SourceColumn = "_dummy" });
            t.Partitions.Add(new Partition {
                Name = name,
                Source = new MPartitionSource { Expression = "#table(type table [_dummy = Int64.Type], {{0}})" }
            });
            return t;
        }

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

        // ── M 腳本 ────────────────────────────────────────────────────────────
        //
        // 歷程：OpUpdateM（透過 TOM 覆寫 MPartitionSource.Expression）在 2026-08-06 移除 ——
        // 當時誤以為寫入後 Desktop 會卡在待套用、解不開 —— 2026-09-16 恢復。
        //
        // Power BI Desktop 的 Power Query 文件與 TOM 模型是**兩份獨立的東西**，用 TOM 改
        // MPartitionSource 只動到模型那份。寫入之後 Desktop 的反應有兩種，兩種都實際遇過：
        //   · 顯示「查詢中有暫止的變更尚未套用」→ 使用者按「套用」就會更新（2026-09-16）
        //   · 完全沒有提示 → 資料不會自己重抓，要對那張表跑一次 full refresh，
        //     新的 M 才會套用到資料上（2026-10-01，PBIP 專案）
        // 兩份內容不同時，Desktop 那份有可能把 API 寫進去的 M 蓋掉 —— 所以呼叫端的責任是：
        // 寫完要讓 M 生效（套用或 refresh），再確認留下的是這次寫入的版本。
        //
        // M 多輸出一個欄位時，模型不會自己長出資料行 —— 見 OpAddColumn 的 SourceColumn。
        // PBIP 還有另一條路：M 以 TMDL 檔案存在專案資料夾，可以改檔案再讓 Desktop 重載。
        // 本服務尚未實作也未驗證，要做請先在測試檔上驗證再說。
        // 讀取請用 /api/schema 的 MQuery 欄位（Get-PbiMQuery）。

        /// <summary>
        /// 覆寫資料表的 M 腳本（MPartitionSource.Expression）。
        ///
        /// ⚠️ 這只改「模型」那一份，而且寫入本身不會重抓資料。讓它生效的方式見上方說明；
        /// 生效之後呼叫端要確認留下的 M 是這次寫入的版本。
        /// </summary>
        public static string OpUpdateM(Model model, UpdateMRequest req) {
            if (string.IsNullOrWhiteSpace(req.TableName)) throw new OpException("❌ 缺少 TableName");
            if (string.IsNullOrWhiteSpace(req.Expression))
                throw new OpException("❌ 缺少 Expression —— 請給完整的 let...in，不要給片段");

            var t = model.Tables.Find(req.TableName)
                    ?? throw new OpException($"找不到表格: {req.TableName}", 404);
            var part = t.Partitions.FirstOrDefault(x => x.Source is MPartitionSource)
                    ?? throw new OpException($"❌ 資料表 '{req.TableName}' 沒有 M 分割區（計算表／計算群組沒有 M）");

            var src    = (MPartitionSource)part.Source;
            var before = src.Expression ?? "";
            if (before == req.Expression) return $"'{req.TableName}' 的 M 與現有內容相同，未變更";
            src.Expression = req.Expression;
            return $"已寫入 '{req.TableName}' 的 M（{before.Length} → {req.Expression.Length} 字元）";
        }

        // ── 關聯線 ────────────────────────────────────────────────────────────

        static SingleColumnRelationship? FindRelationship(Model model, string ft, string fc, string tt, string tc) =>
            model.Relationships.OfType<SingleColumnRelationship>().FirstOrDefault(r =>
                r.FromTable.Name  == ft && r.FromColumn.Name == fc &&
                r.ToTable.Name    == tt && r.ToColumn.Name   == tc);

        public static string OpUpsertRelationship(Model model, RelationshipRequest req) {
            var fromTable = FindTable(model, req.FromTable);
            var toTable   = FindTable(model, req.ToTable);
            var fromCol   = FindColumn(fromTable, req.FromColumn);
            var toCol     = FindColumn(toTable,   req.ToColumn);

            var fromCard = (req.FromCardinality ?? "many").ToLower() switch {
                "one" or "1"    => RelationshipEndCardinality.One,
                "many" or "*"   => RelationshipEndCardinality.Many,
                _ => throw new OpException($"❌ 不支援的 FromCardinality: {req.FromCardinality}（可用 one / many）")
            };
            var toCard = (req.ToCardinality ?? "one").ToLower() switch {
                "one" or "1"    => RelationshipEndCardinality.One,
                "many" or "*"   => RelationshipEndCardinality.Many,
                _ => throw new OpException($"❌ 不支援的 ToCardinality: {req.ToCardinality}（可用 one / many）")
            };
            var crossFilter = (req.CrossFilterDirection ?? "single").ToLower() switch {
                "single" or "onedirection" => CrossFilteringBehavior.OneDirection,
                "both" or "bothdirections" => CrossFilteringBehavior.BothDirections,
                "auto" or "automatic"      => CrossFilteringBehavior.Automatic,
                _ => throw new OpException($"❌ 不支援的 CrossFilterDirection: {req.CrossFilterDirection}（可用 single / both / auto）")
            };

            var existing = FindRelationship(model, req.FromTable, req.FromColumn, req.ToTable, req.ToColumn);
            if (existing != null) {
                existing.FromCardinality        = fromCard;
                existing.ToCardinality          = toCard;
                existing.CrossFilteringBehavior = crossFilter;
                existing.IsActive               = req.IsActive ?? existing.IsActive;
                return $"關聯已更新：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]";
            }

            model.Relationships.Add(new SingleColumnRelationship {
                Name                   = Guid.NewGuid().ToString(),
                FromColumn             = fromCol,
                ToColumn               = toCol,
                FromCardinality        = fromCard,
                ToCardinality          = toCard,
                CrossFilteringBehavior = crossFilter,
                IsActive               = req.IsActive ?? true
            });
            return $"關聯已建立：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]（{fromCard}→{toCard}, {crossFilter}）";
        }

        public static string OpDeleteRelationship(Model model, RelationshipRefRequest req) {
            var rel = FindRelationship(model, req.FromTable, req.FromColumn, req.ToTable, req.ToColumn)
                      ?? throw new OpException($"找不到關聯：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]", 404);
            model.Relationships.Remove(rel);
            return $"關聯已刪除：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]";
        }

        // ── 表格結構 ──────────────────────────────────────────────────────────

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
            return $"表格 '{req.TableName}' 已建立（{kind}）";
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

            if (req.FormatString  != null) { col.FormatString  = req.FormatString;  changed.Add("FormatString"); }
            if (req.DisplayFolder != null) { col.DisplayFolder = req.DisplayFolder; changed.Add("DisplayFolder"); }
            if (req.Description   != null) { col.Description   = req.Description;   changed.Add("Description"); }
            if (req.DataCategory  != null) { col.DataCategory  = req.DataCategory;  changed.Add("DataCategory"); }
            if (req.IsHidden.HasValue)     { col.IsHidden      = req.IsHidden.Value; changed.Add("IsHidden"); }

            if (req.SortByColumn != null) {
                col.SortByColumn = req.SortByColumn == ""
                    ? null
                    : FindColumn(table, req.SortByColumn);
                changed.Add("SortByColumn");
            }
            if (req.SummarizeBy != null) {
                col.SummarizeBy = req.SummarizeBy.ToLower() switch {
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
                changed.Add("SummarizeBy");
            }
            if (req.DataType != null) {
                if (col is not CalculatedColumn)
                    throw new OpException("❌ 只有計算資料行能改資料類型；來源資料行的類型由 Power Query 決定，請改 M 腳本");
                col.DataType = ParseDataType(req.DataType);
                changed.Add("DataType");
            }

            if (changed.Count == 0) throw new OpException("❌ 沒有指定任何要變更的屬性");
            return $"資料行 '{req.TableName}'[{req.ColumnName}] 已更新：{string.Join(", ", changed)}";
        }

        // ── 改名（含 DAX 引用改寫）────────────────────────────────────────────

        /// <summary>
        /// 走訪模型中所有 DAX 運算式，套用 rewrite 後回報變更。dryRun 時只回報不寫入。
        /// TOM 改名不會自動更新引用，所以這一步是必要的 —— 少做就會留下壞掉的公式。
        /// </summary>
        static List<object> RewriteAllDax(Model model, Func<string, string> rewrite, bool dryRun) {
            var changes = new List<object>();

            void Apply(string objectPath, string kind, string? before, Action<string> setter) {
                if (string.IsNullOrEmpty(before)) return;
                string after = rewrite(before);
                if (after == before) return;
                changes.Add(new { Object = objectPath, Kind = kind, Before = before, After = after });
                if (!dryRun) setter(after);
            }

            foreach (var t in model.Tables) {
                foreach (var m in t.Measures)
                    Apply($"'{t.Name}'[{m.Name}]", "Measure", m.Expression, v => m.Expression = v);

                foreach (var c in t.Columns.OfType<CalculatedColumn>())
                    Apply($"'{t.Name}'[{c.Name}]", "CalculatedColumn", c.Expression, v => c.Expression = v);

                foreach (var p in t.Partitions.Where(p => p.Source is CalculatedPartitionSource)) {
                    var src = (CalculatedPartitionSource)p.Source;
                    Apply($"'{t.Name}' (計算表)", "CalculatedTable", src.Expression, v => src.Expression = v);
                }

                if (t.CalculationGroup != null) {
                    foreach (var ci in t.CalculationGroup.CalculationItems) {
                        Apply($"'{t.Name}'::{ci.Name}", "CalculationItem", ci.Expression, v => ci.Expression = v);
                        Apply($"'{t.Name}'::{ci.Name} (格式)", "CalculationItemFormat",
                              ci.FormatStringDefinition?.Expression,
                              v => ci.FormatStringDefinition = new FormatStringDefinition { Expression = v });
                    }
                }
            }

            foreach (var role in model.Roles)
                foreach (var tp in role.TablePermissions)
                    Apply($"角色 [{role.Name}] → '{tp.Table.Name}'", "RLSFilter",
                          tp.FilterExpression, v => tp.FilterExpression = v);

            return changes;
        }

        static string RegexEscape(string s) => Regex.Escape(s);

        public static object OpRename(Model model, RenameRequest req) {
            if (string.IsNullOrWhiteSpace(req.OldName) || string.IsNullOrWhiteSpace(req.NewName))
                throw new OpException("❌ OldName / NewName 不可為空");
            if (req.OldName == req.NewName) throw new OpException("❌ 新舊名稱相同");

            bool dryRun = req.DryRun ?? false;
            string type = (req.ObjectType ?? "").ToLower();
            string old  = req.OldName, neu = req.NewName;
            Func<string, string> rewrite;
            Action doRename;
            string target;

            switch (type) {
                case "measure": {
                    var table   = FindTable(model, req.TableName);
                    var measure = table.Measures.Find(old) ?? throw new OpException($"找不到量值: {old}", 404);
                    if (model.Tables.Any(t => t.Measures.Find(neu) != null))
                        throw new OpException($"❌ 模型中已存在量值 [{neu}]（量值名稱在整個模型必須唯一）");
                    // 量值引用一律不帶表名前綴，所以只改「前面不是 ] 、' 或文字」的 [Name]
                    var rx = new Regex($@"(?<![\]\w'])\[{RegexEscape(old)}\]");
                    rewrite  = s => rx.Replace(s, $"[{neu}]");
                    doRename = () => measure.Name = neu;
                    target   = $"量值 '{table.Name}'[{old}]";
                    break;
                }
                case "column": {
                    var table = FindTable(model, req.TableName);
                    var col   = FindColumn(table, old);
                    if (table.Columns.Find(neu) != null) throw new OpException($"❌ '{table.Name}' 已有資料行 [{neu}]");
                    string tn = RegexEscape(table.Name);
                    // 帶表名前綴的引用：'Table'[Old] 或 Table[Old]
                    var rxQualified = new Regex($@"(?<prefix>'{tn}'|(?<![\w'])({tn}))\[{RegexEscape(old)}\]");
                    // 不帶前綴的 [Old]（計算資料行內常見），但要避開其他表的同名欄位 —— 一併改寫並列在報告中供人工複核
                    var rxBare = new Regex($@"(?<![\]\w'])\[{RegexEscape(old)}\]");
                    rewrite  = s => rxBare.Replace(rxQualified.Replace(s, m => m.Groups["prefix"].Value + $"[{neu}]"), $"[{neu}]");
                    doRename = () => col.Name = neu;
                    target   = $"資料行 '{table.Name}'[{old}]";
                    break;
                }
                case "table": {
                    var table = model.Tables.Find(old) ?? throw new OpException($"找不到表格: {old}", 404);
                    if (model.Tables.Find(neu) != null) throw new OpException($"❌ 已存在表格 '{neu}'");
                    string oldEsc = RegexEscape(old);
                    var rxQuoted   = new Regex($@"'{oldEsc}'");
                    // 未加引號的表名：只在後面接 [ 或屬於獨立詞彙時才算引用
                    var rxUnquoted = new Regex($@"(?<![\w'\[]){oldEsc}(?![\w'\]])");
                    rewrite  = s => rxUnquoted.Replace(rxQuoted.Replace(s, $"'{neu}'"), $"'{neu}'");
                    doRename = () => table.Name = neu;
                    target   = $"表格 '{old}'";
                    break;
                }
                default:
                    throw new OpException($"❌ 不支援的 ObjectType: {req.ObjectType}（可用 measure / column / table）");
            }

            var changes = RewriteAllDax(model, rewrite, dryRun);
            if (!dryRun) doRename();

            return new {
                message       = $"{target} → [{neu}]{(dryRun ? "（DryRun：未實際套用）" : " 已改名")}",
                DryRun        = dryRun,
                RewriteCount  = changes.Count,
                Rewrites      = changes
            };
        }

        // ── 計算群組 ──────────────────────────────────────────────────────────

        public static string OpUpsertCalcGroup(Model model, CalcGroupRequest req) {
            if (string.IsNullOrWhiteSpace(req.TableName)) throw new OpException("❌ TableName 不可為空");
            string colName = string.IsNullOrWhiteSpace(req.ColumnName) ? "計算項目" : req.ColumnName;

            var table = model.Tables.Find(req.TableName);
            if (table != null) {
                if (table.CalculationGroup == null)
                    throw new OpException($"❌ 表格 '{req.TableName}' 已存在但不是計算群組");
                if (req.Precedence.HasValue) table.CalculationGroup.Precedence = req.Precedence.Value;
                return $"計算群組 '{req.TableName}' 已更新（Precedence={table.CalculationGroup.Precedence}）";
            }

            // 引擎硬性要求：沒開 DiscourageImplicitMeasures 就不給建計算群組。
            // 這是模型層級的行為改變，不自動幫使用者開，但要講清楚為什麼失敗。
            if (!model.DiscourageImplicitMeasures && req.DiscourageImplicitMeasures != true)
                throw new OpException(
                    "❌ 建立計算群組前，模型的 DiscourageImplicitMeasures 必須設為 true（引擎強制要求）。\n" +
                    "   ⚠️ 開啟後使用者將無法再把數值欄位直接拖進視覺自動彙總，一律得改用量值。\n" +
                    "   確認可接受後，請加上 -DiscourageImplicitMeasures 重新執行；\n" +
                    "   事後可用 Set-PbiModelProps -DiscourageImplicitMeasures $false 改回（需先刪掉所有計算群組）。");

            var t = new Table {
                Name = req.TableName,
                CalculationGroup = new CalculationGroup { Precedence = req.Precedence ?? 0 }
            };
            // 計算群組的屬性資料行固定對應內建的 "Name" 來源
            t.Columns.Add(new DataColumn { Name = colName, DataType = DataType.String, SourceColumn = "Name" });
            t.Partitions.Add(new Partition { Name = req.TableName, Source = new CalculationGroupSource() });
            model.Tables.Add(t);

            string extra = "";
            if (req.DiscourageImplicitMeasures == true) {
                model.DiscourageImplicitMeasures = true;
                extra = "；⚠️ 已開啟 DiscourageImplicitMeasures：使用者將無法再把數值欄位直接拖進視覺自動彙總";
            }
            return $"計算群組 '{req.TableName}' 已建立（屬性資料行：[{colName}]，Precedence={req.Precedence ?? 0}）{extra}";
        }

        public static string OpUpsertCalcItem(Model model, CalcItemRequest req) {
            var table = FindTable(model, req.TableName);
            var cg = table.CalculationGroup ?? throw new OpException($"❌ '{req.TableName}' 不是計算群組");
            if (string.IsNullOrWhiteSpace(req.ItemName)) throw new OpException("❌ ItemName 不可為空");

            var item = cg.CalculationItems.Find(req.ItemName);
            string verb;
            if (item != null) {
                if (!string.IsNullOrWhiteSpace(req.Expression)) item.Expression = req.Expression;
                if (req.Ordinal.HasValue) item.Ordinal = req.Ordinal.Value;
                verb = "已更新";
            } else {
                if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 新增計算項目時 Expression 不可為空");
                item = new CalculationItem {
                    Name = req.ItemName,
                    Expression = req.Expression,
                    Ordinal = req.Ordinal ?? cg.CalculationItems.Count
                };
                cg.CalculationItems.Add(item);
                verb = "已建立";
            }
            if (!string.IsNullOrWhiteSpace(req.FormatStringExpression))
                item.FormatStringDefinition = new FormatStringDefinition { Expression = req.FormatStringExpression };

            return $"計算項目 '{req.TableName}'::[{req.ItemName}] {verb}";
        }

        public static string OpDeleteCalcItem(Model model, CalcItemRefRequest req) {
            var table = FindTable(model, req.TableName);
            var cg = table.CalculationGroup ?? throw new OpException($"❌ '{req.TableName}' 不是計算群組");
            var item = cg.CalculationItems.Find(req.ItemName) ?? throw new OpException($"找不到計算項目: {req.ItemName}", 404);
            cg.CalculationItems.Remove(item);
            return $"計算項目 '{req.TableName}'::[{req.ItemName}] 已刪除";
        }

        // ── 模型層級屬性 ──────────────────────────────────────────────────────

        public static string OpSetModelProps(Model model, ModelPropsRequest req) {
            var changed = new List<string>();
            if (req.DiscourageImplicitMeasures.HasValue) {
                model.DiscourageImplicitMeasures = req.DiscourageImplicitMeasures.Value;
                changed.Add($"DiscourageImplicitMeasures={req.DiscourageImplicitMeasures.Value}");
            }
            if (req.Description != null) { model.Description = req.Description; changed.Add("Description"); }
            if (changed.Count == 0) throw new OpException("❌ 沒有指定任何要變更的屬性");
            return $"模型屬性已更新：{string.Join(", ", changed)}";
        }

        // ── 資料列層級安全性 ──────────────────────────────────────────────────

        public static string OpUpsertRole(Model model, RoleRequest req) {
            if (string.IsNullOrWhiteSpace(req.RoleName)) throw new OpException("❌ RoleName 不可為空");
            var perm = (req.ModelPermission ?? "read").ToLower() switch {
                "none"          => ModelPermission.None,
                "read"          => ModelPermission.Read,
                "readrefresh"   => ModelPermission.ReadRefresh,
                "refresh"       => ModelPermission.Refresh,
                "administrator" => ModelPermission.Administrator,
                _ => throw new OpException($"❌ 不支援的 ModelPermission: {req.ModelPermission}")
            };

            var role = model.Roles.Find(req.RoleName);
            string verb;
            if (role == null) {
                role = new ModelRole { Name = req.RoleName };
                model.Roles.Add(role);
                verb = "已建立";
            } else verb = "已更新";
            role.ModelPermission = perm;

            if (req.TablePermissions != null) {
                // 整組取代：呼叫端送什麼就是最終狀態，避免殘留舊規則
                foreach (var existing in role.TablePermissions.ToList()) role.TablePermissions.Remove(existing);
                foreach (var tp in req.TablePermissions) {
                    var t = FindTable(model, tp.TableName);
                    role.TablePermissions.Add(new TablePermission { Table = t, FilterExpression = tp.FilterExpression ?? "" });
                }
            }
            return $"角色 [{req.RoleName}] {verb}（權限={perm}，資料表規則={role.TablePermissions.Count} 條）";
        }

        public static string OpDeleteRole(Model model, RoleRefRequest req) {
            var role = model.Roles.Find(req.RoleName) ?? throw new OpException($"找不到角色: {req.RoleName}", 404);
            model.Roles.Remove(role);
            return $"角色 [{req.RoleName}] 已刪除";
        }

        // ── Power Query 共用運算式（參數 / 函式）──────────────────────────────

        public static string OpUpsertExpression(Model model, ExpressionRequest req) {
            if (string.IsNullOrWhiteSpace(req.Name)) throw new OpException("❌ Name 不可為空");
            var expr = model.Expressions.Find(req.Name);
            string verb;
            if (expr == null) {
                if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 新增運算式時 Expression 不可為空");
                expr = new NamedExpression { Name = req.Name, Kind = ExpressionKind.M, Expression = req.Expression };
                model.Expressions.Add(expr);
                verb = "已建立";
            } else {
                if (!string.IsNullOrWhiteSpace(req.Expression)) expr.Expression = req.Expression;
                verb = "已更新";
            }
            if (req.Description != null) expr.Description = req.Description;
            return $"共用運算式 [{req.Name}] {verb}";
        }

        public static string OpDeleteExpression(Model model, ExpressionRefRequest req) {
            var expr = model.Expressions.Find(req.Name) ?? throw new OpException($"找不到共用運算式: {req.Name}", 404);
            model.Expressions.Remove(expr);
            return $"共用運算式 [{req.Name}] 已刪除";
        }

        // =====================================================================
        // 批次派送
        // =====================================================================

        static readonly System.Text.Json.JsonSerializerOptions JsonOpts =
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        public static T Args<T>(System.Text.Json.JsonElement el) {
            try {
                // 用完全限定呼叫，避免為了 JsonElement.Deserialize 擴充方法而 using System.Text.Json
                // ——那會讓 JsonSerializer 與 Tabular 的同名型別撞在一起
                return System.Text.Json.JsonSerializer.Deserialize<T>(el.GetRawText(), JsonOpts)
                       ?? throw new OpException("❌ Args 不可為 null");
            } catch (System.Text.Json.JsonException ex) {
                throw new OpException($"❌ Args 格式錯誤: {ex.Message}");
            }
        }

        /// <summary>把單一操作套用到模型上。/api/batch 與各單一端點共用這個派送表。</summary>
        public static object DispatchOp(Model model, string op, System.Text.Json.JsonElement args) => (op ?? "").ToLower() switch {
            "upsert-measure"      => OpUpsertMeasure(model, Args<UpsertMeasureRequest>(args)),
            "delete-measure"      => OpDeleteMeasure(model, Args<DeleteMeasureRequest>(args)),
            "move-measure"        => OpMoveMeasure(model, Args<MoveMeasureRequest>(args)),
            "add-column"          => OpAddColumn(model, Args<AddColumnRequest>(args)),
            "update-m"            => OpUpdateM(model, Args<UpdateMRequest>(args)),
            "upsert-relationship" => OpUpsertRelationship(model, Args<RelationshipRequest>(args)),
            "delete-relationship" => OpDeleteRelationship(model, Args<RelationshipRefRequest>(args)),
            "create-table"        => OpCreateTable(model, Args<CreateTableRequest>(args)),
            "delete-table"        => OpDeleteTable(model, Args<TableRefRequest>(args)),
            "delete-column"       => OpDeleteColumn(model, Args<ColumnRefRequest>(args)),
            "set-column-props"    => OpSetColumnProps(model, Args<ColumnPropsRequest>(args)),
            "rename"              => OpRename(model, Args<RenameRequest>(args)),
            "set-model-props"     => OpSetModelProps(model, Args<ModelPropsRequest>(args)),
            "upsert-calc-group"   => OpUpsertCalcGroup(model, Args<CalcGroupRequest>(args)),
            "upsert-calc-item"    => OpUpsertCalcItem(model, Args<CalcItemRequest>(args)),
            "delete-calc-item"    => OpDeleteCalcItem(model, Args<CalcItemRefRequest>(args)),
            "upsert-role"         => OpUpsertRole(model, Args<RoleRequest>(args)),
            "delete-role"         => OpDeleteRole(model, Args<RoleRefRequest>(args)),
            "upsert-expression"   => OpUpsertExpression(model, Args<ExpressionRequest>(args)),
            "delete-expression"   => OpDeleteExpression(model, Args<ExpressionRefRequest>(args)),
            _ => throw new OpException($"❌ 不支援的操作: {op}")
        };
        }
}
