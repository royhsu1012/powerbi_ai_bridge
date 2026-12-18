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
        /// Fingerprint 涵蓋整頁的檔案內容，用來確認兩次讀到的是同一份。
        /// </summary>
        public sealed record Usage(List<FieldRef> Fields, int Visuals, List<string> Unreadable, string Fingerprint);

        /// <summary>用頁面 ID（資料夾名稱）或顯示名稱找一頁。</summary>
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
        /// 這一頁（或其中一塊）的視覺用到的欄位。
        /// 位置算不準的視覺一律算進去：沒有位置的，以及在群組裡的（座標是相對於群組的）。
        /// </summary>
        public static Usage FieldsIn(Page page, DesktopBridge.Region? region) {
            var fields     = new HashSet<FieldRef>();
            var unreadable = new List<string>();
            int visuals    = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            void Feed(string label, byte[] bytes) {
                hash.AppendData(Encoding.UTF8.GetBytes(label + "\n" + bytes.Length + "\n"));
                hash.AppendData(bytes);
            }
            string pageFile = Path.Combine(page.Folder, "page.json");
            if (File.Exists(pageFile)) Feed("page.json", File.ReadAllBytes(pageFile));

            string visualsDir = Path.Combine(page.Folder, "visuals");
            var dirs = Directory.Exists(visualsDir)
                ? Directory.GetDirectories(visualsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            foreach (var dir in dirs) {
                string name = Path.GetFileName(dir), file = Path.Combine(dir, "visual.json");
                if (!File.Exists(file)) continue;
                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); }
                catch (IOException) { unreadable.Add(name); continue; }
                Feed(name, bytes);          // 不在範圍裡的也算進指紋：它可能在兩次讀取之間被搬進來
                try {
                    using var doc = JsonDocument.Parse(bytes);
                    var root = doc.RootElement;
                    bool grouped = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("parentGroupName", out _);
                    if (region != null && !grouped && ReadPosition(root) is { } at && !Overlaps(at, region)) continue;
                    visuals++;
                    bool clean = true;
                    Walk(root, null, null, fields, ref clean);
                    if (!clean) unreadable.Add(name);
                } catch (JsonException) {
                    unreadable.Add(name);
                }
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

        static bool Overlaps(DesktopBridge.Region a, DesktopBridge.Region b) =>
            a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

        static string Shown(string s) => s.Length > 40 ? s[..40] + "…" : s;

        static string? Str(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;
    }
}
