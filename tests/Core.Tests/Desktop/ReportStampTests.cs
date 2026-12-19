using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// 截圖之前要不要重新載入，看的是整個 .Report 資料夾和上一次載入時一不一樣（P-032）。
/// 一樣就不重新載入，所以這個判斷不能被「改了內容、大小和時間照舊」騙過去。
/// </summary>
public class ReportStampTests : IDisposable {

    readonly string _root = Path.Combine(Path.GetTempPath(), "pbi-bridge-tests-" + Guid.NewGuid().ToString("N"));

    public ReportStampTests() {
        Write(@"definition\report.json", "{\"a\":1}");
        Write(@"definition\pages\p1\page.json", "{\"b\":2}");
        Write(@"StaticResources\theme.json", "{}");
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    string Write(string relative, string text) {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_stamp_stays_the_same_while_nothing_changes() =>
        Assert.Equal(ReportPages.FolderStamp(_root), ReportPages.FolderStamp(_root));

    [Fact]
    public void New_content_in_a_definition_file_changes_the_stamp_even_at_the_same_size_and_time() {
        string file = Path.Combine(_root, @"definition\pages\p1\page.json");
        var time = File.GetLastWriteTimeUtc(file);
        string before = ReportPages.FolderStamp(_root);
        File.WriteAllText(file, "{\"b\":3}");
        File.SetLastWriteTimeUtc(file, time);
        Assert.NotEqual(before, ReportPages.FolderStamp(_root));
    }

    [Fact]
    public void A_new_file_changes_the_stamp() {
        string before = ReportPages.FolderStamp(_root);
        Write(@"definition\pages\p1\visuals\v1\visual.json", "{}");
        Assert.NotEqual(before, ReportPages.FolderStamp(_root));
    }

    [Fact]
    public void A_changed_theme_changes_the_stamp() {
        string before = ReportPages.FolderStamp(_root);
        Write(@"StaticResources\theme.json", "{\"name\":\"x\"}");
        Assert.NotEqual(before, ReportPages.FolderStamp(_root));
    }

    [Fact]
    public void The_local_folder_power_bi_keeps_for_itself_does_not_count() {
        string before = ReportPages.FolderStamp(_root);
        Write(@".pbi\localSettings.json", "{}");
        Assert.Equal(before, ReportPages.FolderStamp(_root));
    }

    [Fact]
    public void A_folder_that_cannot_be_read_never_looks_unchanged() {
        string missing = Path.Combine(_root, "nowhere");
        Assert.NotEqual(ReportPages.FolderStamp(missing), ReportPages.FolderStamp(missing));
    }
}
