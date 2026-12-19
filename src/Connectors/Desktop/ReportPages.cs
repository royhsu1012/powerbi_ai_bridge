using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 讀 PBIR 報表檔裡一頁的結構：頁面在哪、視覺在哪、用到哪些欄位。
    /// 只讀名稱與座標。篩選條件裡的常值（可能是客戶名稱）不讀出來。
    /// </summary>
    public static class ReportPages {

        public sealed record Page(string Id, string Name, string Folder);
        /// <summary>Kind：Column、Measure、Hierarchy。</summary>
        public sealed record FieldRef(string Kind, string Table, string Name);
        /// <summary>
        /// Unreadable 列的是讀不懂的視覺。有任何一個，呼叫端就不能把這一頁當成檢查過。
        /// Fingerprint 涵蓋報表檔、頁面檔與每個視覺檔的內容，用來確認兩次讀到的是同一份。
        /// </summary>
        public sealed record Usage(List<FieldRef> Fields, int Visuals, List<string> Unreadable, string Fingerprint);

        /// <summary>用頁面 ID（資料夾名稱）或顯示名稱找一頁。</summary>
        /// <summary>
        /// 整個 .Report 資料夾目前的樣子。截圖之前用它判斷要不要重新載入：和上一次載入時一樣，畫面就是磁碟上的那一份（P-032）。
        /// definition 底下的檔案算內容：視覺用到哪些欄位只會寫在這裡，改了內容而大小與時間照舊也看得出來。
        /// 其他檔案（主題、圖片）只算路徑、大小與時間。Power BI 自己的 .pbi 資料夾不算。
        /// 讀不到時每次回不同的值，等於「當成有變」。
        /// </summary>
        public static string FolderStamp(string reportDir) {
            try {
                string root = Path.GetFullPath(reportDir).TrimEnd('\\', '/');
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) {
                    string relative = file[(root.Length + 1)..];
                    if (relative.StartsWith(".pbi" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    hash.AppendData(Encoding.UTF8.GetBytes(relative.ToUpperInvariant() + "\n"));
                    if (relative.StartsWith("definition" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) {
                        hash.AppendData(File.ReadAllBytes(file));
                    } else {
                        var info = new FileInfo(file);
                        hash.AppendData(Encoding.UTF8.GetBytes($"{info.Length}|{info.LastWriteTimeUtc.Ticks}"));
                    }
                    hash.AppendData(new byte[] { 0 });
                }
                return Convert.ToHexString(hash.GetHashAndReset());
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return "?" + Guid.NewGuid().ToString("N");
            }
        }

        public static Page FindPage(string pagesDir, string idOrName) {
            string wanted = (idOrName ?? "").Trim();
            var pages = new List<Page>();
            foreach (var dir in Directory.GetDirectories(pagesDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)) {
                string file = Path.Combine(dir, "page.json");
                if (!File.Exists(file)) continue;
                string id = Path.GetFileName(dir), name = id;
                try {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    name = Str(doc.RootElement, "displayName") ?? id;
                } catch (JsonException) { }
                pages.Add(new Page(id, name, dir));
            }
            var byId = pages.Where(p => p.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byId.Count == 1) return byId[0];
            var byName = pages.Where(p => p.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0];
            string listed = string.Join("、", pages.Take(20).Select(p => $"{p.Name}（{p.Id}）"));
            if (byName.Count > 1)
                throw new OpException($"❌ 有 {byName.Count} 頁都叫「{Shown(wanted)}」，請改用頁面 ID：{listed}");
            throw new OpException($"❌ 找不到頁面「{Shown(wanted)}」。這份報表有：{listed}", 404);
        }

        /// <summary>一個視覺在頁面上的位置。visual 是 visuals 底下的資料夾名稱。</summary>
        public static DesktopBridge.Region VisualRegion(Page page, string visual) {
            string wanted = (visual ?? "").Trim();
            string file = Path.Combine(page.Folder, "visuals", wanted, "visual.json");
            if (wanted.Length == 0 || wanted.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || wanted.Contains("..") || !File.Exists(file))
                throw new OpException($"❌ 「{page.Name}」這一頁沒有叫「{Shown(wanted)}」的視覺。名稱是 visuals 底下的資料夾名稱，Test-PbiReport 會列出來。", 404);
            try {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (ReadPosition(doc.RootElement) is { } r && r.Width > 0 && r.Height > 0) return r;
            } catch (JsonException) { }
            throw new OpException($"❌ 讀不到視覺「{Shown(wanted)}」的位置。先跑 Test-PbiReport 看那個檔案有沒有壞。");
        }

        /// <summary>
        /// 截這一頁之前要檢查的欄位：這一頁每一個視覺用到的，加上頁面層級與報表層級的篩選條件。
        /// 不看要截的是哪一塊。2026-12-18 實測：Power BI 照螢幕上的位置裁圖，指定的範圍不在畫面上時裁到的是別的地方，
        /// 圖裡可能是同一頁的其他視覺或篩選窗格（P-031）。
        /// </summary>
        public static Usage FieldsIn(Page page) {
            var fields     = new HashSet<FieldRef>();
            var unreadable = new List<string>();
            int visuals    = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            // 讀一個檔：算進指紋，找出裡面的欄位。讀不到或讀不懂就記下來，檢查會因此拒絕
            void Read(string label, string file) {
                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); }
                catch (IOException) { unreadable.Add(label); return; }
                hash.AppendData(Encoding.UTF8.GetBytes(label + "\n" + bytes.Length + "\n"));
                hash.AppendData(bytes);
                try {
                    using var doc = JsonDocument.Parse(bytes);
                    bool clean = true;
                    Walk(doc.RootElement, null, null, fields, ref clean);
                    if (!clean) unreadable.Add(label);
                } catch (JsonException) {
                    unreadable.Add(label);
                }
            }

            string reportFile = Path.Combine(page.Folder, "..", "..", "report.json");
            if (File.Exists(reportFile)) Read("report.json", reportFile);
            string pageFile = Path.Combine(page.Folder, "page.json");
            if (File.Exists(pageFile)) Read("page.json", pageFile);

            string visualsDir = Path.Combine(page.Folder, "visuals");
            var dirs = Directory.Exists(visualsDir)
                ? Directory.GetDirectories(visualsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            foreach (var dir in dirs) {
                string file = Path.Combine(dir, "visual.json");
                if (!File.Exists(file)) continue;
                visuals++;
                Read(Path.GetFileName(dir), file);
            }
            return new Usage(fields.OrderBy(f => f.Table, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                             visuals, unreadable, Convert.ToHexString(hash.GetHashAndReset()));
        }

        // 一個欄位引用：{ "Column": { "Expression": { "SourceRef": { "Entity": "表" } }, "Property": "欄" } }
        // 篩選條件裡 SourceRef 用的是別名（"Source": "d"），別名定義在同一層的 From 陣列。
        // 不看外層叫什麼：只要一個物件同時有 Property 和 Expression.SourceRef，就當成欄位引用。
        static void Walk(JsonElement e, string? parentKey, Dictionary<string, string>? aliases, HashSet<FieldRef> fields, ref bool clean) {
            if (e.ValueKind == JsonValueKind.Array) {
                foreach (var item in e.EnumerateArray()) Walk(item, parentKey, aliases, fields, ref clean);
                return;
            }
            if (e.ValueKind != JsonValueKind.Object) return;

            if (e.TryGetProperty("From", out var from) && from.ValueKind == JsonValueKind.Array) {
                aliases = aliases == null ? new(StringComparer.Ordinal) : new(aliases, StringComparer.Ordinal);
                foreach (var f in from.EnumerateArray())
                    if (Str(f, "Name") is { } alias && Str(f, "Entity") is { } entity) aliases[alias] = entity;
            }
            if (e.TryGetProperty("Expression", out var expr) && expr.ValueKind == JsonValueKind.Object
                && expr.TryGetProperty("SourceRef", out var source)) {
                string? table = Str(source, "Entity");
                if (table == null && Str(source, "Source") is { } a && aliases != null && aliases.TryGetValue(a, out var resolved)) table = resolved;
                string? property = Str(e, "Property"), hierarchy = Str(e, "Hierarchy");
                if (property != null || hierarchy != null) {
                    if (table == null) clean = false;       // 指到哪張表都不知道，就不能說檢查過
                    else if (property != null) fields.Add(new FieldRef(parentKey == "Measure" ? "Measure" : "Column", table, property));
                    else fields.Add(new FieldRef("Hierarchy", table, hierarchy!));
                }
            }
            foreach (var p in e.EnumerateObject()) Walk(p.Value, p.Name, aliases, fields, ref clean);
        }

        static DesktopBridge.Region? ReadPosition(JsonElement visual) {
            if (visual.ValueKind != JsonValueKind.Object || !visual.TryGetProperty("position", out var p) || p.ValueKind != JsonValueKind.Object) return null;
            double Num(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            double x = Num("x"), y = Num("y"), w = Num("width"), h = Num("height");
            return double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(w) || double.IsNaN(h) ? null : new DesktopBridge.Region(x, y, w, h);
        }

        static string Shown(string s) => s.Length > 40 ? s[..40] + "…" : s;

        static string? Str(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;
    }
}
