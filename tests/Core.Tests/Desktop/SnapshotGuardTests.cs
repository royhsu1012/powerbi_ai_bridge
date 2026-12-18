using Xunit;
using Field = PBIBridgeCSharp.ReportPages.FieldRef;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// 截圖之前的檢查。截圖會把畫面上的值原樣交給 AI，所以那一塊只要用到不是「開放」的欄位就不能直接截。
/// 這裡測兩段：從報表檔讀出用到的欄位，以及判斷哪些受限。
/// </summary>
public class SnapshotGuardTests : IDisposable {

    readonly string _root = Path.Combine(Path.GetTempPath(), "pbi-bridge-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    // ── 哪些欄位受限 ─────────────────────────────────────────────────────

    static List<string> Restricted(World world, params Field[] fields) {
        var policy = new DataGuard.Policy(world.Levels, world.Model);
        var list = SnapshotGuard.Restricted(fields, world.Model, policy, out bool incomplete);
        Assert.False(incomplete);
        return list;
    }

    [Fact]
    public void A_visual_that_only_uses_open_columns_needs_no_confirmation() =>
        Assert.Empty(Restricted(World.Probe(), new Field("Column", "probe", "probe_grp")));

    [Fact]
    public void A_restricted_column_shown_directly_is_listed() {
        var list = Restricted(World.Probe(), new Field("Column", "probe", "probe_grp"), new Field("Column", "probe", "probe_pid"));
        Assert.Contains(list, m => m.Contains("probe_pid"));
        Assert.DoesNotContain(list, m => m.Contains("probe_grp"));
    }

    [Fact]
    public void A_restricted_column_hidden_inside_a_measure_is_listed() {
        var world = World.Probe().Measure("Biggest", "MAX(probe[probe_pid])");
        var list = Restricted(world, new Field("Measure", "probe", "Biggest"));
        Assert.Contains(list, m => m.Contains("probe_pid"));
    }

    [Fact]
    public void An_aggregate_of_an_aggregate_only_column_still_needs_confirmation() {
        // 查詢可以彙總這種欄位，截圖不行：圖上的數字遮不掉，規則照計畫寫的「用到受限欄位就詢問」
        var world = World.Probe().Measure("Total", "SUM(probe[probe_val])");
        Assert.Contains(Restricted(world, new Field("Measure", "probe", "Total")), m => m.Contains("probe_val"));
    }

    [Fact]
    public void A_hierarchy_cannot_be_checked_so_it_is_listed() =>
        Assert.Contains(Restricted(World.Probe(), new Field("Hierarchy", "probe", "Calendar")), m => m.Contains("Calendar"));

    [Fact]
    public void Names_with_quotes_and_brackets_are_escaped_in_the_probe() {
        string probe = SnapshotGuard.ProbeQuery(new[] { new Field("Column", "It's", "a]b"), new Field("Measure", "T", "M") });
        Assert.Equal("EVALUATE SUMMARIZECOLUMNS('It''s'[a]]b], \"m1\", 'T'[M])", probe);
    }

    // ── 從報表檔讀出用到的欄位 ───────────────────────────────────────────

    const string ColumnGrp = "{\"Column\":{\"Expression\":{\"SourceRef\":{\"Entity\":\"probe\"}},\"Property\":\"probe_grp\"}}";
    const string ColumnPid = "{\"Column\":{\"Expression\":{\"SourceRef\":{\"Entity\":\"probe\"}},\"Property\":\"probe_pid\"}}";
    const string MeasureM  = "{\"Measure\":{\"Expression\":{\"SourceRef\":{\"Entity\":\"probe\"}},\"Property\":\"Total\"}}";

    ReportPages.Page NewPage(string id = "page1", string name = "Overview") {
        string dir = Path.Combine(_root, "pages", id);
        Directory.CreateDirectory(Path.Combine(dir, "visuals"));
        File.WriteAllText(Path.Combine(dir, "page.json"), "{\"name\":\"" + id + "\",\"displayName\":\"" + name + "\"}");
        return new ReportPages.Page(id, name, dir);
    }

    void AddVisual(ReportPages.Page page, string name, double y, string body, bool grouped = false) {
        string dir = Path.Combine(page.Folder, "visuals", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "visual.json"),
            "{\"name\":\"" + name + "\",\"position\":{\"x\":0,\"y\":" + y + ",\"width\":100,\"height\":100}"
          + (grouped ? ",\"parentGroupName\":\"g1\"" : "") + ",\"visual\":" + body + "}");
    }

