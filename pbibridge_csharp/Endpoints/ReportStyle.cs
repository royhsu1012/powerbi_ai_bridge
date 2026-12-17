namespace PBIBridgeCSharp {

    partial class Program {

        static void MapReportStyle(WebApplication app) {

            // =====================================================================
            // 報表風格（MOXA 模式）：每份報表各一個，使用者在儀表板切換（見 ReportStyleStore）
            // =====================================================================

            app.MapGet("/api/report-style", (HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    return Results.Ok(new { Mode = ReportStyleStore.Get(inst), File = inst.FilePath ?? inst.FileName, Modes = ReportStyleStore.Modes });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            app.MapPost("/api/report-style", (ReportStyleRequest req, HttpContext ctx) => {
                string mode = (req.Mode ?? "").Trim().ToLowerInvariant();
                if (!ReportStyleStore.Modes.Contains(mode))
                    return Results.BadRequest($"❌ Mode 只接受 {string.Join(" / ", ReportStyleStore.Modes)}");
                try {
                    var inst = ResolveInstance(ctx);
                    ReportStyleStore.Set(inst, mode);
                    string label = mode == "moxa" ? "MOXA 模式" : "照原報表";
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 報表風格 → {label}  ({inst.FileName ?? "(未命名)"} :{inst.Port})");
                    return Results.Ok(new { Mode = mode, Message = $"報表風格已切換為「{label}」" });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

        }
    }
}
