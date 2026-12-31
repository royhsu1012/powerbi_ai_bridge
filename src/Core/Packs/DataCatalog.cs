namespace PBIBridgeCSharp {

    /// <summary>
    /// 使用者自己整理的資料表說明（data_catalog 資料夾），給儀表板的「資料表說明」分頁查。
    /// 內容是公司內部的資料，所以不屬於這個工具：放在工具資料夾裡或上一層，每次現讀，不進 repo 與分享包。
    /// </summary>
    public static class DataCatalog {
        public const string FolderName = "data_catalog";

        /// <param name="Area">tables\ 底下的子資料夾名稱；最上層的說明文件是空字串</param>
        public record Page(string Area, string Name, string Text);

        /// <summary>先找工具資料夾裡面，再找上一層。裡面要有 tables 資料夾才算。</summary>
        public static string? Find(string projectRoot) =>
            new[] { projectRoot, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(projectRoot)) }
                .Where(d => !string.IsNullOrEmpty(d))
                .Select(d => Path.Combine(d!, FolderName))
                .FirstOrDefault(d => Directory.Exists(Path.Combine(d, "tables")));

        /// <summary>每張表一頁，加上最上層的說明文件。INDEX.md 只是清單，內容都在各頁裡，不讀。</summary>
        public static List<Page> Read(string folder) {
            string tables = Path.Combine(folder, "tables");
            var pages = Directory.EnumerateDirectories(tables).Order(StringComparer.OrdinalIgnoreCase)
                .SelectMany(area => Markdown(area).Select(f => ToPage(Path.GetFileName(area), f)));
            var guides = Markdown(folder).Where(f => !Path.GetFileName(f).Equals("INDEX.md", StringComparison.OrdinalIgnoreCase))
                .Select(f => ToPage("", f));
            return Markdown(tables).Select(f => ToPage("tables", f)).Concat(pages).Concat(guides).ToList();
        }

        static IEnumerable<string> Markdown(string dir) =>
            Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.OrdinalIgnoreCase);

        static Page ToPage(string area, string file) =>
            new(area, Path.GetFileNameWithoutExtension(file), File.ReadAllText(file));
    }
}
