// 同樣的理由：只取要用的 JSON 型別，不整個 using System.Text.Json
using JsonDocument  = System.Text.Json.JsonDocument;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 存檔（模擬 Ctrl+S）
        // =====================================================================

        /// <summary>
        /// 存檔驗證要看哪些檔案。
        ///   · .pbix 是單一檔案 → 只看它
        ///   · .pbip 存檔時寫的是它的 .Report 與 .SemanticModel 兩個資料夾 → 只看這兩個
        ///
        /// 以前是「掃 .pbip 所在的整個資料夾」，那有兩個問題：.pbip 放在桌面或下載資料夾時
        /// 等於遞迴掃過整個桌面；而且那幾秒內任何不相干的檔案被寫入（瀏覽器下載、雲端同步、
        /// 另一個專案存檔）都會被當成「存檔成功」。
        /// 拿不到範圍時一併回報原因 —— 靜靜當成「沒有變更」會讓呼叫端誤判。
        /// </summary>
        sealed class SaveScope {
            public string       BaseDir = "";      // .pbix / .pbip 所在資料夾，回報相對路徑用
            public List<string> Files   = new();   // 直接比對的單一檔案
            public List<string> Folders = new();   // 遞迴比對的資料夾 —— 只會是這個專案自己的
            public string?      Problem;           // 無法驗證的原因
        }

        // Power BI 專案資料夾的固定字尾（.Dataset 是語意模型資料夾的舊名）。
        // 指標指到不是這種名字的資料夾就不採用 —— 範圍永遠不會擴大到專案以外。
        static readonly string[] PbipFolderSuffixes = { ".Report", ".SemanticModel", ".Dataset" };

        static bool IsPbipFolder(string? path) =>
            !string.IsNullOrEmpty(path) && Directory.Exists(path) &&
            PbipFolderSuffixes.Any(s => path!.TrimEnd('\\', '/').EndsWith(s, StringComparison.OrdinalIgnoreCase));

        /// <summary>沿著鍵讀出 JSON 裡的一個字串；遇到陣列就取第一個有這個鍵的元素。讀不到回 null。</summary>
        static string? ReadJsonString(string file, params string[] keys) {
            try {
                if (!File.Exists(file)) return null;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                var el = doc.RootElement;
                foreach (var k in keys) {
                    if (el.ValueKind == System.Text.Json.JsonValueKind.Array) {
                        bool hit = false;
                        foreach (var item in el.EnumerateArray()) {
                            if (item.ValueKind == System.Text.Json.JsonValueKind.Object && item.TryGetProperty(k, out var v)) {
                                el = v; hit = true; break;
                            }
                        }
                        if (!hit) return null;
                    } else if (el.ValueKind == System.Text.Json.JsonValueKind.Object && el.TryGetProperty(k, out var v)) {
                        el = v;
                    } else return null;
                }
                return el.ValueKind == System.Text.Json.JsonValueKind.String ? el.GetString() : null;
            } catch { return null; }
        }

        static SaveScope ResolveSaveScope(string? targetPath) {
            var scope = new SaveScope();
            try {
                if (string.IsNullOrWhiteSpace(targetPath)) { scope.Problem = "找不到可驗證的檔案路徑"; return scope; }
                var full = Path.GetFullPath(targetPath);
                scope.BaseDir = Path.GetDirectoryName(full) ?? "";
                if (!File.Exists(full)) { scope.Problem = $"檔案不存在：{full}"; return scope; }
                scope.Files.Add(full);
                if (!full.EndsWith(".pbip", StringComparison.OrdinalIgnoreCase)) return scope;

                // 照 Power BI 自己的指標走：.pbip 記著報表資料夾，報表的 definition.pbir 記著語意模型資料夾。
                // 讀不到指標才退回「同名 + .Report / .SemanticModel」的慣例（資料夾可能被改過名）。
                string stem = Path.GetFileNameWithoutExtension(full);

                string? report = null;
                var rel = ReadJsonString(full, "artifacts", "report", "path");
                if (!string.IsNullOrWhiteSpace(rel)) report = Path.GetFullPath(Path.Combine(scope.BaseDir, rel!));
                if (!IsPbipFolder(report)) report = Path.Combine(scope.BaseDir, stem + ".Report");

                string? model = null;
                if (IsPbipFolder(report)) {
                    scope.Folders.Add(report!);
                    rel = ReadJsonString(Path.Combine(report!, "definition.pbir"), "datasetReference", "byPath", "path");
                    if (!string.IsNullOrWhiteSpace(rel)) model = Path.GetFullPath(Path.Combine(report!, rel!));
                }
                if (!IsPbipFolder(model)) model = Path.Combine(scope.BaseDir, stem + ".SemanticModel");
                if (IsPbipFolder(model)) scope.Folders.Add(model!);

                if (scope.Folders.Count == 0)
                    scope.Problem = $"找不到這個 PBIP 的 .Report / .SemanticModel 資料夾（預期在 {scope.BaseDir}）";
            } catch (Exception ex) {
                scope.Problem = $"解析存檔範圍失敗：{ex.Message}";
            }
            return scope;
        }

        /// <summary>範圍內每個檔案的修改時間。只讀目錄項目，不開檔。</summary>
        static Dictionary<string, DateTime> ScanWriteTimes(SaveScope scope) {
            var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in scope.Files) {
                try { if (File.Exists(f)) map[f] = File.GetLastWriteTimeUtc(f); } catch { }
            }
            // 深度上限：報表最深是 definition\pages\<頁>\visuals\<視覺>\visual.json（5 層），留一點餘裕
            var opts = new EnumerationOptions {
                RecurseSubdirectories = true, MaxRecursionDepth = 8,
                IgnoreInaccessible = true, AttributesToSkip = 0
            };
            foreach (var d in scope.Folders) {
                try {
                    foreach (var fi in new DirectoryInfo(d).EnumerateFiles("*", opts))
                        map[fi.FullName] = fi.LastWriteTimeUtc;
                } catch { /* 存檔途中資料夾可能正在重建，下一輪輪詢再看 */ }
            }
            return map;
        }

        /// <summary>兩次掃描之間有變動的檔案：內容更新、新增、刪除。</summary>
        static List<(string Path, DateTime Time, string Kind)> DiffWriteTimes(
                Dictionary<string, DateTime> before, Dictionary<string, DateTime> now) {
            var list = new List<(string, DateTime, string)>();
            foreach (var kv in now) {
                if (!before.TryGetValue(kv.Key, out var t)) list.Add((kv.Key, kv.Value, "新增"));
                else if (kv.Value != t)                     list.Add((kv.Key, kv.Value, "更新"));
            }
            foreach (var kv in before)
                if (!now.ContainsKey(kv.Key)) list.Add((kv.Key, kv.Value, "刪除"));
            return list;
        }

        static readonly HashSet<string> DefinitionExts = new(StringComparer.OrdinalIgnoreCase) {
            ".tmdl", ".bim", ".json", ".pbir", ".pbism"
        };

        /// <summary>模型／報表的定義文字檔。.pbi 資料夾是本機快取與個人設定，不算定義。</summary>
        static bool IsDefinitionFile(string path) =>
            DefinitionExts.Contains(Path.GetExtension(path)) &&
            path.IndexOf(Path.DirectorySeparatorChar + ".pbi" + Path.DirectorySeparatorChar,
                         StringComparison.OrdinalIgnoreCase) < 0;

        /// <summary>
        /// 在定義檔裡找預期文字 —— 回答的是「剛寫入的東西真的進到磁碟了嗎」。
        /// 檔案時間變了不代表內容到了：Power BI 還沒同步到 API 的寫入時，Ctrl+S 存下去的是舊狀態。
        ///
        /// 只記錄「哪一段在哪個檔案找到」，檔案內容不會出現在回應裡。空白一律壓成單一空格再比對，
        /// 因為 TMDL 會替多行運算式加縮排。checkedAt 讓沒變動的檔案不必重讀。
        /// </summary>
        static void FindExpected(IEnumerable<string> files, Dictionary<string, DateTime> stamps, string[] needles,
                                 Dictionary<string, string> found, Dictionary<string, DateTime> checkedAt) {
            foreach (var f in files) {
                if (found.Count >= needles.Length) return;
                if (!IsDefinitionFile(f) || !stamps.TryGetValue(f, out var stamp)) continue;
                if (checkedAt.TryGetValue(f, out var seen) && seen == stamp) continue;
                string text;
                try {
                    var fi = new FileInfo(f);
                    if (!fi.Exists || fi.Length > 16 * 1024 * 1024) continue;
                    using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs, System.Text.Encoding.UTF8);
                    text = CollapseWhitespace(sr.ReadToEnd());
                } catch { continue; }     // 正在寫入而讀不到：不記錄，下一輪再試
                checkedAt[f] = stamp;
                foreach (var n in needles)
                    if (!found.ContainsKey(n) && text.Contains(n, StringComparison.Ordinal)) found[n] = f;
            }
        }

    }
}
