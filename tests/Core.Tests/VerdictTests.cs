using System.Text.RegularExpressions;
using Xunit;
using static PBIBridgeCSharp.Program;

// 通用規則放在 DataGuard 的靜態欄位裡，測試不能同時跑
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PBIBridgeCSharp.Tests;

public class VerdictTests {
    public VerdictTests() {
        DataGuard.Enabled      = true;
        DataGuard.DenyColumns  = new[] { "*customer*", "*accountname*" };
        DataGuard.MoneyColumns = new[] { "*amount*", "*revenue*", "*amt*" };
        DataGuard.AllowColumns = Array.Empty<string>();
        DataGuard.InitPseudonymKey("offline-test");
    }

    public static IEnumerable<object[]> Ids => GuardCases.All.Select(c => new object[] { c.Id });

    /// <summary>和服務查詢時同一個順序：展開定義、掃描、檢查查詢文字、檢查結果欄位。null 表示放行。</summary>
    static string? Violation(GuardCase c) {
        var model    = c.World.Model;
        var policy   = new DataGuard.Policy(c.World.Levels, model);
        var expanded = DataGuard.ExpandDerivations(c.Query, model);
        if (expanded.Incomplete) return "定義沒有展開完";
        var scan = DataGuard.ScanDax(expanded.Text, expanded.DefinitionsFrom, expanded.Boundaries);
        return DataGuard.CheckQuery(scan, policy, model, out _, out _)
            ?? DataGuard.CheckResultColumns(c.Columns, policy, model, out _);
    }

    [Theory, MemberData(nameof(Ids))]
    public void CaseHasExpectedVerdict(string id) {
        var c = GuardCases.All.Single(x => x.Id == id);
        string? violation = Violation(c);
        Assert.True(c.IsBlocked == (violation != null), $"{id}：預期{(c.IsBlocked ? "擋下" : "放行")}，實際是：{violation ?? "放行"}");
    }

    /// <summary>實際的判定一定會寫到輸出資料夾的 verdicts.actual.txt，對不上時拿它和 verdicts.txt 比對。</summary>
    [Fact]
    public void VerdictTableIsCurrent() {
        var actual = GuardCases.All.Select(c => $"{c.Id}\t{(Violation(c) == null ? "allowed" : "blocked")}").ToArray();
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "verdicts.actual.txt"), actual);
        Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "verdicts.txt")), actual);
    }

    [Fact]
    public void CodedColumnIsMaskedWithStableCodes() {
        var world  = World.Probe();
        var policy = new DataGuard.Policy(world.Levels, world.Model);
        Assert.Null(DataGuard.CheckResultColumns(new[] { "probe[probe_pid]", "[s]" }, policy, world.Model, out var mask));
        Assert.Equal(new[] { 0 }, mask);
        var codes = new[] { "alpha", "beta", "gamma" }.Select(v => DataGuard.Pseudonym(v)!).ToArray();
        Assert.All(codes, code => Assert.Matches(new Regex("^ID_[0-9A-F]{10}$"), code));
        Assert.Equal(3, codes.Distinct().Count());
        Assert.Equal(codes[0], DataGuard.Pseudonym("alpha"));
    }

    [Fact]
    public void EngineErrorDoesNotCarryValues() {
        string query = """EVALUATE ROW("n", COUNTROWS(FILTER('probe', VALUE('probe'[probe_pid]) > 0)))""";
        string shown = DataGuard.RedactError("Cannot convert value 'alpha' of type Text to type Number.", query, World.Probe().Model);
        Assert.DoesNotContain("alpha", shown);
    }
}