    [Fact]
    public void Fields_come_from_projections_aggregations_and_filters() {
        var page = NewPage();
        AddVisual(page, "v1", 0, "{\"query\":{\"queryState\":{\"Category\":{\"projections\":[{\"field\":" + ColumnGrp + "}]},"
            + "\"Y\":{\"projections\":[{\"field\":" + MeasureM + "},{\"field\":{\"Aggregation\":{\"Expression\":" + ColumnPid + ",\"Function\":0}}}]}}}}");
        var usage = ReportPages.FieldsIn(page);
        Assert.Empty(usage.Unreadable);
        Assert.Equal(new[] { "Column:probe_grp", "Column:probe_pid", "Measure:Total" },
                     usage.Fields.Select(f => f.Kind + ":" + f.Name).OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void A_filter_that_uses_an_alias_is_resolved_through_its_from_list() {
        var page = NewPage();
        AddVisual(page, "v1", 0, "{\"filter\":{\"From\":[{\"Name\":\"p\",\"Entity\":\"probe\",\"Type\":0}],"
            + "\"Where\":[{\"Condition\":{\"In\":{\"Expressions\":[{\"Column\":{\"Expression\":{\"SourceRef\":{\"Source\":\"p\"}},\"Property\":\"probe_pid\"}}]}}}]}}");
        var usage = ReportPages.FieldsIn(page);
        Assert.Empty(usage.Unreadable);
        Assert.Equal(new Field("Column", "probe", "probe_pid"), Assert.Single(usage.Fields));
    }

    [Fact]
    public void A_reference_that_points_nowhere_makes_the_visual_unreadable() {
        var page = NewPage();
        AddVisual(page, "v1", 0, "{\"x\":{\"Column\":{\"Expression\":{\"SourceRef\":{\"Source\":\"nobody\"}},\"Property\":\"probe_pid\"}}}");
        Assert.Equal(new[] { "v1" }, ReportPages.FieldsIn(page).Unreadable);
    }

    [Fact]
    public void A_broken_file_makes_the_visual_unreadable() {
        var page = NewPage();
        Directory.CreateDirectory(Path.Combine(page.Folder, "visuals", "bad"));
        File.WriteAllText(Path.Combine(page.Folder, "visuals", "bad", "visual.json"), "{ not json");
        Assert.Equal(new[] { "bad" }, ReportPages.FieldsIn(page).Unreadable);
    }

    // 2026-12-18 實測（P-031）：Power BI 照螢幕上的位置裁圖。指定的範圍不在畫面上時，裁到的是別的地方。
    // 所以不管截哪一塊，檢查的都是整頁。
    [Fact]
    public void Every_visual_on_the_page_counts_whichever_part_is_captured() {
        var page = NewPage();
        AddVisual(page, "top", 0, "{\"f\":" + ColumnGrp + "}");
        AddVisual(page, "bottom", 500, "{\"f\":" + ColumnPid + "}");
        AddVisual(page, "inGroup", 900, "{\"f\":" + MeasureM + "}", grouped: true);
        var usage = ReportPages.FieldsIn(page);
        Assert.Equal(3, usage.Visuals);
        Assert.Contains(usage.Fields, f => f.Name == "probe_pid");
    }

    // 裁錯的時候圖裡可能是篩選窗格：頁面層級與報表層級的篩選條件也要算
    [Fact]
    public void Page_filters_and_report_filters_count_too() {
        var page = NewPage();
        File.WriteAllText(Path.Combine(page.Folder, "page.json"),
            "{\"name\":\"page1\",\"displayName\":\"Overview\",\"filterConfig\":{\"filters\":[{\"field\":" + ColumnPid + "}]}}");
        File.WriteAllText(Path.Combine(_root, "report.json"), "{\"filterConfig\":{\"filters\":[{\"field\":" + MeasureM + "}]}}");
        var usage = ReportPages.FieldsIn(page);
        Assert.Contains(usage.Fields, f => f.Name == "probe_pid");
        Assert.Contains(usage.Fields, f => f.Name == "Total");
        Assert.Empty(usage.Unreadable);
    }

    [Fact]
    public void A_broken_report_file_makes_the_check_fail_closed() {
        var page = NewPage();
        File.WriteAllText(Path.Combine(_root, "report.json"), "{ not json");
        Assert.Equal(new[] { "report.json" }, ReportPages.FieldsIn(page).Unreadable);
    }

    [Fact]
    public void The_fingerprint_changes_when_a_visual_or_the_report_file_changes() {
        var page = NewPage();
        AddVisual(page, "top", 0, "{\"f\":" + ColumnGrp + "}");
        string before = ReportPages.FieldsIn(page).Fingerprint;
        Assert.Equal(before, ReportPages.FieldsIn(page).Fingerprint);
        AddVisual(page, "top", 0, "{\"f\":" + ColumnPid + "}");
        string changed = ReportPages.FieldsIn(page).Fingerprint;
        Assert.NotEqual(before, changed);
        File.WriteAllText(Path.Combine(_root, "report.json"), "{\"filterConfig\":{}}");
        Assert.NotEqual(changed, ReportPages.FieldsIn(page).Fingerprint);
    }

    [Fact]
    public void A_page_is_found_by_id_or_by_display_name() {
        NewPage("page1", "Overview");
        NewPage("page2", "Detail");
        string pages = Path.Combine(_root, "pages");
        Assert.Equal("page2", ReportPages.FindPage(pages, "PAGE2").Id);
        Assert.Equal("page1", ReportPages.FindPage(pages, " overview ").Id);
        Assert.Equal(404, Assert.Throws<OpException>(() => ReportPages.FindPage(pages, "Nope")).StatusCode);
    }

    [Fact]
    public void Two_pages_with_the_same_name_must_be_picked_by_id() {
        NewPage("page1", "Same");
        NewPage("page2", "Same");
        var ex = Assert.Throws<OpException>(() => ReportPages.FindPage(Path.Combine(_root, "pages"), "Same"));
        Assert.Contains("page1", ex.Message);
    }

    [Fact]
    public void A_visual_gives_its_own_region_and_odd_names_are_refused() {
        var page = NewPage();
        AddVisual(page, "v1", 300, "{}");
        Assert.Equal(new DesktopBridge.Region(0, 300, 100, 100), ReportPages.VisualRegion(page, "v1"));
        Assert.Equal(404, Assert.Throws<OpException>(() => ReportPages.VisualRegion(page, @"..\v1")).StatusCode);
        Assert.Equal(404, Assert.Throws<OpException>(() => ReportPages.VisualRegion(page, "missing")).StatusCode);
    }
}
