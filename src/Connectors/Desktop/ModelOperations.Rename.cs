using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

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
        }
}
