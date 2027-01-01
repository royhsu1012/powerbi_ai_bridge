using System.Diagnostics;
using static PBIBridgeCSharp.InstanceDiscovery;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 主程式
        // =====================================================================

        /// <summary>
        /// 從執行檔位置往上找專案根 —— 判斷依據是「這一層底下有 src\Host 資料夾」。
        /// 用途是讓快照落在專案根，而不是 bin\Release\net10.0（那裡會被 dotnet clean 清掉）。
        /// 找不到就回 null，呼叫端自行退回 BaseDirectory。
        /// </summary>
        static string? FindProjectRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent) {
                if (Directory.Exists(Path.Combine(dir.FullName, "src", "Host")))
                    return dir.FullName;
            }
            return null;
        }

        static void Main(string[] args) {
            // emoji 只有在「UTF-8 + Windows Terminal」才畫得出來：cp950（繁中 Windows 預設）會印成 "??"，
            // 傳統主控台就算是 UTF-8 也只畫得出方框。啟動檔為了讀 UTF-8 的畫面文字會把視窗切成 65001、
            // 而且不切回來（切碼頁會讓 Windows Terminal 清掉整個畫面），所以光看碼頁不夠 ——
            // 沒有 WT_SESSION 就改印文字標記（雙擊開的視窗不一定有這個變數，那時也是文字標記，和以前一樣）
            var consoleCodePage = Console.OutputEncoding.CodePage;
            bool emojiOk = consoleCodePage == 65001
                        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION"));
            if (!emojiOk)
                Console.SetOut(TextWriter.Synchronized(new ConsoleSymbolWriter(Console.Out, consoleCodePage)));

            // ✅ 強制將工作目錄設為 DLL 所在位置，防止捷徑啟動時找不到 appsettings.json
            System.IO.Directory.SetCurrentDirectory(System.AppContext.BaseDirectory);

            Console.WriteLine("======================================");
            Console.WriteLine("PBI AI Bridge - 服務啟動中...");
            Console.WriteLine("======================================");

            var builder = WebApplication.CreateBuilder(args);

            // ASP.NET 預設把每個請求都印成 info，會淹沒資料保護的警告 —— 只留警告以上
            builder.Logging.SetMinimumLevel(LogLevel.Warning);

            // 設定只來自 appsettings.json（資料保護的通用規則等）。金鑰不在裡面 —— 見 ApiKeyStore
            builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
            var config          = builder.Configuration;
            var apiKey          = ApiKeyStore.LoadOrCreate(out bool apiKeyCreated);
            // 舊版的設定檔裡還留著一把金鑰（範本的佔位字串不算）。它已經不被接受，提醒使用者可以刪掉
            var legacyKey       = config["Security:ApiKey"];
            bool legacyKeyLeft  = !string.IsNullOrWhiteSpace(legacyKey) && !legacyKey!.StartsWith("__");

            // ⚠️ 這裡刻意不再有「目標 PBIP 檔案」的設定。
            //    這是通用工具，使用者會頻繁切換不同的 PBIX/PBIP —— 寫死一個路徑只會過期。
            //    所有路徑都從執行中的 PBIDesktop 行程推導（見 DiscoverInstances）。

            // 快照資料夾。留空是常態（複製給別人時 template 就是留空）——
            // 此時落在專案根的 my-data\snapshots\，不是 AppContext.BaseDirectory。
            // 後者是 bin\Release\net10.0，dotnet clean 或手動刪 bin 會把所有退路一起清掉。
            // 設定裡若給相對路徑，也一律相對專案根解析，理由相同。
            var projectRoot  = FindProjectRoot() ?? AppContext.BaseDirectory;
            var snapshotPath = config["PowerBI:SnapshotPath"];
            snapshotPath = string.IsNullOrWhiteSpace(snapshotPath)
                ? Path.Combine(projectRoot, "my-data", "snapshots")
                : Path.GetFullPath(snapshotPath, projectRoot);
            Directory.CreateDirectory(snapshotPath);

            // ── 資料保護：欄位層級管制 ────────────────────────────────────────
            // 沒設定就預設關閉 —— 但關閉狀態會在開機訊息裡明講，不會靜悄悄地沒防護。
            DataGuard.Enabled          = config.GetValue<bool?>("DataProtection:Enabled") ?? false;
            DataGuard.DenyColumns      = config.GetSection("DataProtection:DenyColumns").Get<string[]>()
                                         ?? Array.Empty<string>();
            DataGuard.MoneyColumns     = config.GetSection("DataProtection:AggregateOnlyColumns").Get<string[]>()
                                         ?? Array.Empty<string>();
            DataGuard.MaxRowsWithMoney = config.GetValue<int?>("DataProtection:MaxRowsWithMoney") ?? 100;
            DataGuard.AllowColumns     = config.GetSection("DataProtection:AllowColumns").Get<string[]>()
                                         ?? Array.Empty<string>();
            DataGuard.MaxDetailRows    = config.GetValue<int?>("DataProtection:MaxDetailRows")    ?? 50;
            DataGuard.MaxAggregateRows = config.GetValue<int?>("DataProtection:MaxAggregateRows") ?? 300;
            DataGuard.InitPseudonymKey(apiKey);

            var auditDir = Path.Combine(projectRoot, "my-data", "audit");
            // 風格文件：一個資料夾一份，每次請求現讀（見 StylePacks）
            var packsRoot = Path.Combine(projectRoot, "packs");
            Directory.CreateDirectory(auditDir);
            DataGuard.AuditPath = Path.Combine(auditDir, $"query-audit-{DateTime.Now:yyyyMM}.tsv");

            var allowedOrigins  = config.GetSection("Security:AllowedOrigins").Get<string[]>()
                                  ?? new[] { "http://localhost:5500", "http://127.0.0.1:5500" };
            // "null" 是舊版用 file:// 開儀表板時需要的來源。儀表板現在由本服務提供（同源），用不到了；
            // 留著反而等於允許任何網站的沙箱 iframe（來源同樣是 "null"）呼叫本服務 —— 舊設定檔裡有也一律剔除。
            allowedOrigins = allowedOrigins
                .Where(o => !string.Equals(o, "null", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            // 金鑰本身不印出來（連開頭幾碼也不印）：這個視窗常出現在截圖與分享畫面裡
            Console.WriteLine(apiKeyCreated
                ? "🔐 已產生這台電腦專用的 API 金鑰 —— 存在你的使用者資料夾，不在工具資料夾裡。儀表板與 AI 工具會自己讀"
                : "🔐 API 金鑰已載入（存在你的使用者資料夾，不在工具資料夾裡）");
            Console.WriteLine($"   位置：{ApiKeyStore.FilePath}");
            if (legacyKeyLeft)
                Console.WriteLine("   appsettings.json 裡還留著舊版的 Security.ApiKey —— 那一把已經失效、不再使用，可以把那一行刪掉");
            Console.WriteLine($"💾 快照資料夾: {snapshotPath}");
            if (DataGuard.Enabled) {
                Console.WriteLine($"🛡️ 資料保護啟用 — 通用規則（依欄名樣式）：只能計數 {DataGuard.DenyColumns.Length} 條、"
                                + $"只能彙總 {DataGuard.MoneyColumns.Length} 條、開放 {DataGuard.AllowColumns.Length} 條");
                Console.WriteLine("   逐欄設定：儀表板的「資料保護」分頁（每個模型各一份；放寬時會跳出確認視窗）");
                Console.WriteLine($"   回傳列數上限：逐列明細 {DataGuard.MaxDetailRows} 列、"
                                + $"彙總結果 {DataGuard.MaxAggregateRows} 列、"
                                + $"金額分組 {DataGuard.MaxRowsWithMoney} 列"
                                + "（伺服器強制，呼叫端只能更低）");
                Console.WriteLine($"📋 查詢稽核記錄: {DataGuard.AuditPath}");
            } else {
                Console.WriteLine("⚠️ 資料保護「未啟用」 — 查詢可取出任何欄位內容。"
                                + "若非本意，請檢查 appsettings.json 的 DataProtection:Enabled");
            }

            // 開機時列出偵測到的實例，讓使用者一眼看到「這台現在有哪些 PBI 可以操作」
            try {
                var found = DiscoverInstances();
                if (found.Count == 0) {
                    Console.WriteLine("📂 目前沒有偵測到執行中的 Power BI Desktop（開啟檔案後即可使用，不需重啟本服務）");
                } else {
                    Console.WriteLine($"📂 偵測到 {found.Count} 個 Power BI 實例：");
                    foreach (var i in found)
                        Console.WriteLine($"     · Port {i.Port}  {i.FileName ?? "(未開啟檔案)"}  [{i.Kind}]");
                    if (found.Count > 1)
                        Console.WriteLine("   ⚠️ 有多個實例 —— 請用 X-PBI-Target 標頭指定目標，否則所有請求（包含讀取）都會被拒絕");
                }
            } catch (Exception ex) {
                Console.WriteLine($"⚠️ 實例探索失敗: {ex.Message}");
            }

            // CORS 限制為白名單
            builder.Services.AddCors(options => {
                options.AddDefaultPolicy(policy => {
                    policy.WithOrigins(allowedOrigins)
                          .AllowAnyHeader()
                          .AllowAnyMethod();
                });
            });

            // 在 localhost 5500 啟動
            builder.WebHost.UseUrls("http://localhost:5500");

            var app = builder.Build();
            app.UseCors();

            // 只接受以 localhost / 127.0.0.1 呼叫。擋 DNS rebinding：惡意網站把自己的網域解析到
            // 127.0.0.1 之後，瀏覽器會把它當成同源 —— 沒有這道檢查，它就讀得到帶金鑰的儀表板頁面。
            app.Use(async (context, next) => {
                var host = context.Request.Host.Host;
                bool isLocal = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                            || host == "127.0.0.1" || host == "[::1]" || host == "::1";
                if (!isLocal) {
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsync("❌ 400 只接受以 localhost 連線");
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ 拒絕非 localhost 的連線（Host: {host}）");
                    return;
                }
                await next();
            });

            // API Key 驗證（所有 /api/* 都需帶 X-API-Key Header）
            app.Use(async (context, next) => {
                // 放行非 API 路徑（/ping、儀表板頁面）與瀏覽器的 CORS 預檢請求 (OPTIONS 不帶自訂標頭)
                if (!context.Request.Path.StartsWithSegments("/api") || context.Request.Method == "OPTIONS") {
                    await next();
                    return;
                }
                if (!context.Request.Headers.TryGetValue("X-API-Key", out var key) || key != apiKey) {
                    context.Response.StatusCode = 401;
                    context.Response.ContentType = "text/plain; charset=utf-8";
                    await context.Response.WriteAsync("❌ 401 Unauthorized：沒有帶 X-API-Key，或金鑰不對。"
                        + "金鑰由服務產生、存在這台電腦的使用者資料夾：tools\\PBI-Bridge.ps1 會自己讀，儀表板請按 F5 重新整理。");
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ 未授權存取被攔截！");
                    return;
                }
                await next();
            });
            app.MapGet("/ping", () => "pong");

            // ── 網頁儀表板：由本服務提供，並把金鑰帶進頁面 ─────────────────────────
            // 以前用 file:// 直接開 HTML，只能叫使用者手動貼金鑰。改由服務提供後：
            //   · 頁面與 API 同源，使用者不需要知道金鑰的存在
            //   · 其他網站讀不到這個頁面：CORS 白名單不含它們，也不再允許 "null" 來源
            //   · DNS rebinding 由上方的 Host 檢查擋下
            // 同一個 Windows 帳號下的本機程式本來就能直接讀金鑰檔或連 msmdsrv，金鑰從來擋不住它們，
            // 所以把金鑰放進「只有本機拿得到」的頁面，不會降低安全性。
            // 每次請求都重新讀檔：改 HTML 不必重新編譯。
            IResult ServePage(HttpContext ctx, string fileName, bool injectKey) {
                var path = Path.Combine(projectRoot, "src", "Console", fileName);
                if (!File.Exists(path)) return Results.NotFound($"找不到 {fileName}（應位於 {Path.GetDirectoryName(path)}）");
                var html = File.ReadAllText(path, System.Text.Encoding.UTF8);
                if (injectKey) {
                    var script = $"<script>window.PBI_API_KEY = {System.Text.Json.JsonSerializer.Serialize(apiKey)};</script>";
                    html = html.Replace("</head>", script + "</head>");
                    ctx.Response.Headers.CacheControl = "no-store";
                }
                return Results.Content(html, "text/html; charset=utf-8");
            }
            app.MapGet("/", (HttpContext ctx) => ServePage(ctx, "PowerBI_Visualizer.html", injectKey: true));
            app.MapGet("/PowerBI_Visualizer.html", (HttpContext ctx) => ServePage(ctx, "PowerBI_Visualizer.html", injectKey: true));
            app.MapGet("/API_Documentation.html", () => Results.Redirect("/#api"));     // 舊網址：API 文件已經併進儀表板

            MapRead(app);
            MapProtection(app);
            MapAllOpen(app);
            MapConfirmPause(app);
            MapQuery(app);
            MapReportStyle(app, packsRoot);
            MapSaveAndRefresh(app);
            MapSnapshots(app, snapshotPath);
            MapSettings(app, projectRoot, snapshotPath, packsRoot);
            MapCatalog(app, projectRoot);
            MapWrites(app);
            MapBatch(app);
            MapDesktop(app);
            MapMcp(app, apiKey, ApiKeyStore.LoadOrCreateMcpToken(), allowedOrigins);

            Console.WriteLine("✅ 伺服器已在背景運行 (等待網頁於 Port 5500 呼叫)！");
            // 服務真的開始接受連線後才開瀏覽器 —— 由啟動檔先開的話，頁面會比服務早到而顯示連線失敗。
            // 開的是網址（交給預設瀏覽器），不是執行檔。
            const string dashboardUrl = "http://localhost:5500/";
            app.Lifetime.ApplicationStarted.Register(() => {
                Console.WriteLine($"🌐 網頁儀表板：{dashboardUrl}");
                try { Process.Start(new ProcessStartInfo(dashboardUrl) { UseShellExecute = true }); }
                catch (Exception ex) { Console.WriteLine($"⚠️ 無法自動開啟瀏覽器（{ex.Message}），請手動開啟上面的網址"); }
            });

            app.Run();
        }
    }
}
