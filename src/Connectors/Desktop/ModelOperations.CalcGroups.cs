using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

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
        }
}
