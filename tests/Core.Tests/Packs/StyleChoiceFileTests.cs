using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// 每份報表選了哪一份風格文件，是使用者一份一份選出來的。
/// 檔案暫時讀不到、寫不進去或內容壞掉時，不能悄悄把大家的選擇洗掉，也不能說切換了其實沒有。
/// </summary>
public class StyleChoiceFileTests : IDisposable {
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pbib-choice-" + Guid.NewGuid().ToString("N"));
    string FilePath => Path.Combine(_dir, "report-style.json");

    public StyleChoiceFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void A_choice_is_still_there_after_a_restart() {
        new StyleChoiceFile(FilePath).Set("path:a", "acme", @"C:\reports\a.pbip");

        var afterRestart = new StyleChoiceFile(FilePath);

        Assert.Equal("acme", afterRestart.Get("path:a"));
        Assert.Equal(StylePacks.FollowReport, afterRestart.Get("path:b"));
    }

    [Fact]
    public void Going_back_to_the_report_s_own_style_removes_the_entry() {
        var file = new StyleChoiceFile(FilePath);
        file.Set("path:a", "acme", null);
        file.Set("path:a", StylePacks.FollowReport, null);

        Assert.Equal(StylePacks.FollowReport, new StyleChoiceFile(FilePath).Get("path:a"));
        Assert.DoesNotContain("path:a", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_file_that_cannot_be_read_right_now_does_not_wipe_the_other_reports() {
        new StyleChoiceFile(FilePath).Set("path:a", "acme", null);
        var file = new StyleChoiceFile(FilePath);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {       // 像被防毒或編輯器鎖住
            Assert.Equal(StylePacks.FollowReport, file.Get("path:a"));
            Assert.ThrowsAny<IOException>(() => file.Set("path:b", "other", null));                   // 讀不到就不寫，不能拿空的蓋掉
        }

        Assert.Equal("acme", file.Get("path:a"));                                                     // 鎖放開之後照常
        file.Set("path:b", "other", null);
        var afterRestart = new StyleChoiceFile(FilePath);
        Assert.Equal("acme", afterRestart.Get("path:a"));
        Assert.Equal("other", afterRestart.Get("path:b"));
    }

    [Fact]
    public void A_write_that_fails_does_not_change_what_is_remembered() {
        var file = new StyleChoiceFile(FilePath);
        file.Set("path:a", "acme", null);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))              // 讀得到、換不掉
            Assert.ThrowsAny<Exception>(() => file.Set("path:a", "other", null));

        Assert.Equal("acme", file.Get("path:a"));
        Assert.Equal("acme", new StyleChoiceFile(FilePath).Get("path:a"));
    }

    [Fact]
    public void A_file_that_makes_no_sense_is_kept_aside_before_it_is_rewritten() {
        File.WriteAllText(FilePath, "{ 這不是 JSON");
        var file = new StyleChoiceFile(FilePath);

        Assert.Equal(StylePacks.FollowReport, file.Get("path:a"));
        file.Set("path:a", "acme", null);

        Assert.Equal("{ 這不是 JSON", File.ReadAllText(FilePath + ".unreadable"));
        Assert.Equal("acme", new StyleChoiceFile(FilePath).Get("path:a"));
    }

    [Fact]
    public void An_empty_entry_is_skipped() {
        File.WriteAllText(FilePath, "{ \"path:a\": null, \"path:b\": { \"mode\": \"acme\" } }");
        var file = new StyleChoiceFile(FilePath);

        Assert.Equal(StylePacks.FollowReport, file.Get("path:a"));
        Assert.Equal("acme", file.Get("path:b"));
    }
}
