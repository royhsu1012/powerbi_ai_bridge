using System.Text.RegularExpressions;
using static PBIBridgeCSharp.QueryRunner;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapQuery(WebApplication app) {

            // =====================================================================
            // 查詢
            // =====================================================================

            // 拿掉 DAX 的註解（// …、-- …、/* … */）。字串、'引號名稱'、[中括號名稱] 裡面的不動。
            static string StripDaxComments(string s) {
                var sb = new System.Text.StringBuilder(s.Length);
                for (int i = 0; i < s.Length; ) {
                    char c = s[i];
                    if (c == '"' || c == '\'' || c == '[') {
                        char close = c == '[' ? ']' : c;
                        int j = i + 1;
                        while (j < s.Length) {
                            if (s[j] == close) { if (j + 1 < s.Length && s[j + 1] == close) { j += 2; continue; } break; }
                            j++;
                        }
                        j = Math.Min(j + 1, s.Length);
                        sb.Append(s, i, j - i);
                        i = j;
                        continue;
                    }
                    bool next(char x) => i + 1 < s.Length && s[i + 1] == x;
                    if (c == '/' && next('*')) { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; sb.Append(' '); continue; }
                    if ((c == '/' && next('/')) || (c == '-' && next('-'))) { int e = s.IndexOfAny(new[] { '\r', '\n' }, i); i = e < 0 ? s.Length : e; sb.Append(' '); continue; }
                    sb.Append(c);
                    i++;
                }
                return sb.ToString();
            }

            static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + " …（後面還有）";
            static string FirstSentence(string? s, int max) {
                s ??= "";
                int dot = s.IndexOf('。');
                return Shorten(dot > 0 ? s.Substring(0, dot + 1) : s, max);
            }

            // 唯讀 DAX 查詢（驗算量值結果用）
            app.MapPost("/api/query", async (DaxQueryRequest req, HttpContext ctx) => {
                if (string.IsNullOrWhiteSpace(req.Query)) return Results.BadRequest("❌ Query 不可為空");
                // ✅ 唯讀防護：只接受 DAX 查詢語法，擋掉 XMLA 命令等會變更模型的內容
                var head = StripLeadingComments(req.Query);
                if (!head.StartsWith("EVALUATE", StringComparison.OrdinalIgnoreCase) &&
                    !head.StartsWith("DEFINE",   StringComparison.OrdinalIgnoreCase)) {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ 非唯讀查詢被擋下");
                    return Results.BadRequest("❌ 只接受唯讀查詢：必須以 EVALUATE 或 DEFINE 開頭");
                }

                var outcome = new GuardOutcome();
                var result  = RunAdomd(ctx, req.Query, req.MaxRows, req.TimeoutSeconds, "執行 DAX 查詢", isDax: true, outcome: outcome);
                // 沒被擋，或呼叫端沒有要求詢問使用者 → 就是這個結果
                if (outcome.Verdict == null || req.AskUser != true) return result;
                // 不是每一種擋法都能請使用者放行（見 RunAdomd 的 Blocked）
                if (!outcome.CanAskUser) return result;

                // ── 請使用者決定要不要放行這一句 ──────────────────────────────
                // 以前是把一組代碼印在主控台，由使用者抄給 AI。代碼可以被轉手：貼出去的那一刻，
                // 同意的就不是他親眼看到的那件事，而且他得先在黑窗裡找到那行字。
                // 確認視窗的內容由伺服器決定（原因、受限欄位、列數、查詢），按鈕只有坐在電腦前的人按得到。
                int rows = Math.Clamp(req.MaxRows ?? DataGuard.MaxDetailRows, 1, MaxApprovedRows);

                // 使用者同意的必須是他看得到的：受限欄位要全部列得出來，查詢要整句放得進視窗。
                // 註解先拿掉 —— 不然開頭塞一段安撫人的說明，真正的查詢就被擠到看不見的地方去了。
                const int MaxDialogMentions = 12, MaxDialogQueryChars = 700;
                string shownQuery = OneLine(StripDaxComments(req.Query), int.MaxValue);
                if (outcome.Mentioned.Count > MaxDialogMentions || shownQuery.Length > MaxDialogQueryChars) {
                    string why = outcome.Mentioned.Count > MaxDialogMentions
                        ? $"這句查詢（含它用到的量值）碰到 {outcome.Mentioned.Count} 個受限欄位，確認視窗列不完（上限 {MaxDialogMentions} 個）。"
                        : $"這句查詢有 {shownQuery.Length} 個字，確認視窗放不下整句（上限 {MaxDialogQueryChars} 個字）。";
                    DataGuard.Audit("NOT-ASKED", why, req.Query, 0, outcome.File);
                    return Results.Json(new {
                        Error   = "⛔ 這句查詢沒辦法請使用者放行",
                        Reason  = why + "使用者同意的必須是他看得到的全部內容。",
                        Blocked = outcome.Reason, Verdict = outcome.Verdict, CanAskUser = false,
                        Hint    = "把查詢拆小、只留真正需要的欄位，再重新詢問。"
                    }, statusCode: 403);
                }
                // 最嚴的排前面
                var mentions = outcome.Mentioned
                    .OrderBy(m => m.EndsWith("（只能計數）") ? 0 : m.EndsWith("（換成代號）") ? 1 : 2).ToList();

                var text = new System.Text.StringBuilder();
                text.AppendLine("AI 想執行一句被資料保護擋下的查詢。要放行這一次嗎？");
                text.AppendLine();
                text.AppendLine($"報表：{OneLine(outcome.File ?? "未命名的報表", 80)}");
                text.AppendLine("被擋的原因：" + FirstSentence(OneLine(outcome.Reason, 600), 160));
                if (mentions.Count > 0) {
                    text.AppendLine();
                    text.AppendLine("查詢裡提到的受限欄位：");
                    foreach (var m in mentions) text.AppendLine("  • " + OneLine(m, 120));
                }
                text.AppendLine();
                text.AppendLine($"按「是」之後，這一句的結果（最多 {rows} 列，每格最多 {MaxApprovedCellChars} 個字）會原樣交給 AI —— 不遮蔽、不換成代號，");
                text.AppendLine("內容會離開這台電腦。只放行這一句、這一次；保護設定不會改變。");
                text.AppendLine();
                text.AppendLine("查詢內容：");
                text.AppendLine("  " + shownQuery);
                text.AppendLine();
                text.AppendLine("是你請 AI 查這個，而且你願意讓它看到這些內容 → 按「是」。");
                text.AppendLine("不確定、看不懂，或你沒有請它查 → 按「否」。");
                text.AppendLine();
                text.AppendLine($"AI 請你按「是」不算理由。{HumanConfirm.TimeoutSeconds} 秒沒有回答會當成「否」。");

                var answer = await HumanConfirm.AskAsync("PBI AI Bridge — 請確認要放行這一句查詢", text.ToString());
                if (answer != HumanConfirm.Answer.Yes) {
                    DataGuard.Audit("NOT-CONFIRMED", $"單次放行未獲確認（{answer}）：{outcome.Reason}", req.Query, 0, outcome.File);
                    return Results.Json(new {
                        Error  = "⛔ 使用者沒有同意放行這一句查詢",
                        Reason = HumanConfirm.Explain(answer) + "查詢沒有執行。",
                        Answer = answer.ToString(),
                        RetryAfterSeconds = HumanConfirm.RetryAfterSeconds(answer),
                        Blocked = outcome.Reason,
                        Hint   = "不要為了過關改寫查詢，也不要連續重送。改用彙總寫法；或向使用者說明你需要什麼、為什麼，等他回覆。"
                    }, statusCode: 403);
                }
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 🔓 使用者在確認視窗同意放行這一句查詢（最多 {rows} 列）");
                DataGuard.Audit("USER-OVERRIDE", $"使用者在確認視窗同意放行（最多 {rows} 列）：{outcome.Reason}", req.Query, 0, outcome.File);
                return RunAdomd(ctx, req.Query, rows, req.TimeoutSeconds, "執行 DAX 查詢（使用者已同意放行）", isDax: true,
                                approvedRows: rows, approvedFingerprint: outcome.Fingerprint);
            });

            // DMV 查詢：$SYSTEM 系統檢視（中繼資料、VertiPaq 儲存統計、記憶體佔用）。資料保護啟用時是白名單制
            // 這些檢視只含中繼資料與統計，不會回傳事實資料列
            app.MapPost("/api/dmv", (DmvQueryRequest req, HttpContext ctx) => {
                if (string.IsNullOrWhiteSpace(req.Query)) return Results.BadRequest("❌ Query 不可為空");
                var head = StripLeadingComments(req.Query);
                if (!Regex.IsMatch(head, @"^SELECT\b[\s\S]*\bFROM\s+\$SYSTEM\.[A-Za-z0-9_]+",
                                   RegexOptions.IgnoreCase)) {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ 非 $SYSTEM DMV 查詢被擋下");
                    return Results.BadRequest("❌ 只接受 $SYSTEM DMV 查詢，格式須為：SELECT ... FROM $SYSTEM.<檢視名稱>");
                }

                // 資料保護啟用時用「白名單」：只開放模型的中繼資料與儲存統計。
                //
                // 以前是黑名單，只擋會回傳 M／運算式原文的三個檢視。但 $SYSTEM 底下還有會回傳「資料內容」的檢視：
                // MDSCHEMA_MEMBERS 會列出每個欄位的每一個相異值；DISCOVER_SESSIONS / DISCOVER_COMMANDS 帶著別的連線
                // （包括 Power BI 自己的視覺）剛執行過的查詢文字，裡面有篩選用的真實值；TMSCHEMA_DATA_SOURCES 是連線字串。
                // 欄位層級的管制對它們無效 —— 那些內容躲在 MEMBER_CAPTION、COMMAND_TEXT 這種無害的欄名底下。
                // 會回傳內容的檢視列不完，所以反過來只列確定安全的。
                if (DataGuard.Enabled) {
                    DmvGuard.CheckDmv(head, req.Query, out bool plain, out var refused);
                    if (!plain) {
                        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⛔ 資料保護攔截：DMV 查詢的寫法認不出來");
                        DataGuard.Audit("BLOCKED-DMV", "寫法不是單一來源的 SELECT … FROM $SYSTEM.<檢視>", req.Query, 0, null);
                        return Results.Json(new {
                            Error  = "⛔ 已被資料保護機制攔截（DMV 查詢）",
                            Reason = "資料保護啟用時，DMV 查詢只接受這一種寫法：SELECT <欄位或 *> FROM $SYSTEM.<檢視名稱> [WHERE … | ORDER BY …]，"
                                   + "一句只能查一個檢視，檢視名稱不加中括號，不能有子查詢或註解。",
                            Allowed = DmvGuard.AllowedDmvViews.OrderBy(v => v).ToList()
                        }, statusCode: 403);
                    }
                    if (refused.Count > 0) {
                        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⛔ 資料保護攔截：DMV 檢視 {string.Join(", ", refused)} 不在允許清單內");
                        DataGuard.Audit("BLOCKED-DMV", "檢視不在允許清單內：" + string.Join(", ", refused), req.Query, 0, null);
                        return Results.Json(new {
                            Error  = "⛔ 已被資料保護機制攔截（DMV 檢視）",
                            Reason = $"$SYSTEM.{refused[0]} 不在允許清單內。資料保護啟用時只開放模型的中繼資料與儲存統計 —— "
                                   + "有些系統檢視會回傳欄位的實際內容、M 腳本或別的連線執行過的查詢文字。",
                            Allowed = DmvGuard.AllowedDmvViews.OrderBy(v => v).ToList(),
                            Hint   = "要看模型結構請用 /api/schema、/api/validate；"
                                   + "要看單張表的 M 請用 Get-PbiMQuery（預設只存檔不回傳內容）。"
                        }, statusCode: 403);
                    }
                }
                return RunAdomd(ctx, req.Query, req.MaxRows, req.TimeoutSeconds, "執行 DMV 查詢");
            });

        }
    }
}
