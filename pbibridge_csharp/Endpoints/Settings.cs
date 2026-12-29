namespace PBIBridgeCSharp {

    partial class Program {

        static void MapSettings(WebApplication app, string projectRoot, string snapshotPath, string packsRoot) {

            // =====================================================================
            // 目前生效的設定（唯讀）：儀表板的「客製」分頁用它說明每一項現在是什麼、要到哪裡改。
            // 回的是服務啟動時讀進來的值，不是設定檔現在的內容 —— 改了檔案還沒重新啟動時，兩者不同。
            // 不含金鑰，也不含任何模型的逐欄設定。設定檔刻意沒有對應的寫入端點，只能由使用者自己改。
            // 風格文件是例外：每次請求現讀，所以新增一份之後不用重新啟動就看得到。
            // =====================================================================
            app.MapGet("/api/settings", () => {
                string agents = Path.Combine(projectRoot, "AGENTS.md");
                var styles = StylePacks.Scan(packsRoot);
                int? agentsLength = null;
                try { if (File.Exists(agents)) agentsLength = File.ReadAllText(agents).Length; } catch { }
                return Results.Ok(new {
                    SettingsFile   = Path.Combine(projectRoot, "pbibridge_csharp", "appsettings.json"),
                    DataProtection = new {
                        Enabled              = DataGuard.Enabled,
                        DenyColumns          = DataGuard.DenyColumns,
                        AggregateOnlyColumns = DataGuard.MoneyColumns,
                        AllowColumns         = DataGuard.AllowColumns,
                        MaxDetailRows        = DataGuard.MaxDetailRows,
                        MaxAggregateRows     = DataGuard.MaxAggregateRows,
                        MaxRowsWithMoney     = DataGuard.MaxRowsWithMoney
                    },
                    SnapshotPath   = snapshotPath,
                    AutoSnapshot   = new { AutoSnapshotStore.Enabled, AutoSnapshot.Minutes, AutoSnapshot.Keep },
                    StylePacks     = new { Folder = packsRoot, Styles = styles.Packs, Problems = styles.Problems },
                    AgentsFile     = new { Path = agents, Characters = agentsLength }
                });
            });

            // 「寫入之前自動留快照」的開關。開啟誰送都可以；關掉等於少一張安全網，只收儀表板送的。
            app.MapPost("/api/settings/auto-snapshot", (AutoSnapshotRequest req, HttpContext ctx) => {
                if (req.Enabled is not bool enabled) return Results.BadRequest("❌ 要給 Enabled：true 開啟、false 關閉");
                if (!enabled && !DashboardRequest.IsFromDashboard(ctx, out var why))
                    return Results.Json(new {
                        Error = "⛔ 自動快照只能由使用者在儀表板上關閉", Reason = $"這個請求不是從儀表板送出的（{why}）。"
                    }, statusCode: 403);
                try { AutoSnapshotStore.Set(enabled); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    return Results.Problem(detail: "設定沒有存成功：" + ex.Message, statusCode: 500);
                }
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 📸 自動快照已{(enabled ? "開啟" : "關閉")}");
                return Results.Ok(new { message = $"自動快照已{(enabled ? "開啟" : "關閉")}", Enabled = enabled });
            });

        }
    }
}
