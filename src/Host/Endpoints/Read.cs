using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.InstanceDiscovery;
using static PBIBridgeCSharp.ModelValidation;
using static PBIBridgeCSharp.SchemaReader;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapRead(WebApplication app) {

            // =====================================================================
            // 讀取
            // =====================================================================

            // 列出所有執行中的 Power BI 實例 —— 切換檔案時的第一站
            app.MapGet("/api/instances", () => {
                try {
                    var list = DiscoverInstances();
                    return Results.Ok(new {
                        Count     = list.Count,
                        Instances = list,
                        Note = list.Count > 1
                            ? "有多個實例，請用 X-PBI-Target 標頭指定目標（Port 或檔名片段），否則所有請求（包含讀取）都會被拒絕。"
                            : list.Count == 1 ? "只有一個實例，不需指定目標。"
                            : "沒有偵測到執行中的 Power BI Desktop。"
                    });
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            app.MapGet("/api/schema", (HttpContext ctx) =>
                RunModel(ctx, "掃描模型結構", (_, inst) => ExtractSchema(inst), save: false));

            app.MapGet("/api/relationships", (HttpContext ctx) => RunModel(ctx, "掃描資料表關聯結構", (model, _) => {
                var relationships = model.Relationships.OfType<SingleColumnRelationship>()
                    .Select(r => new {
                        FromTable  = r.FromTable.Name,
                        FromColumn = r.FromColumn.Name,
                        ToTable    = r.ToTable.Name,
                        ToColumn   = r.ToColumn.Name,
                        IsActive   = r.IsActive,
                        Cardinality = r.FromCardinality.ToString() + " -> " + r.ToCardinality.ToString(),
                        CrossFilterDirection = r.CrossFilteringBehavior.ToString()
                    }).ToList();
                return new { TotalRelationships = relationships.Count, Relationships = relationships };
            }, save: false));

            // 角色 / 共用運算式的清單
            app.MapGet("/api/roles", (HttpContext ctx) => RunModel(ctx, "列出 RLS 角色", (model, _) => new {
                Roles = model.Roles.Select(r => new {
                    r.Name,
                    ModelPermission  = r.ModelPermission.ToString(),
                    TablePermissions = r.TablePermissions.Select(tp => new { Table = tp.Table.Name, tp.FilterExpression }).ToList()
                }).ToList()
            }, save: false));

            app.MapGet("/api/expressions", (HttpContext ctx) => RunModel(ctx, "列出 Power Query 共用運算式", (model, _) => new {
                Expressions = model.Expressions.Select(e => new { e.Name, e.Kind, e.Expression, e.Description }).ToList()
            }, save: false));

            // 目前解析到的目標實例（診斷用：確認自己正在改哪個檔）
            app.MapGet("/api/pbi-info", (HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    return Results.Ok(new {
                        inst.Port, inst.PbiPid, inst.MsmdsrvPid,
                        inst.FilePath, inst.FileName, inst.WindowTitle, inst.Kind,
                        FileExists = inst.FilePath != null && File.Exists(inst.FilePath)
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 模型健檢
            app.MapGet("/api/validate", (HttpContext ctx) => RunModel(ctx, "模型健檢", (model, _) => ValidateModel(model), save: false));

            // 報表健檢（僅 PBIP）：直接改過報表檔案之後，確認沒有改壞
            app.MapGet("/api/validate-report", (HttpContext ctx) =>
                RunModel(ctx, "報表健檢", (model, inst) => ValidateReport(model, inst), save: false));

        }
    }
}
