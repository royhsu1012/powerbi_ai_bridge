namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 報表風格：AI 做頁面與視覺時照哪一份風格文件。每份報表各一個，使用者在儀表板的「客製」分頁切換。
        ///   default ＝ 照原報表（沿用報表既有頁面的寫法）；其他 ＝ 一份風格文件的 id（見 StylePacks）。
        /// 這裡只記使用者選了什麼，不檢查那一份風格文件還在不在：檔案暫時不見時設定要留著，
        /// 放回來就接著用。舊版存下來的模式名稱也照這個規則處理。
        ///
        /// 存在 %LOCALAPPDATA%\PBI_AI_Bridge\report-style.json。不是機密，但它是這台電腦使用者的偏好，
        /// 不該跟著專案資料夾被複製給別人。以完整路徑認報表（不知道路徑時用視窗標題）：
        /// 檔案搬家或改名之後會回到預設，請使用者再切一次 —— 這只是偏好，認錯的代價比保護設定小得多，所以不做內容比對。
        /// 檔案讀不出來就當成全部是預設，下次切換時整份重寫。
        /// </summary>
        static class ReportStyleStore {
            sealed class Item {
                public string Mode { get; set; } = StylePacks.FollowReport;
                public string? File { get; set; }
                public string? SavedAt { get; set; }
            }
            static readonly object _lock = new();
            static Dictionary<string, Item>? _items;
            static readonly System.Text.Json.JsonSerializerOptions _json = new() {
                PropertyNameCaseInsensitive = true, WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            static string FilePath => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PBI_AI_Bridge", "report-style.json");

            static string KeyOf(PbiInstance inst) => !string.IsNullOrEmpty(inst.FilePath)
                ? "path:" + inst.FilePath.ToLowerInvariant()
                : "title:" + (inst.FileName ?? "").ToLowerInvariant();

            static Dictionary<string, Item> Items() {
                if (_items != null) return _items;
                try {
                    _items = File.Exists(FilePath)
                        ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Item>>(File.ReadAllText(FilePath), _json)
                        : null;
                } catch (Exception ex) {
                    Console.WriteLine($"⚠️ 報表風格設定讀不出來，全部當成預設：{ex.Message}");
                }
                _items ??= new Dictionary<string, Item>();
                return _items;
            }

            public static string Get(PbiInstance inst) {
                lock (_lock) return Items().TryGetValue(KeyOf(inst), out var it) ? StylePacks.NormalizeMode(it.Mode) : StylePacks.FollowReport;
            }

            public static void Set(PbiInstance inst, string mode) {
                lock (_lock) {
                    var items = Items();
                    if (mode == StylePacks.FollowReport) items.Remove(KeyOf(inst));
                    else items[KeyOf(inst)] = new Item { Mode = mode, File = inst.FilePath ?? inst.FileName, SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(items, _json));
                    File.Move(tmp, FilePath, overwrite: true);
                }
            }
        }

    }
}
