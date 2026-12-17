using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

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
