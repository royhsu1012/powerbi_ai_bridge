namespace PBIBridgeCSharp {

    partial class Program {

        // 綁著開著的那一份 Power BI：關掉再開是另一個引擎行程，暫停不會跟過去
        static string PauseKey(PbiInstance inst) => $"{inst.MsmdsrvPid}:{inst.Port}";

        static void MapConfirmPause(WebApplication app) {

            // 儀表板「資料保護」分頁的「暫停確認」：一段時間內改寫 Power Query 不跳確認視窗（見 ConfirmPause）。
            //   · 開始是放寬，只收儀表板送的：API 用戶端（AI、腳本）一律 403，連確認視窗都不跳 —— 這個決定不該由 AI 提出。
            //     服務認不出人在儀表板前面時（例如頁面開在別的視窗裡）改問一次確認視窗，和一鍵關閉保護一樣
            //   · 結束（Minutes: 0）是收緊，誰送都立刻生效
            app.MapPost("/api/protection/confirm-pause", async (ConfirmPauseRequest req, HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    string key = PauseKey(inst);
                    if (req.Minutes == 0) {
                        bool was = ConfirmPause.Stop(key, DateTime.UtcNow);
                        if (was) DataGuard.Audit("CONFIRM-RESUMED", "恢復 Power Query 變更的確認", "", 0, inst.FileName);
                        return Results.Ok(new { message = was ? "已恢復確認" : "確認本來就沒有暫停" });
                    }
                    if (req.Minutes is not int minutes || !ConfirmPause.Minutes.Contains(minutes))
                        return Results.BadRequest($"❌ Minutes 只能是 {string.Join("、", ConfirmPause.Minutes)}，或 0 立刻恢復確認");
                    if (!DataGuard.Enabled)
                        return Results.BadRequest("❌ 資料保護沒有啟用，改寫 Power Query 本來就不會跳確認視窗");

                    if (!DashboardRequest.IsFromDashboard(ctx, out var headerWhy)) {
                        DataGuard.Audit("NOT-CONFIRMED", $"拒絕暫停確認：不是從儀表板送出的（{headerWhy}）", "", 0, inst.FileName);
                        return Results.Json(new {
                            Error  = "⛔ 暫停確認只能由使用者在儀表板上按",
                            Reason = $"這個請求不是從儀表板送出的（{headerWhy}）。",
                            Hint   = "照常送出變更，由使用者在確認視窗決定。要不要暫停是他的決定，不要請他為了省事去按。"
                        }, statusCode: 403);
                    }
                    if (!HumanPresence.AtDashboard(out var presenceWhy)) {
                        var text = $"要讓 AI 在 {minutes} 分鐘內直接改寫「{Quoted(inst.FileName ?? "未命名的報表")}」的 Power Query，不再每次問你嗎？\n\n"
                                 + $"這個請求來自儀表板，但服務沒辦法確認你人在瀏覽器前面（{presenceWhy}）。\n\n"
                                 + "是你自己剛剛在儀表板按的 → 按「是」。你沒有按 → 按「否」。\n\n"
                                 + $"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。";
                        var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認要暫停確認", text);
                        if (answer != HumanConfirm.Answer.Yes) {
                            DataGuard.Audit("NOT-CONFIRMED", $"暫停確認未獲同意（{answer}）", "", 0, inst.FileName);
                            return Results.Json(new {
                                Error  = "⛔ 暫停確認需要使用者本人同意，而這次沒有獲得同意",
                                Reason = HumanConfirm.Explain(answer) + "確認照舊。",
                                Answer = answer.ToString(),
                                RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer)
                            }, statusCode: 403);
                        }
                    }

                    var until = ConfirmPause.Start(key, minutes, DateTime.UtcNow);
                    DataGuard.Audit("CONFIRM-PAUSED", $"使用者在儀表板暫停 Power Query 變更的確認 {minutes} 分鐘，到 {until.ToLocalTime():HH:mm}", "", 0, inst.FileName);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⏸️ 改寫 Power Query 的確認暫停到 {until.ToLocalTime():HH:mm}：{inst.FileName}");
                    return Results.Ok(new { message = $"已暫停確認，{until.ToLocalTime():HH:mm} 自動恢復", ConfirmPausedUntil = until });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 暫停確認失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });
        }
    }
}
