using static PBIBridgeCSharp.ModelOperations;

namespace PBIBridgeCSharp {

    partial class Program {

            // =====================================================================
            // 會改變「資料怎麼載入」的寫入：資料保護啟用時要使用者本人確認
            // =====================================================================
            // DAX 寫出來的東西（量值、計算資料行、計算表）每次查詢都會被展開掃描，藏不住受限欄位。
            // Power Query 不一樣：M 不是 DAX，查詢掃描看不懂它。把某張表的 M 改成「把客戶名稱併進產品類別那一欄」，
            // 重新整理之後，受限的內容就躺在一個開放的欄位裡 —— 欄位層級的管制完全不知道。
            // 所以 M 的寫入不靠掃描，靠人：服務自己跳出確認視窗，列出要改什麼，使用者按「是」才執行。
            static async Task<IResult?> ConfirmDataShapeChange(PbiInstance inst, IReadOnlyList<string> what) {
                if (!DataGuard.Enabled || what.Count == 0) return null;
                if (ConfirmPause.Until(PauseKey(inst), DateTime.UtcNow) is DateTime pausedUntil) {
                    DataGuard.Audit("AUTO-CONFIRMED", $"暫停確認中（{ConfirmPause.Describe(pausedUntil)}），直接執行 Power Query 變更：" + string.Join("；", what), "", 0, inst.FileName);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⏸️ 暫停確認中，直接執行：{OneLine(string.Join("；", what), 200)}");
                    return null;
                }
                // 整個模型的保護已經由使用者關掉：每一欄都是開放的，沒有受限的內容可以被搬走，逐次確認就沒有意義了
                if (ProtectionIsOff(inst)) {
                    DataGuard.Audit("AUTO-CONFIRMED", "保護關閉中（全開放），直接執行 Power Query 變更：" + string.Join("；", what), "", 0, inst.FileName);
                    return null;
                }
                if (what.Count > 8)
                    return Results.BadRequest("❌ 一次最多確認 8 項 Power Query 變更（確認視窗要列得出每一項，使用者才知道自己同意了什麼）。請分批送出。");
                var text = new System.Text.StringBuilder();
                text.AppendLine($"有程式（通常是 AI 助手）要修改「{Quoted(inst.FileName ?? "未命名的報表")}」載入資料的方式：");
                text.AppendLine();
                foreach (var w in what) text.AppendLine("  • " + OneLine(w, 200));
                text.AppendLine();
                text.AppendLine("這類變更可以改變每個欄位裡裝的內容 —— 包括把受限欄位的資料放進沒有受限的欄位。");
                text.AppendLine();
                text.AppendLine("這是你剛才請 AI 做的事 → 按「是」。不確定，或你沒有請它做 → 按「否」。");
                text.AppendLine();
                text.AppendLine($"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。");
                text.AppendLine("要連續改很多次：可以在儀表板打開「讓 AI 直接改 Power Query」。");
                var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認這項變更", text.ToString());
                if (answer == HumanConfirm.Answer.Yes) {
                    DataGuard.Audit("USER-CONFIRMED", "使用者確認 Power Query 變更：" + string.Join("；", what), "", 0, inst.FileName);
                    return null;
                }
                DataGuard.Audit("NOT-CONFIRMED", $"Power Query 變更未獲確認（{answer}）：" + string.Join("；", what), "", 0, inst.FileName);
                return Results.Json(new {
                    Error  = "⛔ 這項變更需要使用者本人確認，而這次沒有獲得同意",
                    Reason = HumanConfirm.Explain(answer) + "這項變更沒有執行。",
                    Answer = answer.ToString(),
                    RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer),
                    Hint   = "改寫 Power Query 會改變欄位裡的內容。資料保護啟用時，要使用者在電腦上跳出的確認視窗按「是」才會執行。"
                           + "請先向使用者說明要改什麼、為什麼，再重送。AI 無法代替使用者按下確認。"
                }, statusCode: 403);
            }

            /// <summary>使用者是不是關掉了這份模型的保護。讀不到就當成沒有關：照常詢問。</summary>
            static bool ProtectionIsOff(PbiInstance inst) {
                try {
                    using var server = new Microsoft.AnalysisServices.Tabular.Server();
                    server.Connect($"Data Source=localhost:{inst.Port};");
                    return ProtectionStore.Find(inst, DerivationLoader.FromModel(server.Databases[0].Model)).AllOpen;
                } catch (Exception ex) {
                    Console.WriteLine($"⚠️ 讀不到這份模型的保護狀態，照常詢問：{ex.Message}");
                    return false;
                }
            }

            static async Task<IResult?> GateDataShape(HttpContext ctx, IReadOnlyList<string> what) {
                if (!DataGuard.Enabled || what.Count == 0) return null;
                PbiInstance inst;
                try { inst = ResolveInstance(ctx); }
                catch (OpException ex) { return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message); }
                return await ConfirmDataShapeChange(inst, what);
            }

            // 這個操作會不會動到 Power Query。會的話回傳一句給使用者看的說明（確認視窗用），不會就回 null。
            // 判斷用的一律是「反序列化之後的物件」—— 和實際執行時（DispatchOp）拿到的是同一份。
            // 直接翻 JSON 找欄位的話，重複的鍵（"Kind": "calculated", "kind": "m"）會讓這裡看到的和執行時用到的不一樣：
            // 這裡看到 calculated 而放行，執行時用的卻是 m。
            static string? NoteUpdateM(UpdateMRequest r) => $"覆寫資料表「{Quoted(r.TableName)}」的 Power Query（M 腳本）";
            static string? NoteExpression(ExpressionRequest r) => $"寫入共用查詢／參數「{Quoted(r.Name)}」";
            static string? NoteCreateTable(CreateTableRequest r) =>
                (r.Kind ?? "calculated").ToLower() is "m" or "powerquery" ? $"用 Power Query 新建資料表「{Quoted(r.TableName)}」" : null;
            static string? NoteAddColumn(AddColumnRequest r) => string.IsNullOrWhiteSpace(r.SourceColumn) ? null
                : $"在資料表「{Quoted(r.TableName)}」新增來源資料行「{Quoted(r.ColumnName)}」（對應 Power Query 輸出的「{Quoted(r.SourceColumn)}」）";
            static string? DataShapeNote(string? op, System.Text.Json.JsonElement args) => (op ?? "").ToLower() switch {
                "update-m"          => NoteUpdateM(Args<UpdateMRequest>(args)),
                "upsert-expression" => NoteExpression(Args<ExpressionRequest>(args)),
                "create-table"      => NoteCreateTable(Args<CreateTableRequest>(args)),
                "add-column"        => NoteAddColumn(Args<AddColumnRequest>(args)),
                _ => null
            };

    }
}
