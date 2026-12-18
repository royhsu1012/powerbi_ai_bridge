using System.Diagnostics;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapDesktop(WebApplication app) {

            // =====================================================================
            // Power BI Desktop 本身（不是模型）：有沒有未存檔的變更、從磁碟重新載入、看畫面。
            // 走微軟的 Desktop Bridge（見 DesktopBridge）。連不上時每個端點都會講退路。
            // =====================================================================

            static IResult Fail(OpException ex) => Results.Json(ex.Message, statusCode: ex.StatusCode);

            app.MapGet("/api/desktop-state", async (HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    try {
                        var state = await DesktopBridge.GetStateAsync(DesktopBridge.PipeName(inst.PbiPid));
                        return Results.Ok(new { Available = true, File = state.FilePath ?? inst.FilePath, inst.Kind, state.HasUnsavedChanges });
                    } catch (OpException ex) when (ex.StatusCode is 503 or DesktopBridge.HostBusyStatus) {
                        // Blocked：功能有，但 Power BI 現在不接受操作（多半開著對話框，P-037）。和「這台電腦沒有這個功能」分開
                        return Results.Ok(new { Available = false, Blocked = ex.StatusCode == DesktopBridge.HostBusyStatus,
                                                File = inst.FilePath, inst.Kind, Reason = ex.Message });
                    }
                } catch (OpException ex) {
                    return Fail(ex);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 改完 PBIP 的檔案之後，讓 Power BI 從磁碟重新載入。取代「請使用者按接受變更」。
            app.MapPost("/api/desktop-reload", async (DesktopReloadRequest req, HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    if (inst.Kind != "PBIP")
                        throw new OpException($"❌ 只有 PBIP 專案能從磁碟重新載入。目前開啟的是 {inst.Kind}。");
                    bool model = req.ReloadModel == true;
                    // 記下載入當時磁碟上的報表：接下來截圖時，檔案沒再變就不用重新載入一次（P-032）
                    string? stamp = null;
                    try { stamp = ReportPages.FolderStamp(Path.Combine(ReportPagesDir(inst), "..", "..")); } catch (OpException) { }
                    var sw = Stopwatch.StartNew();
                    await Task.Run(() => DesktopBridge.Reload(inst, model));
                    if (stamp != null) DesktopBridge.Remember(DesktopBridge.LoadKey(inst), stamp);
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 🔄 從磁碟重新載入{(model ? "（含模型）" : "（只有報表）")}  ({inst.FileName ?? "(未命名)"} :{inst.Port})");
                    return Results.Ok(new {
                        Reloaded = true, Model = model, File = inst.FileName, Seconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
                        Message  = model ? "已從磁碟重新載入報表與模型" : "已從磁碟重新載入報表（模型沒有動）"
                    });
                } catch (OpException ex) {
                    return Fail(ex);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 擷取一頁或其中一塊。圖會原樣交給 AI，所以先過 SnapshotGuard；檢查的範圍一律是整頁。
            app.MapPost("/api/desktop-screenshot", async (DesktopScreenshotRequest req, HttpContext ctx) => {
                const int MaxDialogMentions = 12;
                try {
                    if (string.IsNullOrWhiteSpace(req.Page)) return Results.BadRequest("❌ 要給 Page：頁面的顯示名稱或 ID");
                    if (req.Visual != null && req.Region != null) return Results.BadRequest("❌ Visual 與 Region 擇一");
                    if (req.Region != null && (req.Region.Length != 4 || req.Region.Any(v => !double.IsFinite(v)) || req.Region[2] <= 0 || req.Region[3] <= 0))
                        return Results.BadRequest("❌ Region 要四個數字：x、y、寬、高（PBIR 的頁面座標），寬與高要大於 0");

                    var inst   = ResolveInstance(ctx);
                    string pagesDir = ReportPagesDir(inst);
                    var page   = ReportPages.FindPage(pagesDir, req.Page);
                    var region = req.Visual != null ? ReportPages.VisualRegion(page, req.Visual)
                               : req.Region != null ? new DesktopBridge.Region(req.Region[0], req.Region[1], req.Region[2], req.Region[3])
                               : null;
                    string what = $"「{Quoted(page.Name)}」"
                                + (req.Visual != null ? $"的視覺 {Quoted(req.Visual)}"
                                 : region != null ? $"的一塊（x {region.X:0}、y {region.Y:0}、寬 {region.Width:0}、高 {region.Height:0}）" : "整頁");

                    // 截到的是 Power BI 記憶體裡的版面，檢查讀的是磁碟上的檔案，兩邊要是同一份。
                    // 磁碟上的報表和上一次載入時不一樣才重新載入：每次都載入，畫面每次都要幾秒才畫完（P-032）。
                    // 前後檔案的指紋要一樣，不然檢查的就不是截到的那一份。有未存檔的變更會在這裡被拒絕。
                    // 檢查的永遠是整頁，不是要截的那一塊：Power BI 照螢幕上的位置裁圖，會裁到別的地方（P-031）。
                    string seen  = ReportPages.FieldsIn(page).Fingerprint;
                    string stamp = ReportPages.FolderStamp(Path.Combine(pagesDir, "..", ".."));
                    // 報表檔改過、接下來要重新載入：壞掉的檔案不該載入，請呼叫端先跑過報表健檢再送一次。
                    // 檔案沒改過就不用健檢，每一張省半秒（P-038）
                    if (req.Checked != true && !DesktopBridge.IsLoaded(DesktopBridge.LoadKey(inst), stamp))
                        return Results.Ok(new { NeedsCheck = true });
                    bool reloaded = await Task.Run(() => DesktopBridge.EnsureLoaded(inst, stamp));
                    var usage = ReportPages.FieldsIn(page);
                    IResult Changed() => Results.Json("❌ 沒有截圖：檢查的時候這一頁的報表檔被改了，檢查到的不是畫面上的那一份。改完再截一次。", statusCode: 409);
                    if (usage.Fingerprint != seen) return Changed();

                    var verdict = await Task.Run(() => SnapshotGuard.Check(TargetOf(ctx), usage, ProtectionFor));
                    string probe = SnapshotGuard.ProbeQuery(usage.Fields);
                    bool asked = false;
                    if (!verdict.Allowed) {
                        bool canAsk = verdict.CanAsk && verdict.Restricted.Count <= MaxDialogMentions;
                        string reason = verdict.CanAsk && !canAsk
                            ? $"{verdict.Reason}確認視窗列不完（上限 {MaxDialogMentions} 個），使用者同意的必須是他看得到的全部內容。"
                            : verdict.Reason ?? "";
                        if (!canAsk || req.AskUser != true) {
                            DataGuard.Audit("SNAPSHOT-BLOCKED", $"{what}：{reason}", probe, 0, inst.FileName);
                            return Results.Json(new {
                                Error      = "⛔ 沒有截圖（資料保護）",
                                Reason     = reason,
                                Restricted = verdict.Restricted,
                                CanAskUser = canAsk,
                                Hint       = canAsk
                                    ? "換一個範圍沒有用：這一頁會顯示受限欄位的內容，截哪一塊都要使用者同意。只是要看數字就改用查詢。真的要看畫面時，"
                                    + "先向使用者說明要看哪一頁、為什麼，再加 -AskUser 重送，由他在確認視窗決定。"
                                    : verdict.CanAsk ? "這一頁用到的受限欄位多到確認視窗列不完，不能截圖。請使用者自己截圖給你。" : "這個狀況不能用單次同意放行。"
                            }, statusCode: 403);
                        }

                        var text = new System.Text.StringBuilder();
                        text.AppendLine("AI 想看一張報表的截圖，那一頁會顯示受限欄位的內容。要讓它看這一次嗎？");
                        text.AppendLine();
                        text.AppendLine($"報表：{OneLine(inst.FileName ?? "未命名的報表", 80)}");
                        text.AppendLine($"範圍：{what}");
                        text.AppendLine();
                        text.AppendLine("這一頁會顯示內容的受限欄位（直接放在視覺或篩選條件裡，或量值、計算資料行會把值取出來）：");
                        foreach (var m in verdict.Restricted) text.AppendLine("  • " + OneLine(m, 120));
                        text.AppendLine();
                        text.AppendLine("按「是」之後，這張圖會原樣交給 AI —— 圖上看得到的值都不會遮蔽，內容會離開這台電腦。");
                        text.AppendLine("圖是照螢幕上的位置裁的，可能帶到這一頁的其他部分。");
                        text.AppendLine("只放行這一張、這一次；保護設定不會改變。");
                        text.AppendLine();
                        text.AppendLine("是你請 AI 看這個畫面，而且你願意讓它看到這些內容 → 按「是」。");
                        text.AppendLine("不確定、看不懂，或你沒有請它看 → 按「否」。");
                        text.AppendLine();
                        text.AppendLine($"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。");

                        var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認要讓 AI 看這張截圖", text.ToString());
                        if (answer != HumanConfirm.Answer.Yes) {
                            DataGuard.Audit("NOT-CONFIRMED", $"截圖未獲確認（{answer}）：{what}", probe, 0, inst.FileName);
                            return Results.Json(new {
                                Error  = "⛔ 使用者沒有同意這張截圖",
                                Reason = HumanConfirm.Explain(answer) + "沒有截圖。",
                                Answer = answer.ToString(),
                                RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer),
                                Hint   = "不要連續重送，也不要換一個範圍再試。向使用者說明你需要看什麼、為什麼，等他回覆。"
                            }, statusCode: 403);
                        }
                        DataGuard.Audit("USER-OVERRIDE", $"使用者在確認視窗同意截圖：{what}", probe, 0, inst.FileName);
                        asked = true;
                    }

                    // 視窗開著的期間檔案可能被改過又重新載入：再對一次指紋
                    if (ReportPages.FieldsIn(page).Fingerprint != usage.Fingerprint) return Changed();
                    // 視窗的狀態決定一張圖要多久（P-038）：縮到最小先還原，再放到最上面讓它真的被畫出來。
                    // 都不搶焦點，截完放回原本的位置。KeepBehind 是不要動視窗的前後順序
                    bool? restored = await DesktopWindow.RestoreAsync(inst.PbiPid);
                    if (restored == null && DesktopWindow.IsMinimized(inst.PbiPid) == true)
                        throw new OpException("❌ Power BI 的視窗縮到最小，還原不了。這時畫一張圖要十秒上下，常常逾時。請使用者把視窗還原再截。", 409);
                    var raised = req.KeepBehind == true ? null : DesktopWindow.Raise(inst.PbiPid);
                    string pipe = DesktopBridge.PipeName(inst.PbiPid), key = DesktopBridge.LoadKey(inst);
                    DesktopBridge.SettledShot settled;
                    try {
                        if (raised != null || restored == true) await Task.Delay(250);
                        settled = await DesktopBridge.CaptureSettledAsync(pipe, page.Id, region, req.Scale ?? 1.0,
                                      sinceLoadMs: DesktopBridge.MsSinceLoad(key), maxWaitMs: DesktopBridge.WaitBudgetMs(key, page.Id));
                    } finally { DesktopWindow.PutBack(raised); }
                    DesktopBridge.NoteCaptured(key, page.Id);
                    DesktopBridge.SetRestless(key, !settled.Settled && settled.Frames > 1);
                    var shot = settled.Shot;
                    var size = DesktopBridge.PngSize(shot.Png);
                    string file = SaveScreenshot(page.Id, shot.Png);
                    DataGuard.Audit("SNAPSHOT", $"{what}（{usage.Visuals} 個視覺、{usage.Fields.Count} 個欄位{(asked ? "，使用者同意" : "")}）", probe, 0, inst.FileName);
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 📷 截圖 {what}{(asked ? "（使用者同意）" : "")}  ({inst.FileName ?? "(未命名)"} :{inst.Port})");
                    return Results.Ok(new {
                        File = file, Page = page.Name, PageId = page.Id,
                        Region = region == null ? null : new[] { region.X, region.Y, region.Width, region.Height },
                        Bytes = shot.Png.Length, Width = size?.Width, Height = size?.Height, usage.Visuals, Asked = asked,
                        Reloaded = reloaded, settled.Settled, settled.WaitedMs, Blank = DesktopBridge.LooksBlank(shot.Png),
                        settled.Frames, FrameMs = settled.FirstFrameMs, Restored = restored == true,
                        // 單張就要好幾秒：要的不是 Power BI 目前顯示的那一頁，只截了一張、沒有比對
                        Single = settled.Frames == 1 && !settled.Settled
                    });
                } catch (OpException ex) {
                    return Fail(ex);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });
        }

        /// <summary>這份 PBIP 的 definition\pages 資料夾。截圖之前要讀它才知道那一頁用到哪些欄位。</summary>
        static string ReportPagesDir(PbiInstance inst) {
            if (string.IsNullOrEmpty(inst.FilePath))
                throw new OpException("❌ 服務不知道這份報表的檔案路徑，沒辦法檢查那一頁用到的欄位，所以不能截圖。請使用者改用雙擊 .pbip 的方式開啟。");
            if (inst.Kind != "PBIP")
                throw new OpException($"❌ 截圖之前要先檢查那一頁用到的欄位，只有 PBIP 的報表檔讀得到。目前開啟的是 {inst.Kind}，請使用者另存成 PBIP。");
            var scope     = ResolveSaveScope(inst.FilePath);
            var reportDir = scope.Folders.FirstOrDefault(f =>
                                f.TrimEnd('\\', '/').EndsWith(".Report", StringComparison.OrdinalIgnoreCase))
                            ?? throw new OpException($"❌ 找不到這個 PBIP 的 .Report 資料夾（{scope.Problem ?? "預期在 .pbip 旁邊"}）", 404);
            var pagesDir  = Path.Combine(reportDir, "definition", "pages");
            if (!Directory.Exists(pagesDir))
                throw new OpException("❌ 這份報表不是分檔格式（沒有 definition\\pages 資料夾）。");
            return pagesDir;
        }

        /// <summary>圖放在暫存資料夾，不放進工具資料夾。超過一天的順手清掉。</summary>
        static string SaveScreenshot(string pageId, byte[] png) {
            string dir = Path.Combine(Path.GetTempPath(), "pbi-bridge-screenshots");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.png")) {
                try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            string safeId = new string(pageId.Where(char.IsLetterOrDigit).Take(24).ToArray());
            string file   = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{safeId}.png");
            File.WriteAllBytes(file, png);
            return file;
        }
    }
}
