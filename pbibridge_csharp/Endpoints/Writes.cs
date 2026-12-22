using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelOperations;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapWrites(WebApplication app) {

            // =====================================================================
            // 寫入（單一操作）—— 全部走 DispatchOp，與 /api/batch 共用實作
            // =====================================================================

            // M 腳本寫入。只改模型那一份，寫入本身不會重抓資料。
            app.MapPost("/api/update-m", async (UpdateMRequest req, HttpContext ctx) => {
                var refused = await GateDataShape(ctx, new[] { NoteUpdateM(req)! });
                if (refused != null) return refused;
                return RunModel(ctx, $"寫入 M 腳本 '{req.TableName}'", (m, _) => new {
                    message = OpUpdateM(m, req),
                    note    = "這只改模型那一份，資料還沒變。Power BI Desktop 若顯示「查詢中有暫止的變更尚未套用」，請使用者按「套用」；" +
                              "沒有出現提示的話，對這張表跑一次 full refresh，新的 M 才會套用到資料上。" +
                              "之後用 Get-PbiMQuery 確認留下的是這次寫入的版本 —— 兩份不同時 Desktop 那份可能覆蓋回來。"
                }, save: true);
            });

            app.MapPost("/api/upsert-measure", (UpsertMeasureRequest req, HttpContext ctx) =>
                RunModel(ctx, $"寫入量值 '{req.TableName}'[{req.MeasureName}]", (m, _) => new { message = OpUpsertMeasure(m, req) }, save: true));

            app.MapPost("/api/delete-measure", (DeleteMeasureRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除量值 '{req.TableName}'[{req.MeasureName}]", (m, _) => new { message = OpDeleteMeasure(m, req) }, save: true));

            app.MapPost("/api/move-measure", (MoveMeasureRequest req, HttpContext ctx) =>
                RunModel(ctx, $"搬移量值 [{req.MeasureName}] → '{req.ToTable}'", (m, _) => new { message = OpMoveMeasure(m, req) }, save: true));

            app.MapPost("/api/add-column", async (AddColumnRequest req, HttpContext ctx) => {
                var note = NoteAddColumn(req);
                if (note != null) { var refused = await GateDataShape(ctx, new[] { note }); if (refused != null) return refused; }
                return RunModel(ctx, $"新增資料行 '{req.TableName}'[{req.ColumnName}]", (m, _) => new { message = OpAddColumn(m, req) }, save: true);
            });

            app.MapPost("/api/upsert-relationship", (RelationshipRequest req, HttpContext ctx) =>
                RunModel(ctx, "建立/更新關聯", (m, _) => new { message = OpUpsertRelationship(m, req) }, save: true));

            app.MapPost("/api/delete-relationship", (RelationshipRefRequest req, HttpContext ctx) =>
                RunModel(ctx, "刪除關聯", (m, _) => new { message = OpDeleteRelationship(m, req) }, save: true));

            app.MapPost("/api/create-table", async (CreateTableRequest req, HttpContext ctx) => {
                var note = NoteCreateTable(req);
                if (note != null) { var refused = await GateDataShape(ctx, new[] { note }); if (refused != null) return refused; }
                if (!IsCalculatedKind(req.Kind))
                    return RunModel(ctx, $"建立表格 '{req.TableName}'", (m, _) => new { message = OpCreateTable(m, req) }, save: true);
                // 計算表在這次存檔裡一併計算（見 OpCreateTable）。回應在算完之後才送出，附上列數：
                // 0 列多半是公式篩掉了全部資料，要在寫引用它的量值之前發現。
                int port = 0;
                return RunModel(ctx, $"建立計算表 '{req.TableName}'", (m, inst) => { port = inst.Port; return OpCreateTable(m, req); }, save: true,
                    afterSave: (_, ms) => {
                        try {
                            long rows = CountRows(port, req.TableName);
                            return new {
                                message = $"計算表 '{req.TableName}' 已建立並計算完成：{rows:N0} 列",
                                Calculated = true, Rows = (long?)rows, ElapsedMs = ms,
                                note = rows == 0 ? "算出來是 0 列。先用 Invoke-Dax 單獨跑這段公式，確認篩選條件沒有篩掉全部資料，再寫引用它的量值" : null
                            };
                        } catch (Exception ex) {
                            // 表已經建好也算完了，只是列數沒讀到：不能回失敗，否則會被當成沒建、再建一次
                            return new {
                                message = $"計算表 '{req.TableName}' 已建立並計算完成",
                                Calculated = true, Rows = (long?)null, ElapsedMs = ms,
                                note = (string?)$"列數沒有讀到（{ex.Message}）。用 Invoke-Dax 查 COUNTROWS 確認"
                            };
                        }
                    });
            });

            app.MapPost("/api/set-table-expression", (TableExpressionRequest req, HttpContext ctx) =>
                RunModel(ctx, $"改計算表公式 '{req.TableName}'", (m, _) => new { message = OpSetTableExpression(m, req) }, save: true));

            app.MapPost("/api/delete-table", (TableRefRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除表格 '{req.TableName}'", (m, _) => new { message = OpDeleteTable(m, req) }, save: true));

            app.MapPost("/api/delete-column", (ColumnRefRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除資料行 '{req.TableName}'[{req.ColumnName}]", (m, _) => new { message = OpDeleteColumn(m, req) }, save: true));

            app.MapPost("/api/set-column-props", (ColumnPropsRequest req, HttpContext ctx) =>
                RunModel(ctx, $"設定資料行屬性 '{req.TableName}'[{req.ColumnName}]", (m, _) => new { message = OpSetColumnProps(m, req) }, save: true));

            app.MapPost("/api/rename", (RenameRequest req, HttpContext ctx) => {
                PbiInstance? target = null;
                Model? live = null;
                ProtectionStore.LevelSnapshot? before = null;
                bool dry = req.DryRun ?? false;
                return RunModel(ctx, $"改名 {req.ObjectType} [{req.OldName}] → [{req.NewName}]",
                         (m, inst) => {
                             target = inst; live = m;
                             if (!dry) before = ProtectionStore.Capture(inst, DerivationLoader.FromModel(m));
                             return OpRename(m, req);
                         }, save: !dry,
                         // 改名成功之後把保護等級釘回去 —— 否則改個名字，照欄名比對的通用規則就對不上，保護就掉了
                         afterSave: (r, _) => {
                             if (target != null && live != null && before != null) {
                                 int pinned = ProtectionStore.Pin(target, DerivationLoader.FromModel(live), before, new[] { req });
                                 if (pinned > 0) Console.WriteLine($"🛡️ 改名之後有 {pinned} 個欄位的等級會變寬鬆，已補上逐欄設定維持原本的等級");
                             }
                             return r;
                         });
            });

            app.MapPost("/api/set-model-props", (ModelPropsRequest req, HttpContext ctx) =>
                RunModel(ctx, "設定模型層級屬性", (m, _) => new { message = OpSetModelProps(m, req) }, save: true));

            app.MapGet("/api/model-props", (HttpContext ctx) => RunModel(ctx, "讀取模型層級屬性", (m, _) => new {
                m.Name,
                m.DiscourageImplicitMeasures,
                m.Description,
                CompatibilityLevel = m.Database?.CompatibilityLevel,
                CalculationGroups  = m.Tables.Count(t => t.CalculationGroup != null)
            }, save: false));

            app.MapPost("/api/upsert-calc-group", (CalcGroupRequest req, HttpContext ctx) =>
                RunModel(ctx, $"建立/更新計算群組 '{req.TableName}'", (m, _) => new { message = OpUpsertCalcGroup(m, req) }, save: true));

            app.MapPost("/api/upsert-calc-item", (CalcItemRequest req, HttpContext ctx) =>
                RunModel(ctx, $"寫入計算項目 '{req.TableName}'::[{req.ItemName}]", (m, _) => new { message = OpUpsertCalcItem(m, req) }, save: true));

            app.MapPost("/api/delete-calc-item", (CalcItemRefRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除計算項目 '{req.TableName}'::[{req.ItemName}]", (m, _) => new { message = OpDeleteCalcItem(m, req) }, save: true));

            app.MapPost("/api/upsert-role", (RoleRequest req, HttpContext ctx) =>
                RunModel(ctx, $"建立/更新角色 [{req.RoleName}]", (m, _) => new { message = OpUpsertRole(m, req) }, save: true));

            app.MapPost("/api/delete-role", (RoleRefRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除角色 [{req.RoleName}]", (m, _) => new { message = OpDeleteRole(m, req) }, save: true));

            app.MapPost("/api/upsert-expression", async (ExpressionRequest req, HttpContext ctx) => {
                var refused = await GateDataShape(ctx, new[] { NoteExpression(req)! });
                if (refused != null) return refused;
                return RunModel(ctx, $"寫入共用運算式 [{req.Name}]", (m, _) => new { message = OpUpsertExpression(m, req) }, save: true);
            });

            app.MapPost("/api/delete-expression", (ExpressionRefRequest req, HttpContext ctx) =>
                RunModel(ctx, $"刪除共用運算式 [{req.Name}]", (m, _) => new { message = OpDeleteExpression(m, req) }, save: true));

        }
    }
}
