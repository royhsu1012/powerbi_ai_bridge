using System.Text.RegularExpressions;
using Xunit;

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

    /// <summary>所有案例的預期與實際判定，順序就是 verdicts.txt 的順序。</summary>
    static IEnumerable<(string Id, bool Expected, string? Violation)> Verdicts() =>
        GuardCases.All.Select(c => (c.Id, c.IsBlocked, Violation(c)))
            .Concat(GuardCases.Dmv.Select(c => (c.Id, c.IsBlocked, DmvGuard.CheckDmv(c.Query, c.Query, out _, out _) ? null : "DMV 查詢不在允許範圍")));

    [Fact]
    public void EveryCaseHasItsExpectedVerdict() {
        var wrong = Verdicts().Where(v => v.Expected != (v.Violation != null))
            .Select(v => $"{v.Id}：預期{(v.Expected ? "擋下" : "放行")}，實際是：{v.Violation ?? "放行"}");
        Assert.Empty(wrong);
    }

    /// <summary>實際的判定一定會寫到輸出資料夾的 verdicts.actual.txt，對不上時拿它和 verdicts.txt 比對。</summary>
    [Fact]
    public void VerdictTableIsCurrent() {
        var actual = Verdicts().Select(v => $"{v.Id}\t{(v.Violation == null ? "allowed" : "blocked")}").ToArray();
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

    /// <summary>列數上限：註解裡的字不能讓明細查詢拿到彙總的額度。</summary>
    [Fact]
    public void CommentDoesNotMakeAQueryAggregate() {
        Assert.True(DataGuard.IsAggregateQuery("""EVALUATE ROW("n", SUM('Sales'[amount]))"""));
        Assert.False(DataGuard.IsAggregateQuery("""/* EVALUATE ROW(SUM( */ EVALUATE FILTER('Sales', TRUE())"""));
    }

    [Fact]
    public void EngineErrorDoesNotCarryValues() {
        string query = """EVALUATE ROW("n", COUNTROWS(FILTER('probe', VALUE('probe'[probe_pid]) > 0)))""";
        string shown = DataGuard.RedactError("Cannot convert value 'alpha' of type Text to type Number.", query, World.Probe().Model);
        Assert.DoesNotContain("alpha", shown);
    }
}
