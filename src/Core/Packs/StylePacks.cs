using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

    /// <summary>一份風格文件：AI 做頁面與視覺時照著做的規格。一個資料夾一份，裡面只有資料與文字，服務不執行其中任何東西。</summary>
    public sealed record StylePack(string Id, string Name, string Description, string Version,
                                   string Folder, string Guide, int GuideCharacters, string[] Files);

    /// <summary>放在風格資料夾裡、但不能用的資料夾，以及原因。要讓使用者看得到，不能悄悄略過。</summary>
    public sealed record StylePackProblem(string Folder, string Reason);

    public sealed record StylePackScan(string Root, IReadOnlyList<StylePack> Packs, IReadOnlyList<StylePackProblem> Problems) {
        public StylePack? Find(string? id) =>
            Packs.FirstOrDefault(p => string.Equals(p.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 一份報表選了什麼。Found 是 false 代表選的那一份現在找不到。
    /// 這時候設定要留著：使用者把檔案放回來就該接著用，不能當成他沒選過。
    /// </summary>
    public sealed record StyleChoice(string Mode, bool Found, StylePack? Pack) {
        public bool FollowsReport => Mode == StylePacks.FollowReport;
    }

    /// <summary>
    /// 風格文件的讀取與檢查。一個資料夾要有兩個檔案才算數：
    ///   pack.yaml  身分：id、kind（要寫 style）、name、version、description
    ///   guide.md   AI 要讀的那一份
    /// 其他檔案（主題檔、範本）服務不讀，只列出檔名。
    ///
    /// pack.yaml 目前只讀最外層的「名稱: 值」。縮排的內容與清單會略過，不會報錯，
    /// 之後要讀更多欄位時再換成完整的 YAML 解析（那需要新增套件）。
    /// </summary>
    public static class StylePacks {
        public const string ManifestName = "pack.yaml";
        /// <summary>AI 每次做頁面都要讀完 guide.md，服務每次請求也會掃一遍。超過這個大小就不收，並告訴使用者。</summary>
        public const int MaxGuideBytes = 1024 * 1024;
        const int MaxManifestBytes = 64 * 1024;
        public const string GuideName    = "guide.md";
        /// <summary>沒有選風格文件：沿用報表既有頁面的寫法。這個字不能當成風格文件的 id。</summary>
        public const string FollowReport = "default";

        static readonly Regex IdShape  = new("^[a-z0-9][a-z0-9._-]{0,39}$", RegexOptions.CultureInvariant);
        static readonly Regex KeyShape = new("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant);

        public static string NormalizeMode(string? mode) {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            return m.Length == 0 ? FollowReport : m;
        }

        public static bool IsValidId(string? id) => id != null && id != FollowReport && IdShape.IsMatch(id);

        public static StyleChoice Resolve(StylePackScan scan, string? storedMode) {
            string mode = NormalizeMode(storedMode);
            if (mode == FollowReport) return new StyleChoice(mode, true, null);
            var pack = scan.Find(mode);
            return new StyleChoice(mode, pack != null, pack);
        }

        /// <summary>列出 root 底下每一個資料夾裡的風格文件。資料夾不存在不是錯誤，結果是空的。</summary>
        public static StylePackScan Scan(string? root) {
            var packs    = new List<StylePack>();
            var problems = new List<StylePackProblem>();
            var result   = new StylePackScan(root ?? "", packs, problems);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return result;

            string[] folders;
            try { folders = Directory.GetDirectories(root); }
            catch (Exception ex) { problems.Add(new StylePackProblem(root, "讀不到這個資料夾：" + ex.Message)); return result; }
            Array.Sort(folders, StringComparer.OrdinalIgnoreCase);

            foreach (var folder in folders) {
                if (Path.GetFileName(folder).StartsWith('.')) continue;
                try {
                    var pack = ReadPack(folder, out string? reason);
                    if (pack == null) {
                        if (reason != null) problems.Add(new StylePackProblem(folder, reason));
                    } else if (packs.Any(p => p.Id == pack.Id)) {
                        problems.Add(new StylePackProblem(folder, $"id「{pack.Id}」和另一個資料夾重複，這一份沒有採用"));
                    } else {
                        packs.Add(pack);
                    }
                } catch (Exception ex) {
                    problems.Add(new StylePackProblem(folder, "讀不到：" + ex.Message));
                }
            }
            return result;
        }

        static StylePack? ReadPack(string folder, out string? reason) {
            reason = null;
            string manifest = Path.Combine(folder, ManifestName);
            if (!File.Exists(manifest)) { reason = $"沒有 {ManifestName}"; return null; }

            if (new FileInfo(manifest).Length > MaxManifestBytes) { reason = $"{ManifestName} 超過 {MaxManifestBytes / 1024} KB，不像是一份風格文件的設定"; return null; }

            var m = ReadManifest(File.ReadAllText(manifest));
            if (!m.TryGetValue("kind", out var kind)) { reason = $"{ManifestName} 沒有寫 kind（風格文件要寫 kind: style）"; return null; }
            if (!kind.Equals("style", StringComparison.OrdinalIgnoreCase)) return null;      // 其他種類的包不歸這裡管

            m.TryGetValue("id", out var rawId);
            string id = (rawId ?? "").Trim().ToLowerInvariant();
            if (id.Length == 0) { reason = $"{ManifestName} 沒有寫 id"; return null; }
            if (!IsValidId(id)) {
                reason = $"id「{rawId}」不能用：只能有小寫英數字、點、底線與連字號，最長 40 個字，而且不能叫 {FollowReport}";
                return null;
            }

            string guide = Path.Combine(folder, GuideName);
            if (!File.Exists(guide)) { reason = $"沒有 {GuideName}（AI 要讀的那一份）"; return null; }
            if (new FileInfo(guide).Length > MaxGuideBytes) { reason = $"{GuideName} 超過 {MaxGuideBytes / 1024 / 1024} MB。AI 每次做頁面都要讀完它，請縮短"; return null; }
            int length = File.ReadAllText(guide).Trim().Length;
            if (length == 0) { reason = $"{GuideName} 是空的"; return null; }

            var files = Directory.GetFileSystemEntries(folder)
                .Select(e => Directory.Exists(e) ? Path.GetFileName(e) + "\\" : Path.GetFileName(e))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(50).ToArray();
            return new StylePack(id,
                m.TryGetValue("name", out var name) ? name : id,
                m.TryGetValue("description", out var description) ? description : "",
                m.TryGetValue("version", out var version) ? version : "",
                folder, guide, length, files);
        }

        /// <summary>讀 pack.yaml 最外層的「名稱: 值」。名稱不分大小寫，同一個名稱出現兩次取第一個。</summary>
        public static Dictionary<string, string> ReadManifest(string? text) {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (text ?? "").TrimStart('﻿').Split('\n')) {
                string line = raw.TrimEnd('\r', ' ', '\t');
                if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line[0] == '#' || line[0] == '-') continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string key = line[..colon].Trim();
                if (!KeyShape.IsMatch(key)) continue;
                string rest = line[(colon + 1)..].Trim();
                if (BlockMarker.IsMatch(rest)) continue;        // 多行寫法（| 或 >）：內容在後面縮排的幾行，這裡不讀，也不把符號當成內容
                string value = Unquote(rest);
                if (value.Length > 0 && !map.ContainsKey(key)) map[key] = value;
            }
            return map;
        }

        static readonly System.Text.RegularExpressions.Regex BlockMarker = new(@"^[|>][-+0-9]{0,2}$");

        static string Unquote(string v) {
            if (v.Length == 0 || v[0] == '#') return "";
            if (v[0] == '\'') {                                 // 單引號裡連寫兩個單引號代表一個
                var text = new System.Text.StringBuilder();
                for (int i = 1; i < v.Length; i++) {
                    if (v[i] != '\'') { text.Append(v[i]); continue; }
                    if (i + 1 < v.Length && v[i + 1] == '\'') { text.Append('\''); i++; continue; }
                    break;
                }
                return text.ToString();
            }
            if (v[0] == '"') {
                int end = v.IndexOf(v[0], 1);
                return end > 0 ? v[1..end] : v[1..];
            }
            int hash = v.IndexOf(" #", StringComparison.Ordinal);
            return (hash >= 0 ? v[..hash] : v).Trim();
        }
    }
}
