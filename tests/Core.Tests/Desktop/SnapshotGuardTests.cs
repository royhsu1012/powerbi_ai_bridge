using Xunit;
using Field = PBIBridgeCSharp.ReportPages.FieldRef;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// 截圖之前的檢查。截圖會把畫面上的值原樣交給 AI，所以那一頁只要會顯示受限欄位的內容就不能直接截。
/// 這裡測兩段：從報表檔讀出用到的欄位，以及判斷哪些受限。
/// </summary>
public class SnapshotGuardTests : IDisposable {

    readonly string _root = Path.Combine(Path.GetTempPath(), "pbi-bridge-tests-" + Guid.NewGuid().ToString("N"));

    // 量值照查詢的規則判斷，那一段在保護關閉時一律放行，所以這裡要先開
    public SnapshotGuardTests() { DataGuard.Enabled = true; }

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

    // 2026-12-18 使用者決定：量值照查詢的規則判斷。只是計數或彙總的量值，圖上顯示的是查詢本來就查得到的數字，不用問。
    [Fact]
    public void A_measure_that_only_aggregates_needs_no_confirmation() {
        var world = World.Probe().Measure("Total", "SUM(probe[probe_val])");
        Assert.Empty(Restricted(world, new Field("Column", "probe", "probe_grp"), new Field("Measure", "probe", "Total")));
    }

    [Fact]
    public void A_measure_that_only_counts_needs_no_confirmation() {
        var world = World.Probe(pid: DataGuard.Level.CountOnly).Measure("Customers", "DISTINCTCOUNT(probe[probe_pid])");
        Assert.Empty(Restricted(world, new Field("Measure", "probe", "Customers")));
    }

    [Fact]
    public void A_measure_that_takes_a_value_out_of_a_count_only_column_is_listed() {
        var world = World.Probe(pid: DataGuard.Level.CountOnly).Measure("AnyOne", "MAX(probe[probe_pid])");
        Assert.Contains(Restricted(world, new Field("Measure", "probe", "AnyOne")), m => m.Contains("probe_pid"));
    }

    // 直接放進視覺的欄位，從檔案看不出畫面上是逐列還是彙總：照舊要問
    [Fact]
    public void The_same_column_shown_directly_still_needs_confirmation() {
        var world = World.Probe().Measure("Total", "SUM(probe[probe_val])");
        var list = Restricted(world, new Field("Column", "probe", "probe_val"), new Field("Measure", "probe", "Total"));
        Assert.Contains(list, m => m.Contains("probe_val"));
    }

    [Fact]
    public void A_calculated_column_built_from_a_restricted_column_still_needs_confirmation() {
        var world = World.Probe().CalcColumn("probe", "Tag", "probe[probe_pid] & \"-x\"");
        Assert.Contains(Restricted(world, new Field("Column", "probe", "Tag")), m => m.Contains("probe_pid"));
    }

    // 實機遇到的狀況：定義裡引用的是整張表，沒有指名任何受限欄位。表裡有受限欄位不等於畫面上看得到它
    [Fact]
    public void Counting_the_rows_of_a_table_that_has_restricted_columns_needs_no_confirmation() {
        var world = World.Probe().Measure("Rows", "COUNTROWS(probe)");
        Assert.Empty(Restricted(world, new Field("Measure", "probe", "Rows")));
    }

    [Fact]
    public void A_calculated_column_that_only_aggregates_over_the_table_needs_no_confirmation() {
        var world = World.Probe().CalcColumn("probe", "Band",
            "IF(CALCULATE(SUM(probe[probe_val]), ALLEXCEPT(probe, probe[probe_grp])) > 0, \"high\", \"low\")");
        Assert.Empty(Restricted(world, new Field("Column", "probe", "Band")));
    }

    // 查詢可以拿「換成代號」的欄位當分組鍵，因為結果會換成代號。圖上換不了，所以直接放上去的欄位自己必須是開放
    [Fact]
    public void A_code_column_shown_directly_needs_confirmation_although_a_query_may_group_by_it() {
        var list = Restricted(World.Probe(), new Field("Column", "probe", "probe_pid"));
        Assert.Contains(list, m => m.Contains("probe_pid"));
    }

    [Fact]
    public void A_measure_that_shows_content_does_not_hide_behind_one_that_only_aggregates() {
        var world = World.Probe().Measure("Total", "SUM(probe[probe_val])").Measure("Biggest", "MAX(probe[probe_pid])");
        var list = Restricted(world, new Field("Measure", "probe", "Total"), new Field("Measure", "probe", "Biggest"));
        Assert.Contains(list, m => m.Contains("probe_pid"));
        Assert.DoesNotContain(list, m => m.Contains("probe_val"));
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
