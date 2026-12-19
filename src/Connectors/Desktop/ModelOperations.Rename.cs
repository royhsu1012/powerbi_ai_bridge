using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

        // ── 改名（含 DAX 引用改寫）────────────────────────────────────────────

        /// <summary>
        /// 走訪模型中所有 DAX 運算式，套用 rewrite 後回報變更。dryRun 時只回報不寫入。
        /// TOM 改名不會自動更新引用，所以這一步是必要的 —— 少做就會留下壞掉的公式。
        /// </summary>
        static List<object> RewriteAllDax(Model model, Func<string, string?, string> rewrite, bool dryRun) {
            var changes = new List<object>();
            foreach (var slot in ModelDax.Slots(model)) {
                string after = rewrite(slot.Expression, slot.Owner);
                if (after == slot.Expression) continue;
                changes.Add(new { Object = slot.Path, Kind = slot.Kind, Before = slot.Expression, After = after });
                if (!dryRun) slot.Set(after);
            }
            return changes;
        }

        public static object OpRename(Model model, RenameRequest req) {
            if (string.IsNullOrWhiteSpace(req.OldName) || string.IsNullOrWhiteSpace(req.NewName))
                throw new OpException("❌ OldName / NewName 不可為空");
            if (req.OldName == req.NewName) throw new OpException("❌ 新舊名稱相同");

            bool dryRun = req.DryRun ?? false;
            string type = (req.ObjectType ?? "").ToLower();
            string old  = req.OldName, neu = req.NewName;
            Func<string, string?, string> rewrite;      // 公式、公式所在的資料表（量值等沒有資料表的是 null）
            Action doRename;
            string target;

            switch (type) {
                case "measure": {
                    var table   = FindTable(model, req.TableName);
                    var measure = table.Measures.Find(old) ?? throw new OpException($"找不到量值: {old}", 404);
                    if (model.Tables.Any(t => t.Measures.Find(neu) != null))
                        throw new OpException($"❌ 模型中已存在量值 [{neu}]（量值名稱在整個模型必須唯一）");
                    rewrite  = (s, _) => DaxRename.Measure(s, table.Name, old, neu);
                    doRename = () => measure.Name = neu;
                    target   = $"量值 '{table.Name}'[{old}]";
                    break;
                }
                case "column": {
                    var table = FindTable(model, req.TableName);
                    var col   = FindColumn(table, old);
                    if (table.Columns.Find(neu) != null) throw new OpException($"❌ '{table.Name}' 已有資料行 [{neu}]");
                    // 沒寫資料表的 [名稱]：寫在這張表自己的計算資料行或安全性規則裡，指的就是這一欄。
                    // 寫在別的地方時，有同名的量值、或是別張表也有同名資料行而公式沒提到這張表，就不是它
                    bool measureHasName = model.Tables.Any(t => t.Measures.Any(m => DaxRename.Same(m.Name, old)));
                    var  alsoIn = model.Tables.Where(t => t != table && t.Columns.Any(c => DaxRename.Same(c.Name, old))).Select(t => t.Name).ToList();
                    rewrite  = (s, owner) => DaxRename.Column(s, table.Name, old, neu, bare:
                        DaxRename.Same(owner, table.Name)
                        || (!measureHasName && !alsoIn.Any(n => DaxRename.Same(n, owner)) && (alsoIn.Count == 0 || DaxRename.Mentions(s, table.Name))));
                    doRename = () => col.Name = neu;
                    target   = $"資料行 '{table.Name}'[{old}]";
                    break;
                }
                case "table": {
                    var table = model.Tables.Find(old) ?? throw new OpException($"找不到表格: {old}", 404);
                    if (model.Tables.Find(neu) != null) throw new OpException($"❌ 已存在表格 '{neu}'");
                    rewrite  = (s, _) => DaxRename.Table(s, old, neu);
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
                // 新名稱照 DAX 的寫法：資料表用單引號，資料行與量值用中括號
                message       = $"{target} → {((req.ObjectType ?? "").Equals("table", StringComparison.OrdinalIgnoreCase) ? $"'{neu}'" : $"[{neu}]")}{(dryRun ? "（DryRun：未實際套用）" : " 已改名")}",
                DryRun        = dryRun,
                RewriteCount  = changes.Count,
                Rewrites      = changes
            };
        }
        }
}
