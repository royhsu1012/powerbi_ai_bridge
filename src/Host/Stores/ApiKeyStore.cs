namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// API 金鑰：服務第一次啟動時自己產生，存在 %LOCALAPPDATA%\PBI_AI_Bridge\api-key.txt。
        ///
        /// 以前放在專案資料夾的 appsettings.json 裡，問題是那個資料夾會被複製、壓縮、分享 ——
        /// 金鑰跟著出去（bin\ 裡還有一份建置時複製的副本）。搬出來之後：
        ///   · 專案資料夾裡沒有任何機密，appsettings.json 可以放心打開、放心分享
        ///   · 使用者資料夾只有這個 Windows 帳號讀得到，正好是金鑰要擋的對象（別的帳號、別的網站）
        ///
        /// 金鑰不是用來防 AI 的 —— AI 的工具本來就要用它呼叫 API。防 AI 的是確認視窗（見 HumanConfirm）。
        ///
        /// 舊版留在 appsettings.json 裡的金鑰**不沿用**：它在專案資料夾裡待過，可能已經跟著資料夾出去了。
        /// 新版第一次啟動就換一把，舊的那把從此無效。代價是「換成代號」的代號會全部換一批（代號由金鑰衍生）。
        /// </summary>
        static class ApiKeyStore {
            static string InFolder(string name) => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PBI_AI_Bridge", name);
            public static string FilePath => InFolder("api-key.txt");

            /// <summary>
            /// MCP 入口的連線權杖，和 API 金鑰分開：它會交給 AI 工具保管，所以只開得了 /mcp，開不了 /api，
            /// 換掉它也不影響「換成代號」的代號。刪掉檔案再重啟服務就會換一把。
            /// </summary>
            public static string LoadOrCreateMcpToken() => LoadOrCreate(InFolder("mcp-token.txt"), "MCP 連線權杖檔", out _);

            static bool LooksValid(string k) => k.Length >= 32 && k.Length <= 128 && k.All(char.IsAsciiLetterOrDigit);

            /// <summary>讀出金鑰；沒有（或內容不像金鑰）就產生一把新的。created＝這次是不是新產生的。</summary>
            public static string LoadOrCreate(out bool created) => LoadOrCreate(FilePath, "API 金鑰檔", out created);

            static string LoadOrCreate(string path, string what, out bool created) {
                created = false;
                try {
                    if (File.Exists(path)) {
                        string existing = File.ReadAllText(path).Trim();
                        if (LooksValid(existing)) return existing;
                    }
                } catch (IOException) { /* 讀不到就往下重新產生；寫不進去的話下面會講清楚 */ }
                  catch (UnauthorizedAccessException) { }

                try {
                    string key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    // 先寫到旁邊再換過去：寫到一半斷掉不會留下半把金鑰
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, key, new System.Text.UTF8Encoding(false));
                    File.Move(tmp, path, overwrite: true);
                    created = true;
                    return key;
                } catch (Exception ex) {
                    throw new Exception($"❌ 無法建立{what}（{path}）：{ex.Message}");
                }
            }
        }

    }
}
