namespace PBIBridgeCSharp {

    partial class Program {

        static void MapSettings(WebApplication app, string projectRoot, string snapshotPath, string packsRoot) {

            // =====================================================================
            // 目前生效的設定（唯讀）：儀表板的「客製」分頁用它說明每一項現在是什麼、要到哪裡改。
            // 回的是服務啟動時讀進來的值，不是設定檔現在的內容 —— 改了檔案還沒重新啟動時，兩者不同。
            // 不含金鑰，也不含任何模型的逐欄設定。刻意沒有對應的寫入端點：設定檔只能由使用者自己改。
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
                    StylePacks     = new { Folder = packsRoot, Styles = styles.Packs, Problems = styles.Problems },
                    AgentsFile     = new { Path = agents, Characters = agentsLength }
                });
            });

        }
    }
}
