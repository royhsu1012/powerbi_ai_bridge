using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapAllOpen(WebApplication app) {

            // =====================================================================
            // 資料保護：整個模型一鍵關閉／恢復（全開放）
            // =====================================================================
            // 使用者在做一份全新的報表、或模型裡沒有敏感資料時，逐欄放寬太慢（一次 12 欄、每次都要按確認視窗）。
            // 這兩個端點給儀表板上的「一鍵關閉保護」與「恢復保護」用：
            //   · 關閉是放寬，所以仍然要使用者本人決定。從儀表板按的 —— 瀏覽器來源標頭（DashboardRequest）＋看過說明的票
            //     （OpenTickets）＋人在儀表板前面（HumanPresence）—— 直接生效，不再跳 Windows 確認視窗：那一下就是他的決定。
            //     從 API 用戶端送來的（PowerShell、AI）、或三樣有任何一樣不成立，一律改走確認視窗，和逐欄放寬一樣
            //   · 恢復是收緊，誰送都立刻生效
            // 逐欄設定留在設定檔裡不動：關閉時暫停生效、恢復時原樣回來。

            // 全開放會影響什麼（儀表板的說明與確認視窗共用）：目前受限的欄數、由誰決定、每一欄的變化
            (int Restricted, int ByPattern, int Explicit, List<string> Lines) AllOpenImpact(DataGuard.Policy underlying, DataGuard.Derivations catalog) {
                int byPattern = 0, byExplicit = 0;
                var lines = new List<string>();
                foreach (var t in catalog.Catalog)
                    foreach (var c in t.Value.Keys) {
                        var level = underlying.UnderlyingOfColumn(t.Key, c, out var source, out _);
                        if (level == DataGuard.Level.Open) continue;
                        if (source == "explicit") byExplicit++; else byPattern++;
                        lines.Add(OneLine($"'{t.Key}'[{c}]：{DataGuard.LevelName(level)} → 開放"));
                    }
                lines.Sort(StringComparer.Ordinal);
                return (lines.Count, byPattern, byExplicit, lines);
            }

            // 票綁著的東西：哪一份設定檔、這次打開的模型身分、現在是不是全開放、逐欄設定的內容
            string AllOpenScope(ProtectionStore.Match m) =>
                m.Key + "\u0001" + m.Identity + "\u0001" + (m.AllOpen ? "allopen" : "guarded") + "\u0001" + ProtectionStore.Fingerprint(m.Entries());

            // 按下「一鍵關閉保護」時先看到的說明：會影響幾欄、哪些。從儀表板來的請求同時拿到一張票，套用時要帶回來；
            // API 用戶端也可以讀（都是結構資訊），只是拿不到票 —— 它要關就得走確認視窗
            app.MapPost("/api/protection/all-open/preview", (HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    DataGuard.Derivations catalog;
                    using (var server = new Server()) {
                        server.Connect($"Data Source=localhost:{inst.Port};");
                        catalog = DerivationLoader.FromModel(server.Databases[0].Model);
                    }
                    var match = ProtectionStore.Find(inst, catalog);
                    if (match.Key.Length == 0) return Results.BadRequest(NoIdentityMessage);
                    if (match.Problem != null)
                        return Results.Json(new { Error = "⛔ 設定檔讀不出來，要先重設", Reason = match.Problem }, statusCode: 409);
                    var underlying = new DataGuard.Policy(ProtectionStore.LevelsOf(match.Entries(), catalog, null, match.TagsOnly), catalog);
                    var impact = AllOpenImpact(underlying, catalog);
                    bool fromDashboard = DashboardRequest.IsFromDashboard(ctx, out _);
                    return Results.Ok(new {
                        File = inst.FileName, AllOpen = match.AllOpen, AllOpenSince = match.AllOpenSince,
                        TotalColumns = catalog.Catalog.Sum(t => t.Value.Count),
                        Restricted = impact.Restricted, ByPattern = impact.ByPattern, Explicit = impact.Explicit,
                        Samples = impact.Lines.Take(12).ToList(),
                        Limits = new { DataGuard.MaxDetailRows, DataGuard.MaxAggregateRows, QueryRunner.MaxOpenRows },
                        FromDashboard = fromDashboard,
                        Ticket = fromDashboard && !match.AllOpen ? OpenTickets.Issue(AllOpenScope(match)) : null,
                        TicketSeconds = OpenTickets.LifetimeSeconds
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 讀取全開放說明失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 關閉（AllOpen: true）或恢復（AllOpen: false）整個模型的保護
            app.MapPost("/api/protection/all-open", async (AllOpenRequest req, HttpContext ctx) => {
                try {
                    if (req.AllOpen == null)
                        return Results.BadRequest("❌ 要給 AllOpen：true 關閉這個模型的保護（全開放）、false 恢復保護");
                    var inst = ResolveInstance(ctx);
                    bool turnOn = req.AllOpen == true;
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 🛡️ {(turnOn ? "關閉" : "恢復")}整個模型的資料保護：{inst.FileName}");

                    DataGuard.Derivations catalog;
                    using (var server = new Server()) {
                        server.Connect($"Data Source=localhost:{inst.Port};");
                        catalog = DerivationLoader.FromModel(server.Databases[0].Model);
                    }
                    var match = ProtectionStore.Find(inst, catalog);
                    if (match.Key.Length == 0) return Results.BadRequest(NoIdentityMessage);
                    if (match.Problem != null)
                        return Results.Json(new { Error = "⛔ 設定檔讀不出來，要先重設", Reason = match.Problem }, statusCode: 409);
                    var underlying = new DataGuard.Policy(ProtectionStore.LevelsOf(match.Entries(), catalog, null, match.TagsOnly), catalog);
                    var impact = AllOpenImpact(underlying, catalog);
                    bool fromDashboard = DashboardRequest.IsFromDashboard(ctx, out var headerWhy);

                    // ── 恢復：收緊，誰送都立刻生效 ──
                    if (!turnOn) {
                        if (!match.AllOpen)
                            return Results.Ok(new { message = "這個模型的保護本來就是開著的，沒有需要變更的項目", AllOpen = false, Restricted = impact.Restricted });
                        var savedOff = ProtectionStore.Save(inst, catalog, match, match.Entries(), ProtectionStore.AllOpenChange.Off);
                        DataGuard.Audit("PROTECTION-RESTORE",
                            $"恢復整個模型的保護：{impact.Restricted} 欄回到受限（通用規則 {impact.ByPattern}、逐欄設定 {impact.Explicit}）；來源 {(fromDashboard ? "儀表板" : "API")}",
                            "", 0, inst.FileName);
                        Console.WriteLine($"✅ 已恢復保護：{impact.Restricted} 欄回到受限");
                        return Results.Ok(new {
                            message = $"已恢復保護：{impact.Restricted} 欄回到受限", AllOpen = false,
                            Restricted = impact.Restricted, ByPattern = impact.ByPattern, Explicit = impact.Explicit, SavedAt = savedOff.SavedAt
                        });
                    }

                    // ── 關閉：放寬，要使用者本人決定 ──
                    if (match.AllOpen)
                        return Results.Ok(new { message = "這個模型的保護已經是關閉的（全開放）", AllOpen = true, AllOpenSince = match.AllOpenSince, Opened = 0 });

                    string via = "dialog";
                    string? why;
                    if (fromDashboard) {
                        if (string.IsNullOrWhiteSpace(req.Ticket))
                            return Results.BadRequest("❌ 請先按「一鍵關閉保護」看過說明再確認（這個請求沒有帶說明的票）");
                        if (!OpenTickets.Redeem(req.Ticket, AllOpenScope(match), out var ticketWhy))
                            return Results.Json(new { Error = "⛔ " + ticketWhy, Reason = ticketWhy }, statusCode: 409);
                        if (HumanPresence.AtDashboard(out var presenceWhy)) { via = "dashboard"; why = null; }
                        else why = "這個請求來自儀表板，但服務沒辦法確認你人在瀏覽器前面（" + presenceWhy + "）。";
                    } else {
                        why = "這個請求不是從儀表板送出的（" + headerWhy + "），多半是 AI 或腳本送的。";
                    }

                    bool confirmed = false;
                    if (via == "dialog") {
                        string fileShown = Quoted(inst.FileName ?? "未命名的報表");
                        var text = new System.Text.StringBuilder();
                        text.AppendLine($"要關閉「{fileShown}」整個模型的資料保護嗎？");
                        text.AppendLine();
                        text.AppendLine($"關閉之後每一欄都是「開放」：AI 讀得到這份模型任何欄位的內容，一次最多可以要 {QueryRunner.MaxOpenRows:N0} 列。");
                        text.AppendLine("改寫 Power Query 也不再每次問你。");
                        text.AppendLine(impact.Restricted == 0
                            ? "目前沒有任何欄位受限，關閉前後 AI 讀得到的一樣多。"
                            : $"目前有 {impact.Restricted} 個欄位受限（通用規則 {impact.ByPattern}、逐欄設定 {impact.Explicit}），例如：");
                        foreach (var l in impact.Lines.Take(8)) text.AppendLine("  • " + l);
                        if (impact.Lines.Count > 8) text.AppendLine($"  …另有 {impact.Lines.Count - 8} 個");
                        text.AppendLine();
                        text.AppendLine(why);
                        text.AppendLine("是你自己剛剛在儀表板按的 → 按「是」。");
                        text.AppendLine("你沒有按 → 按「否」，什麼都不會變。要自己關的話，到儀表板的「資料保護」分頁按「一鍵關閉保護」。");
                        text.AppendLine();
                        text.AppendLine($"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。");

                        Console.WriteLine($"   {why}改走確認視窗。");
                        var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認要關閉整個模型的資料保護", text.ToString());
                        if (answer != HumanConfirm.Answer.Yes) {
                            DataGuard.Audit("NOT-CONFIRMED",
                                $"關閉整個模型的保護未獲確認（{answer}；來源：{(fromDashboard ? "儀表板，但無法確認人在前面" : "API")}）", "", 0, inst.FileName);
                            return Results.Json(new {
                                Error    = "⛔ 關閉整個模型的保護需要使用者本人確認，而這次沒有獲得同意",
                                Reason   = HumanConfirm.Explain(answer) + "保護維持原狀。",
                                Answer   = answer.ToString(),
                                RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer),
                                Hint     = "AI 無法代替使用者按下確認，也不該為了讓查詢通過而關閉保護。"
                                         + "請向使用者說明需要哪些欄位、為什麼，由他在儀表板的「資料保護」分頁決定。"
                            }, statusCode: 403);
                        }
                        // 視窗開著的期間設定可能被改過：使用者同意的是他看到的那一份
                        var current = ProtectionStore.Find(inst, catalog);
                        if (current.Key != match.Key || current.AllOpen || !ProtectionStore.Same(current.Entries(), match.Entries())) {
                            DataGuard.Audit("NOT-APPLIED", "等待確認的期間保護設定被改過，沒有關閉保護", "", 0, inst.FileName);
                            return Results.Json(new {
                                Error  = "⛔ 設定在等待確認的期間被改過，沒有套用",
                                Reason = "你回答確認視窗之前，這份模型的保護設定已經有別的變更存進去了。請重新整理後再試一次。"
                            }, statusCode: 409);
                        }
                        confirmed = true;
                    }

                    var saved = ProtectionStore.Save(inst, catalog, match, match.Entries(), ProtectionStore.AllOpenChange.On);
                    string how = confirmed ? "使用者在確認視窗同意" : "使用者在儀表板按的";
                    DataGuard.Audit("PROTECTION-ALLOPEN",
                        $"關閉整個模型的保護（全開放）：{impact.Restricted} 欄變成開放（通用規則 {impact.ByPattern}、逐欄設定 {impact.Explicit}）；{how}",
                        "", 0, inst.FileName);
                    Console.WriteLine($"🔓 已關閉這個模型的保護（全開放）：{impact.Restricted} 欄變成開放 —— {how}");
                    return Results.Ok(new {
                        message = $"已關閉這個模型的保護（全開放）：{impact.Restricted} 欄變成開放",
                        AllOpen = true, AllOpenSince = saved.AllOpenSince, Opened = impact.Restricted,
                        ByPattern = impact.ByPattern, Explicit = impact.Explicit,
                        ConfirmedByUser = confirmed, Via = via, SavedAt = saved.SavedAt
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 關閉／恢復整個模型的保護失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

        }
    }
}
