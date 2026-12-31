using Xunit;

namespace PBIBridgeCSharp.Tests;

public sealed class DataCatalogTests : IDisposable {
    readonly string _root = Directory.CreateTempSubdirectory("catalog-test-").FullName;
    string Tool => Directory.CreateDirectory(Path.Combine(_root, "tool")).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    static string Make(string parent, string table) {
        string folder = Path.Combine(parent, DataCatalog.FolderName);
        Directory.CreateDirectory(Path.Combine(folder, "tables", "crm"));
        File.WriteAllText(Path.Combine(folder, "tables", "crm", table + ".md"), "# " + table);
        return folder;
    }

    [Fact]
    public void NoFolderIsNotAnError() => Assert.Null(DataCatalog.Find(Tool));

    /// <summary>結尾多一個反斜線時，「上一層」不能變成資料夾自己。</summary>
    [Fact]
    public void FindsTheFolderNextToTheTool() {
        string folder = Make(_root, "v_a");
        Assert.Equal(folder, DataCatalog.Find(Tool));
        Assert.Equal(folder, DataCatalog.Find(Tool + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void TheOneInsideTheToolWins() {
        Make(_root, "v_a");
        string inside = Make(Tool, "v_b");
        Assert.Equal(inside, DataCatalog.Find(Tool));
    }

    [Fact]
    public void ReadsTablesAndGuidesButNotTheIndex() {
        string folder = Make(_root, "v_a");
        File.WriteAllText(Path.Combine(folder, "INDEX.md"), "# 索引");
        File.WriteAllText(Path.Combine(folder, "terminology.md"), "# 名詞");
        File.WriteAllText(Path.Combine(folder, "build.py"), "");
        Assert.Equal(new[] { new DataCatalog.Page("crm", "v_a", "# v_a"), new DataCatalog.Page("", "terminology", "# 名詞") },
                     DataCatalog.Read(folder));
    }
}
