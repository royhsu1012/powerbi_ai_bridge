using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>模型裡每一個放 DAX 的地方。改名與健檢共用這一份，免得一邊看得到、另一邊漏掉。</summary>
    public static class ModelDax {

        /// <param name="Owner">寫在哪張表的列上下文裡：沒寫資料表的 [名稱] 會先找這張表。量值等沒有的是 null</param>
        public sealed record Slot(string Path, string Kind, string Expression, Action<string> Set, string? Owner);

        public static List<Slot> Slots(Model model) {
            var slots = model.Tables.SelectMany(Slots).ToList();
            void Add(string path, string kind, string? dax, Action<string> set, string? owner = null) {
                if (!string.IsNullOrEmpty(dax)) slots.Add(new Slot(path, kind, dax, set, owner));
            }

            foreach (var role in model.Roles)
                foreach (var tp in role.TablePermissions)
                    Add($"角色 [{role.Name}] → '{tp.Table.Name}'", "RLSFilter", tp.FilterExpression, v => tp.FilterExpression = v, tp.Table.Name);

            foreach (var fn in model.Functions)
                Add($"函式 {fn.Name}", "Function", fn.Expression, v => fn.Expression = v);

            return slots;
        }

        /// <summary>只看一張資料表。</summary>
        public static List<Slot> Slots(Table t) {
            var slots = new List<Slot>();
            void Add(string path, string kind, string? dax, Action<string> set, string? owner = null) {
                if (!string.IsNullOrEmpty(dax)) slots.Add(new Slot(path, kind, dax, set, owner));
            }

            foreach (var m in t.Measures) {
                string path = $"'{t.Name}'[{m.Name}]";
                Add(path, "Measure", m.Expression, v => m.Expression = v);
                Add(path + " (格式)",      "MeasureFormat", m.FormatStringDefinition?.Expression, v => m.FormatStringDefinition!.Expression = v);
                Add(path + " (明細資料列)", "DetailRows",    m.DetailRowsDefinition?.Expression,   v => m.DetailRowsDefinition!.Expression = v);
                Add(path + " (KPI 目標)",  "KPI", m.KPI?.TargetExpression, v => m.KPI!.TargetExpression = v);
                Add(path + " (KPI 狀態)",  "KPI", m.KPI?.StatusExpression, v => m.KPI!.StatusExpression = v);
                Add(path + " (KPI 趨勢)",  "KPI", m.KPI?.TrendExpression,  v => m.KPI!.TrendExpression = v);
            }
            Add($"'{t.Name}' (明細資料列)", "DetailRows", t.DefaultDetailRowsDefinition?.Expression, v => t.DefaultDetailRowsDefinition!.Expression = v);

            foreach (var c in t.Columns.OfType<CalculatedColumn>())
                Add($"'{t.Name}'[{c.Name}]", "CalculatedColumn", c.Expression, v => c.Expression = v, t.Name);

            foreach (var p in t.Partitions)
                if (p.Source is CalculatedPartitionSource src)
                    Add($"'{t.Name}' (計算表)", "CalculatedTable", src.Expression, v => src.Expression = v);

            if (t.CalculationGroup != null) {
                foreach (var ci in t.CalculationGroup.CalculationItems) {
                    Add($"'{t.Name}'::{ci.Name}", "CalculationItem", ci.Expression, v => ci.Expression = v);
                    Add($"'{t.Name}'::{ci.Name} (格式)", "CalculationItemFormat", ci.FormatStringDefinition?.Expression,
                        v => ci.FormatStringDefinition = new FormatStringDefinition { Expression = v });
                }
            }
            return slots;
        }
    }
}
