using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapProtection(WebApplication app) {

            // =====================================================================
            // 資料保護：逐欄設定
            // =====================================================================

            static bool IsSystemTable(Table t) =>
                t.Name.StartsWith("LocalDateTable_") || t.Name.StartsWith("DateTableTemplate_");

            const int MaxLoosenPerConfirm = 12;       // 確認視窗列得完的數量：使用者同意的必須是他看得到的

            // 每個欄位目前的等級、是誰決定的、有沒有建議。AI 也可以讀 —— 等級是結構資訊，
            // 知道哪些欄位受限，它才寫得出一次就過的查詢。
            app.MapGet("/api/protection", (HttpContext ctx) => RunModel(ctx, "讀取資料保護設定", (model, inst) => {
                var catalog = DerivationLoader.FromModel(model);
                var stale   = new List<ProtectionStore.Entry>();
                var match   = ProtectionStore.Find(inst, catalog);
                var problem = match.Problem;
                bool allOpen = match.AllOpen;                  // 使用者按過「一鍵關閉保護」：每一欄都回報成開放，另外附上恢復後的等級
                var policy  = new DataGuard.Policy(
                    problem == null ? ProtectionStore.LevelsOf(match.Entries(), catalog, stale, match.TagsOnly)
                                    : new Dictionary<string, DataGuard.Level>(), catalog, allOpen);

                var counts = new Dictionary<DataGuard.Level, int> {
                    [DataGuard.Level.Open] = 0, [DataGuard.Level.Pseudonym] = 0,
                    [DataGuard.Level.CountOnly] = 0, [DataGuard.Level.AggregateOnly] = 0 };
                var behind = new Dictionary<DataGuard.Level, int>(counts);     // 全開放時：恢復保護之後各等級會有幾欄
                int suggested = 0;
                var tables = new List<object>();
                foreach (var t in model.Tables.Where(t => !IsSystemTable(t)).OrderBy(t => t.Name)) {
                    var cols = new List<object>();
                    foreach (var c in t.Columns.Where(c => c.Type != ColumnType.RowNumber).OrderBy(c => c.Name)) {
                        bool numeric = catalog.Catalog[t.Name][c.Name];
                        var level = policy.OfColumn(t.Name, c.Name, out var source, out var rule);
                        counts[level]++;
                        string? underlying = null, underlyingSource = null, underlyingRule = null;
                        if (allOpen) {
                            var u = policy.UnderlyingOfColumn(t.Name, c.Name, out underlyingSource, out underlyingRule);
                            behind[u]++;
                            underlying = DataGuard.LevelKey(u);
                        }
                        string? why = null;
                        // 使用者親自決定過的欄位不再提示 —— 他把建議略過（明確設成開放）就是答案，
                        // 「有建議 0」才會等於「我都看過了」。保護關閉中也不提示：他已經決定整個模型都開放
                        DataGuard.Level? hint = !allOpen && level == DataGuard.Level.Open && source != "explicit"
                            ? DataGuard.Suggest(c.Name, numeric, out why) : null;
                        if (hint != null) suggested++;
                        cols.Add(new {
                            Name = c.Name, DataType = c.DataType.ToString(), Numeric = numeric, IsHidden = c.IsHidden,
                            Level = DataGuard.LevelKey(level), Source = source, Rule = rule,
                            Suggested = hint == null ? null : DataGuard.LevelKey(hint.Value), SuggestedWhy = why,
                            // 保護關閉中（全開放）才有：恢復之後這一欄會回到的等級、由誰決定
                            Underlying = underlying, UnderlyingSource = underlyingSource, UnderlyingRule = underlyingRule
                        });
                    }
                    tables.Add(new { Name = t.Name, IsHidden = t.IsHidden, Columns = cols });
                }
                return new {
                    Enabled    = DataGuard.Enabled,
                    File       = inst.FileName,
                    PathKnown  = inst.FilePath != null,           // false＝服務看不到檔案路徑（從 Power BI 裡面開啟的）
                    CanSave    = match.Key.Length > 0,
                    // 這個模型有沒有逐欄設定。看的是「有沒有任何一筆設定」，不是「設定檔在不在」——
                    // 重設之後檔案還在，但裡面是空的，那和沒設定過是同一回事。按過「一鍵關閉保護」也算設定過：那是使用者的決定
                    Configured = problem == null && match.File != null && (match.File.Entries.Count > 0 || allOpen),
                    // 使用者在儀表板關閉了整個模型的保護（全開放）：每一欄的 level 都是 open、source 是 allOpen，
                    // underlying 是恢復之後會回到的等級。只影響欄位等級 —— 列數上限、TOCSV／INFO.* 的禁令、DMV 白名單照舊
                    AllOpen      = allOpen,
                    AllOpenSince = match.AllOpenSince,
                    SavedAt    = problem == null ? match.File?.SavedAt : null,
                    // 設定是靠內容認出來的（檔案換過位置、改過名，或這次看不到路徑）：告訴使用者它原本是哪個檔案的
                    InheritedFrom = problem == null && match.File != null && !match.Exact ? match.File.File : null,
                    ModelId    = match.Key,                        // 儀表板用它記「這份模型我看過了」之類只屬於這個瀏覽器的狀態
                    MaxLoosenPerConfirm,
                    ConfirmTimeoutSeconds = HumanConfirm.TimeoutSeconds,
                    // 使用者按過「暫停確認」：到這個時間（UTC）之前，改寫 Power Query 不跳確認視窗。沒有時限時是 9999 年
                    ConfirmPausedUntil  = ConfirmPause.Until(PauseKey(inst), DateTime.UtcNow),
                    ConfirmPauseMinutes = ConfirmPause.Minutes,
                    Problem    = problem,
                    Summary = new {
                        Open = counts[DataGuard.Level.Open], Pseudonym = counts[DataGuard.Level.Pseudonym],
                        CountOnly = counts[DataGuard.Level.CountOnly], AggregateOnly = counts[DataGuard.Level.AggregateOnly],
                        Suggested = suggested
                    },
                    // 全開放時：恢復保護之後各等級會有幾欄（儀表板的「恢復保護」說明用）
                    UnderlyingSummary = allOpen ? new {
                        Open = behind[DataGuard.Level.Open], Pseudonym = behind[DataGuard.Level.Pseudonym],
                        CountOnly = behind[DataGuard.Level.CountOnly], AggregateOnly = behind[DataGuard.Level.AggregateOnly]
                    } : null,
                    Limits = new { DataGuard.MaxDetailRows, DataGuard.MaxAggregateRows, DataGuard.MaxRowsWithMoney },
                    // 對不到欄位的設定：欄位被刪了，或在沒有固定代號的情況下改了名
                    Stale  = stale.Select(e => new { e.Table, e.Column, e.Level }).ToList(),
                    Tables = tables
                };
            }, save: false));

            // 變更逐欄設定。收緊立刻生效；只要有任何一欄變寬鬆，就要使用者在確認視窗按「是」，否則整批不套用。
            // （儀表板因此把一次儲存拆成兩次送：先送收緊，再送放寬 —— 錯過視窗不會連收緊的也沒存到。）
            app.MapPost("/api/protection", async (ProtectionRequest req, HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    bool reset  = req.Reset == true;
                    var changes = req.Changes ?? Array.Empty<ProtectionChange>();
                    if (!reset && changes.Length == 0) return Results.BadRequest("❌ Changes 不可為空");
                    if (changes.Length > 5000) return Results.BadRequest("❌ 一次最多 5000 筆變更");

                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 🛡️ 變更資料保護設定：{inst.FileName}（{(reset ? "重設" : changes.Length + " 筆")}）");

                    DataGuard.Derivations catalog;
                    using (var server = new Server()) {
                        server.Connect($"Data Source=localhost:{inst.Port};");
                        catalog = DerivationLoader.FromModel(server.Databases[0].Model);
                    }
                    var tagOf = new Dictionary<string, string>();          // 表＋欄 → 固定代號
                    foreach (var kv in catalog.TagToColumn) tagOf[DataGuard.Policy.Key(kv.Value.Table, kv.Value.Column)] = kv.Key;

                    var match = ProtectionStore.Find(inst, catalog);
                    if (match.Key.Length == 0) return Results.BadRequest(NoIdentityMessage);
                    string? problem = match.Problem;
                    if (problem != null && !reset)
                        return Results.Json(new { Error = "⛔ 設定檔讀不出來，要先重設", Reason = problem }, statusCode: 409);
                    // 保護關閉中（全開放）：逐欄設定暫停生效，這時改它只會讓畫面和實際行為對不上。先恢復保護再改。
                    // 重設例外 —— 它連「全開放」一起清掉，回到通用規則（那是收緊，不必確認）
                    if (match.AllOpen && !reset)
                        return Results.Json(new {
                            Error  = "⛔ 這個模型的保護目前是關閉的（全開放），逐欄設定暫停生效",
                            Reason = "使用者在儀表板關掉了「資料保護」的開關。要逐欄設定，請先到儀表板把它打開。"
                        }, statusCode: 409);

                    var oldEntries = problem == null ? match.Entries() : new List<ProtectionStore.Entry>();
                    var before = new DataGuard.Policy(ProtectionStore.LevelsOf(oldEntries, catalog, null, match.TagsOnly), catalog, match.AllOpen);

                    // 先把舊設定對到欄位現在的名字（改過名的在這裡跟上），對不上的原樣留著
                    var work = new Dictionary<string, ProtectionStore.Entry>();
                    var orphans = new List<ProtectionStore.Entry>();
                    if (!reset) foreach (var e in oldEntries) {
                        var now = ProtectionStore.Locate(e, catalog, match.TagsOnly);
                        if (now == null) { orphans.Add(e); continue; }
                        work[DataGuard.Policy.Key(now.Value.Table, now.Value.Column)] =
                            new ProtectionStore.Entry { Table = now.Value.Table, Column = now.Value.Column, Level = e.Level, Tag = e.Tag };
                    }

                    bool onlyStale = !reset;        // 這次只是在清「對不到欄位的殘留設定」
                    foreach (var ch in changes) {
                        if (string.IsNullOrWhiteSpace(ch.Table) || string.IsNullOrWhiteSpace(ch.Column))
                            return Results.BadRequest("❌ 每一筆變更都要有 Table 與 Column");
                        bool toDefault = (ch.Level ?? "").Trim().Equals("default", StringComparison.OrdinalIgnoreCase);
                        if (!toDefault && !DataGuard.TryParseLevel(ch.Level, out _))
                            return Results.BadRequest($"❌ 不認得的等級「{ch.Level}」（可用 open / pseudonym / countOnly / aggregateOnly / default）");

                        string key = DataGuard.Policy.Key(ch.Table, ch.Column);
                        bool exists = catalog.Catalog.TryGetValue(ch.Table, out var tcols) && tcols.ContainsKey(ch.Column);
                        if (!exists) {
                            // 欄位已經不在模型裡：只允許把殘留的設定清掉
                            if (!toDefault) return Results.BadRequest($"❌ 模型裡沒有 '{ch.Table}'[{ch.Column}]");
                            orphans.RemoveAll(o => DataGuard.Policy.Key(o.Table, o.Column) == key);
                            continue;
                        }
                        onlyStale = false;
                        if (toDefault) { work.Remove(key); continue; }

                        DataGuard.TryParseLevel(ch.Level, out var level);
                        if (level == DataGuard.Level.AggregateOnly && !tcols![ch.Column])
                            return Results.BadRequest($"❌ '{ch.Table}'[{ch.Column}] 不是數值欄位，不能設成「只能彙總」—— "
                                                    + "文字欄位的最大值／最小值就是一個真實的值。請改用「只能計數」或「換成代號」。");
                        // 用模型裡的正式名稱存（請求裡的大小寫可能不同）
                        string realTable  = catalog.Catalog.Keys.First(k => k.Equals(ch.Table, StringComparison.OrdinalIgnoreCase));
                        string realColumn = tcols!.Keys.First(k => k.Equals(ch.Column, StringComparison.OrdinalIgnoreCase));

                        // 本來就開放、也不是在蓋掉通用規則的欄位，「設成開放」不必記。
                        // 記了的話，這一欄會從「建議設成受限」的清單上消失、顯示成使用者親自決定過 ——
                        // 而這個端點分不出送請求的是使用者還是 AI。
                        if (level == DataGuard.Level.Open && !work.ContainsKey(key)
                            && before.OfColumn(realTable, realColumn) == DataGuard.Level.Open) continue;

                        work[key] = new ProtectionStore.Entry {
                            Table = realTable, Column = realColumn, Level = DataGuard.LevelKey(level),
                            Tag = tagOf.TryGetValue(key, out var tag) ? tag : null
                        };
                    }

                    var newEntries = work.Values.Concat(orphans).ToList();
                    if (!reset && problem == null && ProtectionStore.Same(oldEntries, newEntries))
                        return Results.Ok(new {
                            message = "沒有需要變更的項目", Tightened = 0, Loosened = 0, ConfirmedByUser = false,
                            SavedAt = match.File?.SavedAt
                        });
                    var after = new DataGuard.Policy(ProtectionStore.LevelsOf(newEntries, catalog, null, match.TagsOnly), catalog);

                    // 比的是「每一個欄位最後的等級」，不是請求裡寫了什麼 ——
                    // 清掉一筆殘留設定、或把某欄改回通用規則，都可能讓別的欄位跟著變寬鬆。
                    var loosened = new List<string>();
                    int tightened = 0;
                    foreach (var t in catalog.Catalog)
                        foreach (var c in t.Value.Keys) {
                            var was = before.OfColumn(t.Key, c);
                            var now = after.OfColumn(t.Key, c);
                            if (was == now) continue;
                            if (problem != null || DataGuard.IsLoosening(was, now))
                                loosened.Add(OneLine($"'{t.Key}'[{c}]：{DataGuard.LevelName(was)} → {DataGuard.LevelName(now)}"));
                            else tightened++;
                        }
                    loosened.Sort(StringComparer.Ordinal);      // 儀表板的等待畫面用同一個順序列，使用者才能逐行對照

                    bool needConfirm = loosened.Count > 0 || problem != null;
                    if (needConfirm) {
                        // 重設與清除殘留設定是「整批」的動作，使用者沒辦法分批送，所以不受 12 欄的限制 —— 視窗列出前幾個與總數
                        bool wide = reset || onlyStale;
                        if (!wide && loosened.Count > MaxLoosenPerConfirm)
                            return Results.BadRequest($"❌ 一次最多放寬 {MaxLoosenPerConfirm} 個欄位（這次有 {loosened.Count} 個）。"
                                                    + "確認視窗要列得出每一個，你才知道自己同意了什麼 —— 請分批儲存。");
                        string fileShown = Quoted(inst.FileName ?? "未命名的報表");
                        var text = new System.Text.StringBuilder();
                        if (wide) {
                            text.AppendLine(reset ? $"要清除「{fileShown}」全部的逐欄保護設定嗎？"
                                                  : $"要清除「{fileShown}」裡對不到欄位的保護設定嗎？");
                            if (reset) text.AppendLine("清除之後只剩通用規則（appsettings.json 裡的欄名樣式）。");
                            text.AppendLine();
                            text.AppendLine(problem != null
                                ? "目前的設定檔讀不出來，所以無法列出哪些欄位會變寬鬆。"
                                : $"有 {loosened.Count} 個欄位會變得比較寬鬆" + (loosened.Count > 0 ? "，例如：" : "。"));
                            foreach (var l in loosened.Take(8)) text.AppendLine("  • " + l);
                            if (loosened.Count > 8) text.AppendLine($"  …另有 {loosened.Count - 8} 個");
                        } else {
                            text.AppendLine($"要放寬「{fileShown}」這些欄位的資料保護嗎？");
                            text.AppendLine();
                            foreach (var l in loosened) text.AppendLine("  • " + l);
                        }
                        text.AppendLine();
                        text.AppendLine("按「是」之後，AI 讀得到的內容會變多。");
                        text.AppendLine();
                        text.AppendLine("這是你自己剛剛在儀表板按的，而且清單和你想的一樣 → 按「是」。");
                        text.AppendLine("你沒有按、清單不對，或有看不懂的項目 → 按「否」，什麼都不會變。");
                        text.AppendLine();
                        text.AppendLine($"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。");

                        var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認要放寬資料保護", text.ToString());
                        if (answer != HumanConfirm.Answer.Yes) {
                            DataGuard.Audit("NOT-CONFIRMED", $"放寬資料保護未獲確認（{answer}）：" + string.Join("；", loosened.Take(20)), "", 0, inst.FileName);
                            return Results.Json(new {
                                Error    = "⛔ 放寬資料保護需要使用者本人確認，而這次沒有獲得同意",
                                Reason   = HumanConfirm.Explain(answer) + "這一批變更沒有套用。",
                                Answer   = answer.ToString(),
                                RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer),
                                Loosened = loosened,
                                Hint     = "整批變更都沒有套用（包含其中收緊的部分）。AI 無法代替使用者按下確認；"
                                         + "請向使用者說明要放寬哪些欄位、為什麼，由他在儀表板的「資料保護」分頁自己調整。"
                            }, statusCode: 403);
                        }

                        // 視窗開著的那段時間，設定可能已經被另一個請求改過（收緊不必確認，隨時存得進去）。
                        // 這時照舊清單存下去，會把那些變更蓋掉 —— 使用者同意的只有視窗上那幾行，不是「順便還原別的」。
                        var current = ProtectionStore.Find(inst, catalog);
                        if (current.Key != match.Key || (problem == null && !ProtectionStore.Same(current.Entries(), oldEntries))) {
                            DataGuard.Audit("NOT-APPLIED", "等待確認的期間設定被改過，這一批沒有套用", "", 0, inst.FileName);
                            return Results.Json(new {
                                Error  = "⛔ 設定在等待確認的期間被改過，這一批沒有套用",
                                Reason = "你回答確認視窗之前，這份模型的保護設定已經有別的變更存進去了。為了不把那些變更蓋掉，這一批沒有套用。"
                                       + "請重新整理後再試一次。"
                            }, statusCode: 409);
                        }
                    }

                    bool wasAllOpen = match.AllOpen;        // 重設時連全開放一起清掉
                    var saved = ProtectionStore.Save(inst, catalog, match, newEntries,
                                                     reset ? ProtectionStore.AllOpenChange.Off : ProtectionStore.AllOpenChange.Keep);
                    DataGuard.Audit("PROTECTION", $"逐欄設定已變更：收緊 {tightened}、放寬 {loosened.Count}"
                                  + (wasAllOpen ? "（原本是全開放，一併恢復保護）" : "")
                                  + (loosened.Count > 0 ? "（使用者已確認）：" + string.Join("；", loosened.Take(20)) : ""), "", 0, inst.FileName);
                    Console.WriteLine($"✅ 資料保護設定已儲存：收緊 {tightened} 欄、放寬 {loosened.Count} 欄" + (needConfirm ? "（使用者已確認）" : ""));
                    return Results.Ok(new {
                        message = reset ? (wasAllOpen ? "已清除這個模型的逐欄設定，並恢復保護（照通用規則）" : "已清除這個模型的逐欄設定")
                                        : $"已儲存：收緊 {tightened} 欄、放寬 {loosened.Count} 欄",
                        Tightened = tightened, Loosened = loosened.Count, ConfirmedByUser = needConfirm,
                        SavedAt = saved.SavedAt
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 變更資料保護設定失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

        }
    }
}
