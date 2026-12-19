using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>風格文件的讀取：哪些資料夾算數、哪些要告訴使用者不能用，以及選過的那一份不見時設定要留著。</summary>
public class StylePackTests : IDisposable {
    readonly string _root = Path.Combine(Path.GetTempPath(), "pbib-style-" + Guid.NewGuid().ToString("N"));

    public StylePackTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { } }

    string Pack(string folder, string? manifest, string? guide = "# 規格\n照這份做。") {
        string dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        if (manifest != null) File.WriteAllText(Path.Combine(dir, StylePacks.ManifestName), manifest);
        if (guide != null) File.WriteAllText(Path.Combine(dir, StylePacks.GuideName), guide);
        return dir;
    }

    [Fact]
    public void A_folder_with_a_manifest_and_a_guide_is_a_style() {
        string dir = Pack("style.acme", "id: acme\nkind: style\nname: Acme 報表風格\nversion: 1.2.0\ndescription: 深色標題列\n");
        File.WriteAllText(Path.Combine(dir, "theme.json"), "{}");

        var scan = StylePacks.Scan(_root);

        var pack = Assert.Single(scan.Packs);
        Assert.Empty(scan.Problems);
        Assert.Equal("acme", pack.Id);
        Assert.Equal("Acme 報表風格", pack.Name);
        Assert.Equal("1.2.0", pack.Version);
        Assert.Equal("深色標題列", pack.Description);
        Assert.Equal(Path.Combine(dir, "guide.md"), pack.Guide);
        Assert.True(pack.GuideCharacters > 0);
        Assert.Equal(new[] { "guide.md", "pack.yaml", "theme.json" }, pack.Files);
    }

    [Fact]
    public void The_name_falls_back_to_the_id_and_the_id_is_lower_cased() {
        Pack("anything", "id: Acme\nkind: style\n");
        var pack = Assert.Single(StylePacks.Scan(_root).Packs);
        Assert.Equal("acme", pack.Id);
        Assert.Equal("acme", pack.Name);
    }

    [Theory]
    [InlineData(null, "沒有 pack.yaml")]
    [InlineData("id: acme\n", "沒有寫 kind")]
    [InlineData("kind: style\n", "沒有寫 id")]
    [InlineData("id: default\nkind: style\n", "不能用")]
    [InlineData("id: ..\\secret\nkind: style\n", "不能用")]
    [InlineData("id: has space\nkind: style\n", "不能用")]
    public void A_folder_that_cannot_be_used_is_reported_with_the_reason(string? manifest, string expected) {
        string dir = Pack("broken", manifest);

        var scan = StylePacks.Scan(_root);

        Assert.Empty(scan.Packs);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal(dir, problem.Folder);
        Assert.Contains(expected, problem.Reason);
    }

    [Theory]
    [InlineData(null, "沒有 guide.md")]
    [InlineData("  \n", "是空的")]
    public void A_style_without_something_for_the_agent_to_read_is_reported(string? guide, string expected) {
        Pack("style.acme", "id: acme\nkind: style\n", guide);
        var scan = StylePacks.Scan(_root);
        Assert.Empty(scan.Packs);
        Assert.Contains(expected, Assert.Single(scan.Problems).Reason);
    }

    [Fact]
    public void Two_folders_with_the_same_id_keep_the_first_and_report_the_second() {
        Pack("a", "id: acme\nkind: style\nname: 第一份\n");
        string second = Pack("b", "id: ACME\nkind: style\nname: 第二份\n");

        var scan = StylePacks.Scan(_root);

        Assert.Equal("第一份", Assert.Single(scan.Packs).Name);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal(second, problem.Folder);
        Assert.Contains("重複", problem.Reason);
    }

    [Fact]
    public void Packs_of_another_kind_and_hidden_folders_are_left_alone() {
        Pack("policy.zh-tw", "id: zh-tw\nkind: policy\n", guide: null);
        Pack(".git", manifest: null, guide: null);
        var scan = StylePacks.Scan(_root);
        Assert.Empty(scan.Packs);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void A_missing_folder_is_not_an_error() {
        var scan = StylePacks.Scan(Path.Combine(_root, "not here"));
        Assert.Empty(scan.Packs);
        Assert.Empty(scan.Problems);
        Assert.Empty(StylePacks.Scan(null).Packs);
    }

    [Fact]
    public void The_manifest_reader_takes_top_level_values_and_skips_the_rest() {
        var m = StylePacks.ReadManifest(
            "﻿# 註解\r\n" +
            "id: acme   # 行尾的註解\r\n" +
            "Name: \"Acme: 報表 # 風格\"\r\n" +
            "description: '單引號'\r\n" +
            "version: 1.0.0\r\n" +
            "compatible:\r\n" +
            "  core: \">=1.0\"\r\n" +
            "tags:\r\n" +
            "- one\r\n" +
            "id: second\r\n" +
            "empty: # 只有註解\r\n" +
            "not a key: x\r\n");

        Assert.Equal("acme", m["id"]);
        Assert.Equal("Acme: 報表 # 風格", m["name"]);
        Assert.Equal("單引號", m["description"]);
        Assert.Equal("1.0.0", m["version"]);
        Assert.Equal(4, m.Count);
    }

    [Fact]
    public void A_report_that_follows_the_existing_pages_needs_no_style() {
        var scan = StylePacks.Scan(_root);
        foreach (var stored in new[] { null, "", " Default " }) {
            var choice = StylePacks.Resolve(scan, stored);
            Assert.True(choice.FollowsReport);
            Assert.True(choice.Found);
            Assert.Null(choice.Pack);
        }
    }

    /// <summary>舊版把公司的風格存成一個固定的模式名稱。換成風格文件之後，那個設定不能悄悄變回「照原報表」。</summary>
    [Fact]
    public void A_stored_choice_survives_while_its_style_is_missing_and_resumes_when_it_returns() {
        var missing = StylePacks.Resolve(StylePacks.Scan(_root), "Legacy");
        Assert.Equal("legacy", missing.Mode);
        Assert.False(missing.FollowsReport);
        Assert.False(missing.Found);
        Assert.Null(missing.Pack);

        Pack("style.legacy", "id: legacy\nkind: style\nname: 公司風格\n");
        var back = StylePacks.Resolve(StylePacks.Scan(_root), "Legacy");
        Assert.True(back.Found);
        Assert.Equal("公司風格", back.Pack!.Name);
    }

    /// <summary>隨產品附的範例要一直是可用的：它是使用者複製來改的起點。</summary>
    [Fact]
    public void The_sample_that_ships_with_the_product_is_valid() {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "packs", "style.neutral", StylePacks.ManifestName))) dir = Path.GetDirectoryName(dir);
        Assert.True(dir != null, "找不到 packs\\style.neutral");

        var scan = StylePacks.Scan(Path.Combine(dir!, "packs"));

        var pack = Assert.Single(scan.Packs, p => p.Id == "neutral");
        Assert.DoesNotContain(scan.Problems, p => p.Folder.EndsWith("style.neutral", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrWhiteSpace(pack.Name));
        Assert.False(string.IsNullOrWhiteSpace(pack.Description));
        Assert.Contains("theme.json", pack.Files);
        // 給維護者的說明：之後有人要改這份風格時照它做。它也是使用者複製去改的範本
        string notes = File.ReadAllText(Path.Combine(pack.Folder, "README.md"));
        Assert.Contains("## 修改規則", notes);
        Assert.Contains("## 修改紀錄", notes);
        using var theme = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(pack.Folder, "theme.json")));
        Assert.Equal(8, theme.RootElement.GetProperty("dataColors").GetArrayLength());
    }
    /// <summary>AI 每次做頁面都要讀 guide.md，服務每次請求也會掃一遍。大到不合理的要講，不能照讀。</summary>
    [Fact]
    public void A_guide_too_large_to_read_every_time_is_reported() {
        Pack("style.huge", "id: huge\nkind: style\n", new string('x', StylePacks.MaxGuideBytes + 1));

        var scan = StylePacks.Scan(_root);

        Assert.Empty(scan.Packs);
        Assert.Contains(StylePacks.GuideName, Assert.Single(scan.Problems).Reason);
    }

    /// <summary>pack.yaml 只讀單行的「名稱: 值」。多行寫法讀不到內容，但不能把那個符號當成內容顯示出來。</summary>
    [Fact]
    public void A_multi_line_value_is_left_out_and_doubled_quotes_are_read() {
        var m = StylePacks.ReadManifest("id: acme\ndescription: >\n  第一行\n  第二行\nversion: |-\n  1\nname: 'It''s ours'\n");

        Assert.False(m.ContainsKey("description"));
        Assert.False(m.ContainsKey("version"));
        Assert.Equal("It's ours", m["name"]);
    }
}
