namespace PBIBridgeCSharp {

    partial class Program {

        static void MapReportStyle(WebApplication app, string packsRoot) {

            // =====================================================================
            // 報表風格：每份報表各一個。「照原報表」（default），或照 packs\ 裡的一份風格文件。
            // 選擇存在 ReportStyleStore，有哪些風格文件由 StylePacks 每次現讀，所以新增一份不用重新啟動。
            // Mode 沿用原本的欄位名稱：default，或風格文件的 id。
            // =====================================================================
            app.MapGet("/api/report-style", (HttpContext ctx) => {
                try {
                    var inst   = ResolveInstance(ctx);
                    var scan   = StylePacks.Scan(packsRoot);
                    var choice = StylePacks.Resolve(scan, ReportStyleStore.Get(inst));
                    return Results.Ok(new {
                        Mode        = choice.Mode,
                        File        = inst.FilePath ?? inst.FileName,
                        Modes       = StyleModes(scan),
                        // 選了風格文件才有。Found 是 false：選的那一份現在找不到，設定留著，AI 要先告訴使用者
                        Style       = choice.FollowsReport ? null : (object)new {
                            Id     = choice.Mode,
                            Found  = choice.Found,
                            Name   = choice.Pack?.Name ?? choice.Mode,
                            Folder = choice.Pack?.Folder,
                            Guide  = choice.Pack?.Guide
                        },
                        Styles      = scan.Packs,
                        Problems    = scan.Problems,
                        PacksFolder = packsRoot
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            app.MapPost("/api/report-style", (ReportStyleRequest req, HttpContext ctx) => {
                if (string.IsNullOrWhiteSpace(req.Mode))
                    return Results.BadRequest($"❌ 要給 Mode：{StylePacks.FollowReport}（照原報表），或一份風格文件的 id");
                string mode = StylePacks.NormalizeMode(req.Mode);
                var scan    = StylePacks.Scan(packsRoot);
                var pack    = scan.Find(mode);
                if (mode != StylePacks.FollowReport && pack == null) {
                    string asked = mode.Length > 40 ? mode[..40] + "…" : mode;
                    return Results.BadRequest($"❌ 找不到風格文件「{asked}」。可以用的：{string.Join(" / ", StyleModes(scan))}（風格文件放在 {packsRoot}）");
                }
                try {
                    var inst = ResolveInstance(ctx);
                    ReportStyleStore.Set(inst, mode);
                    string label = pack == null ? "照原報表" : $"風格文件「{pack.Name}」";
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 報表風格 → {label}  ({inst.FileName ?? "(未命名)"} :{inst.Port})");
                    return Results.Ok(new { Mode = mode, Guide = pack?.Guide, Message = $"報表風格已切換為{(pack == null ? "「照原報表」" : label)}" });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    return Results.Problem(detail: $"❌ 沒有切換：{ex.Message}", statusCode: 503);       // 設定檔暫時讀寫不了，原本的選擇都還在
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

        }

        static string[] StyleModes(StylePackScan scan) =>
            new[] { StylePacks.FollowReport }.Concat(scan.Packs.Select(p => p.Id)).ToArray();
    }
}
