using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

        public static class ModelValidation {

        // =====================================================================
        // 模型健檢
        // =====================================================================

        /// <summary>
        /// 計算表壞掉時，錯誤不在量值或資料行上：引擎把它寫在分割區（ErrorMessage），表上一個資料行都沒有（P-048）。
        /// 沒有資料行也沒有錯誤訊息的，是還沒計算，一樣不能用。不是計算表或沒問題時回 null。
        /// </summary>
        public static string? CalculatedTableProblem(Table t, DataGuard.Derivations? names) {
            var p = t.Partitions.FirstOrDefault(p => p.Source is CalculatedPartitionSource);
            if (p == null) return null;
            if (!string.IsNullOrEmpty(p.ErrorMessage))
                return EngineErrors.Mask(p.ErrorMessage, ((CalculatedPartitionSource)p.Source).Expression, names);
            if (!t.Columns.Any(c => c.Type != ColumnType.RowNumber))
                return "沒有任何資料行：公式有錯，或還沒計算（Invoke-PbiRefresh -Table 之後再看一次）";
            return null;
        }

        public static object ValidateModel(Model model) {
            var userTables = model.Tables
                .Where(t => !t.Name.StartsWith("LocalDateTable_") && !t.Name.StartsWith("DateTableTemplate_"))
                .ToList();

            // 一次收集所有 DAX 文字，供「未被引用」的比對使用
            string daxBlob = string.Join("\n", ModelDax.Slots(model).Select(s => s.Expression));

            // ① 引擎回報的錯誤 —— 這是「公式壞掉」最權威的訊號
            var brokenObjects = new List<object>();
            var names = DerivationLoader.FromModel(model);
            foreach (var t in model.Tables) {
                foreach (var m in t.Measures.Where(m => !string.IsNullOrEmpty(m.ErrorMessage)))
                    brokenObjects.Add(new { Object = $"'{t.Name}'[{m.Name}]", Kind = "Measure", Error = EngineErrors.Mask(m.ErrorMessage, m.Expression, names) });
                foreach (var c in t.Columns.OfType<CalculatedColumn>().Where(c => !string.IsNullOrEmpty(c.ErrorMessage)))
                    brokenObjects.Add(new { Object = $"'{t.Name}'[{c.Name}]", Kind = "CalculatedColumn", Error = EngineErrors.Mask(c.ErrorMessage, c.Expression, names) });
                if (t.CalculationGroup != null)
                    foreach (var ci in t.CalculationGroup.CalculationItems.Where(ci => !string.IsNullOrEmpty(ci.ErrorMessage)))
                        brokenObjects.Add(new { Object = $"'{t.Name}'::{ci.Name}", Kind = "CalculationItem", Error = EngineErrors.Mask(ci.ErrorMessage, ci.Expression, names) });
                var calcTable = CalculatedTableProblem(t, names);
                if (calcTable != null) brokenObjects.Add(new { Object = $"'{t.Name}'", Kind = "CalculatedTable", Error = calcTable });
            }

            var rels = model.Relationships.OfType<SingleColumnRelationship>().ToList();

            var bidirectional = rels
                .Where(r => r.CrossFilteringBehavior == CrossFilteringBehavior.BothDirections)
                .Select(r => new { Path = $"'{r.FromTable.Name}'[{r.FromColumn.Name}] ↔ '{r.ToTable.Name}'[{r.ToColumn.Name}]",
                                   Note = "雙向篩選可能造成模稜兩可的篩選路徑與效能問題" })
                .ToList<object>();

            var inactive = rels.Where(r => !r.IsActive)
                .Select(r => new { Path = $"'{r.FromTable.Name}'[{r.FromColumn.Name}] → '{r.ToTable.Name}'[{r.ToColumn.Name}]",
                                   Note = "停用中，需要 USERELATIONSHIP 才會生效" })
                .ToList<object>();

            var manyToMany = rels
                .Where(r => r.FromCardinality == RelationshipEndCardinality.Many && r.ToCardinality == RelationshipEndCardinality.Many)
                .Select(r => new { Path = $"'{r.FromTable.Name}'[{r.FromColumn.Name}] ↔ '{r.ToTable.Name}'[{r.ToColumn.Name}]",
                                   Note = "多對多關聯，請確認彙總結果符合預期" })
                .ToList<object>();

            var noFormat = userTables.SelectMany(t => t.Measures
                    .Where(m => string.IsNullOrWhiteSpace(m.FormatString) && !m.IsHidden)
                    .Select(m => $"'{t.Name}'[{m.Name}]"))
                .ToList();

            var duplicateMeasures = userTables
                .SelectMany(t => t.Measures.Select(m => new { Table = t.Name, m.Name }))
                .GroupBy(x => x.Name).Where(g => g.Count() > 1)
                .Select(g => new { Measure = g.Key, Tables = g.Select(x => x.Table).ToList() })
                .ToList<object>();

            var relatedTables = new HashSet<string>(rels.SelectMany(r => new[] { r.FromTable.Name, r.ToTable.Name }));
            var islandTables = userTables
                .Where(t => t.CalculationGroup == null
                            && !relatedTables.Contains(t.Name)
                            && t.Columns.Count(c => c.Type != ColumnType.RowNumber) > 1)  // 排除量值專用空殼表
                .Select(t => t.Name).ToList();

            int autoDateTables = model.Tables.Count(t => t.Name.StartsWith("LocalDateTable_") || t.Name.StartsWith("DateTableTemplate_"));

            // ② 可能沒人用的資料行（啟發式：名稱從未出現在任何 DAX 中，也沒被關聯或排序引用）
            var usedByRelationship = new HashSet<string>(rels.SelectMany(r => new[] {
                $"{r.FromTable.Name}|{r.FromColumn.Name}", $"{r.ToTable.Name}|{r.ToColumn.Name}" }));
            var usedBySort = new HashSet<string>(model.Tables.SelectMany(t =>
                t.Columns.Where(c => c.SortByColumn != null).Select(c => $"{t.Name}|{c.SortByColumn.Name}")));
            var usedByHierarchy = new HashSet<string>(model.Tables.SelectMany(t =>
                t.Hierarchies.SelectMany(h => h.Levels).Where(l => l.Column != null).Select(l => $"{t.Name}|{l.Column.Name}")));

            var possiblyUnused = new List<string>();
            foreach (var t in userTables) {
                if (t.CalculationGroup != null) continue;
                foreach (var c in t.Columns) {
                    if (c.Type == ColumnType.RowNumber || c.IsHidden) continue;
                    string key = $"{t.Name}|{c.Name}";
                    if (usedByRelationship.Contains(key) || usedBySort.Contains(key) || usedByHierarchy.Contains(key)) continue;
                    if (daxBlob.Contains(DaxRename.QuoteName(c.Name), StringComparison.OrdinalIgnoreCase)) continue;
                    possiblyUnused.Add($"'{t.Name}'[{c.Name}]");
                }
            }

            // ③ 用了彙總函式的計算資料行 —— 通常應該改寫成量值（省記憶體、隨篩選變動）
            var aggRx = new Regex(@"\b(SUM|SUMX|AVERAGE|AVERAGEX|COUNT|COUNTA|COUNTAX|COUNTX|COUNTROWS|DISTINCTCOUNT|MIN|MINX|MAX|MAXX)\s*\(",
                                  RegexOptions.IgnoreCase);
            var calcColsShouldBeMeasures = userTables.SelectMany(t => t.Columns.OfType<CalculatedColumn>()
                    .Where(c => aggRx.IsMatch(c.Expression ?? ""))
                    .Select(c => $"'{t.Name}'[{c.Name}]"))
                .ToList();

            var findings = new {
                BrokenObjects              = brokenObjects,
                BiDirectionalRelationships = bidirectional,
                ManyToManyRelationships    = manyToMany,
                InactiveRelationships      = inactive,
                DuplicateMeasureNames      = duplicateMeasures,
                MeasuresWithoutFormat      = noFormat,
                IslandTables               = islandTables,
                AutoDateTableCount         = autoDateTables,
                PossiblyUnusedColumns      = possiblyUnused,
                CalcColumnsUsingAggregation = calcColsShouldBeMeasures
            };

            int issueCount = brokenObjects.Count + bidirectional.Count + manyToMany.Count + inactive.Count
                           + duplicateMeasures.Count + noFormat.Count + islandTables.Count
                           + possiblyUnused.Count + calcColsShouldBeMeasures.Count
                           + (autoDateTables > 0 ? 1 : 0);

            return new {
                CheckedAt   = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                TotalTables = userTables.Count,
                TotalMeasures = userTables.Sum(t => t.Measures.Count),
                TotalRelationships = rels.Count,
                IssueCount  = issueCount,
                Findings    = findings,
                Notes = new[] {
                    "BrokenObjects 來自引擎回報，是唯一「確定壞掉」的項目，其餘皆為建議。",
                    "PossiblyUnusedColumns 為啟發式判斷：只比對 DAX 文字，未涵蓋報表視覺中的使用情形，刪除前務必人工確認。",
                    autoDateTables > 0 ? $"偵測到 {autoDateTables} 張自動日期表，會顯著膨脹模型大小；建議關閉「自動日期/時間」並改用自建日期表。" : "未偵測到自動日期表，很好。"
                }
            };
        }
        }
}
