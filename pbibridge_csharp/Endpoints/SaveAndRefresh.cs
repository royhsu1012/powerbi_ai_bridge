using System.Diagnostics;
using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapSaveAndRefresh(WebApplication app) {

            // =====================================================================
            // 存檔 / 重新整理
            // =====================================================================

            // 送出 Ctrl+S 給 PBI Desktop，並驗證是否真的存到：哪些檔案變了、預期的內容在不在磁碟上。
            // ⚠️ 會搶走前景視窗焦點，這是 SendKeys 的固有限制。
            app.MapPost("/api/save", async (SaveRequest? req, HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    int  wait       = Math.Clamp(req?.WaitSeconds ?? 30, 1, 180);
                    bool verifyOnly = req?.VerifyOnly == true;
                    var  needles    = (req?.Expect ?? Array.Empty<string>())
                                      .Select(CollapseWhitespace).Where(s => s.Length > 0).Distinct().Take(20).ToArray();
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 💾 " + (verifyOnly
                        ? $"檢查磁碟上的存檔內容（不送 Ctrl+S）：{inst.FileName}"
                        : $"存檔：{inst.FileName}（最多等 {wait} 秒，寫完就回報）..."));

                    var target = inst.FilePath;
                    if (string.IsNullOrEmpty(target))
                        return Results.BadRequest("❌ 服務不知道這份報表的檔案路徑（先開 Power BI 再從裡面選檔案，或是還沒存過的新報表），"
                            + "沒辦法驗證存檔結果，所以沒有送出 Ctrl+S。請使用者自己在 Power BI 按 Ctrl+S；"
                            + "要讓這個功能可以用，請他關掉 Power BI、改用雙擊檔案的方式開啟。");

                    var  scope     = ResolveSaveScope(target);
                    bool canVerify = scope.Problem == null;
                    bool isPbip    = scope.Folders.Count > 0;
                    var  before    = ScanWriteTimes(scope);
                    var  now       = before;
                    var  changed   = new List<(string Path, DateTime Time, string Kind)>();
                    var  found     = new Dictionary<string, string>();                 // 預期文字 → 找到它的檔案
                    var  checkedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                    string Rel(string p) { try { return Path.GetRelativePath(scope.BaseDir, p); } catch { return p; } }

                    var sw = Stopwatch.StartNew();
                    if (!verifyOnly) {
                        string result = await SendCtrlS(inst.PbiPid);

                        if (result == "not_running")
                            return Results.BadRequest("❌ 該 PBI Desktop 行程已結束或沒有可用視窗，無法存檔");
                        if (result == "activate_failed")
                            return Results.BadRequest("❌ 無法將 PBI Desktop 帶到前景，Ctrl+S 未送出。請確認視窗未最小化到系統匣。");

                        // 輪詢到「寫完」為止，而不是固定等幾秒：小檔一兩秒就回來，大檔寫得久也不會被誤判成沒存到。
                        // 「寫完」＝ 有檔案變動，而且連續三次輪詢（1.5 秒）沒有再出現新的變動。
                        // 有給 Expect 時還要等到預期內容出現 —— 檔案變了不代表剛寫的東西進去了。
                        int stable = 0;
                        (int Count, DateTime Latest) lastSig = (-1, DateTime.MinValue);
                        while (canVerify && sw.Elapsed < TimeSpan.FromSeconds(wait)) {
                            await Task.Delay(500);
                            now     = ScanWriteTimes(scope);
                            changed = DiffWriteTimes(before, now);
                            if (changed.Count == 0) continue;

                            var sig = (changed.Count, changed.Max(c => c.Time));
                            stable  = sig == lastSig ? stable + 1 : 0;
                            lastSig = sig;
                            if (stable < 3) continue;
                            // 寫完了。預期內容可能在這次沒被改寫的檔案裡（先前就存過），所以找的是整個範圍。
                            if (needles.Length > 0 && isPbip) FindExpected(now.Keys, now, needles, found, checkedAt);
                            if (found.Count >= needles.Length || !isPbip) break;
                        }
                    }
                    sw.Stop();

                    // 逾時或只檢查不存檔：預期內容還沒找齊的話，把整個範圍找一遍
                    if (needles.Length > 0 && isPbip && found.Count < needles.Length)
                        FindExpected(now.Keys, now, needles, found, checkedAt);

                    bool  fileChanged = canVerify && changed.Count > 0;
                    bool? expectFound = needles.Length == 0 || !isPbip ? null : found.Count >= needles.Length;
                    var   missing     = needles.Where(n => !found.ContainsKey(n)).ToList();

                    string msg; bool good;
                    if (!canVerify) {
                        msg  = (verifyOnly ? "無法檢查：" : "Ctrl+S 已送出，但無法驗證是否存檔成功：") + scope.Problem;
                        good = false;
                    } else if (verifyOnly) {
                        msg  = expectFound == true  ? "預期內容已在磁碟上"
                             : expectFound == false ? $"磁碟上找不到 {missing.Count} 段預期內容 —— 還沒存到"
                             : "只回報目前的檔案時間（沒有給 Expect，或目標是 PBIX）";
                        good = expectFound != false;
                    } else if (fileChanged && expectFound == false) {
                        msg  = $"檔案有變動（{changed.Count} 個），但找不到 {missing.Count} 段預期內容 —— "
                             + "存下去的可能是舊狀態：Power BI 還沒同步到剛才的寫入。等幾秒後最多再存一次";
                        good = false;
                    } else if (fileChanged) {
                        msg  = $"存檔成功（{changed.Count} 個檔案有變動" + (expectFound == true ? "，預期內容已在磁碟上）" : "）");
                        good = true;
                    } else if (expectFound == true) {
                        msg  = "檔案沒有變動，但預期內容已經在磁碟上 —— 先前就存過了";
                        good = true;
                    } else {
                        msg  = $"Ctrl+S 已送出，但 {wait} 秒內檔案沒有變動 —— 可能本來就沒有待存變更、按鍵沒送達，或大檔還在寫";
                        good = false;
                    }
                    if (needles.Length > 0 && !isPbip && canVerify)
                        msg += "（PBIX 是二進位檔，無法檢查內容）";
                    Console.WriteLine((good ? "✅ " : "⚠️ ") + msg);

                    return Results.Ok(new {
                        message               = msg,
                        FileChanged           = fileChanged,
                        ChangedCount          = changed.Count,
                        // 檔名是結構資訊（資料表名、頁面與視覺的代號），不含內容
                        ChangedFiles          = changed.OrderByDescending(c => c.Time).Take(30)
                                                       .Select(c => (c.Kind == "更新" ? "" : $"({c.Kind}) ") + Rel(c.Path)).ToList(),
                        ExpectFound           = expectFound,
                        Expect                = needles.Select(n => new {
                                                    Text  = n,
                                                    // PBIX 是二進位檔，檢查不了內容：寫 null，不能寫成「沒找到」
                                                    Found = isPbip && canVerify ? found.ContainsKey(n) : (bool?)null,
                                                    File  = found.TryGetValue(n, out var f) ? Rel(f) : null
                                                }).ToList(),
                        TargetFile            = target,
                        VerifyOnly            = verifyOnly,
                        VerificationAvailable = canVerify,
                        VerificationProblem   = scope.Problem,
                        BeforeUtc             = before.Count > 0 ? before.Values.Max() : (DateTime?)null,
                        AfterUtc              = now.Count > 0 ? now.Values.Max() : (DateTime?)null,
                        WaitedSeconds         = Math.Round(sw.Elapsed.TotalSeconds, 1)
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 存檔失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 重新整理資料。回應在重新整理「做完之後」才送出 —— SaveChanges 會等引擎跑完。
            app.MapPost("/api/refresh", (RefreshRequest? req, HttpContext ctx) => {
                var rt = (req?.RefreshType ?? "full").ToLower() switch {
                    "full"        => RefreshType.Full,
                    "calculate"   => RefreshType.Calculate,
                    "dataonly"    => RefreshType.DataOnly,
                    "automatic"   => RefreshType.Automatic,
                    "add"         => RefreshType.Add,
                    "clearvalues" => RefreshType.ClearValues,
                    "defragment"  => RefreshType.Defragment,
                    _             => RefreshType.Full
                };
                string label = string.IsNullOrWhiteSpace(req?.TableName)
                    ? $"重新整理整個模型（{rt}）"
                    : $"重新整理表格 '{req!.TableName}'（{rt}）";

                return RunModel(ctx, label, (model, _) => {
                    if (string.IsNullOrWhiteSpace(req?.TableName)) {
                        model.RequestRefresh(rt);
                    } else {
                        var t = FindTable(model, req!.TableName);
                        t.RequestRefresh(rt);
                    }
                    return new { message = label + " 已排入" };   // 失敗時不會走到 afterSave，也不會回傳這個
                }, save: true,
                // 以前在 SaveChanges 之前就把回應寫成「已排入」，但呼叫端收到回應時其實已經跑完了 ——
                // 讀到「已排入」的人會以為還在跑，去等或重送一次。
                afterSave: (_, ms) => new { message = label + " 已完成", ElapsedMs = ms });
            });

        }
    }
}
