namespace PBIBridgeCSharp {

    /// <summary>
    /// 每份報表選了哪一份風格文件，全部記在一個 JSON 檔裡。只記使用者選了什麼，不檢查那一份風格文件還在不在。
    ///
    /// 這些是使用者一份一份選出來的，所以三件事不能發生：
    ///   · 檔案只是暫時讀不到（被防毒或編輯器鎖住），就當成「沒有任何設定」再整份寫回去：其他報表的選擇會全部不見。
    ///   · 寫入失敗，記憶體裡卻已經換成新的：畫面說切換了，重新啟動之後又變回去。
    ///   · 內容讀不懂就直接蓋掉。真的讀不懂時當成空的，但重寫之前把原本那一份另外留著（檔名加 .unreadable）。
    /// </summary>
    public sealed class StyleChoiceFile {
        sealed class Item {
            public string Mode { get; set; } = StylePacks.FollowReport;
            public string? File { get; set; }
            public string? SavedAt { get; set; }
        }
        static readonly System.Text.Json.JsonSerializerOptions _json = new() {
            PropertyNameCaseInsensitive = true, WriteIndented = true,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        readonly string _path;
        readonly object _lock = new();
        Dictionary<string, Item>? _items;       // null：還沒讀，或上一次讀不到（下次再讀）
        bool _unreadable;                       // 檔案在，但內容讀不懂

        public StyleChoiceFile(string path) => _path = path;

        /// <summary>讀進來的內容。這一次讀不到檔案時回 null，並說原因；不把它記成「沒有設定」。</summary>
        Dictionary<string, Item>? Load(out string? whyNot) {
            whyNot = null;
            if (_items != null) return _items;
            if (!File.Exists(_path)) return _items = new Dictionary<string, Item>();

            string text;
            try { text = File.ReadAllText(_path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.WriteLine($"⚠️ 報表風格的設定檔暫時讀不到，這一次先當成照原報表：{ex.Message}");
                whyNot = ex.Message;
                return null;
            }

            var items = new Dictionary<string, Item>();
            try {
                var read = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Item?>>(text, _json);
                foreach (var pair in read ?? new())
                    if (pair.Value != null && !string.IsNullOrWhiteSpace(pair.Value.Mode)) items[pair.Key] = pair.Value;
            } catch (System.Text.Json.JsonException ex) {
                Console.WriteLine($"⚠️ 報表風格的設定檔內容讀不懂，全部當成照原報表。下次切換時會把它另存成 {Path.GetFileName(_path)}.unreadable：{ex.Message}");
                _unreadable = true;
                items.Clear();
            }
            return _items = items;
        }

        /// <summary>這份報表選的風格：default（照原報表）或一份風格文件的 id。</summary>
        public string Get(string key) {
            lock (_lock) {
                var items = Load(out _);
                return items != null && items.TryGetValue(key, out var it) ? StylePacks.NormalizeMode(it.Mode) : StylePacks.FollowReport;
            }
        }

        /// <summary>記下這份報表的選擇。存不進去會丟出例外，這時記住的內容維持原樣。</summary>
        public void Set(string key, string mode, string? file) {
            lock (_lock) {
                var current = Load(out var whyNot)
                    ?? throw new IOException($"報表風格的設定檔暫時讀不到，這次沒有存。請再試一次。（{whyNot}）");
                var next = new Dictionary<string, Item>(current);
                if (mode == StylePacks.FollowReport) next.Remove(key);
                else next[key] = new Item { Mode = mode, File = file, SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (_unreadable) File.Copy(_path, _path + ".unreadable", overwrite: true);
                var tmp = _path + ".tmp";
                try {
                    File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(next, _json));
                    File.Move(tmp, _path, overwrite: true);
                } catch {
                    try { File.Delete(tmp); } catch { }
                    throw;
                }
                _items = next;                  // 存進去了才換
                _unreadable = false;
            }
        }
    }
}
