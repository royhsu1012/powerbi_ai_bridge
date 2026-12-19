using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>完整重新整理會去資料來源重抓全部資料。種類打錯字時要說不認得，不能自己改成最重的那一種。</summary>
public class RefreshKindTests {
    [Theory]
    [InlineData(null, RefreshType.Full)]
    [InlineData("", RefreshType.Full)]
    [InlineData("Calculate", RefreshType.Calculate)]
    [InlineData("dataOnly", RefreshType.DataOnly)]
    [InlineData("clearvalues", RefreshType.ClearValues)]
    public void Known_kinds_are_read_whatever_the_letter_case(string? text, RefreshType expected) =>
        Assert.Equal(expected, RefreshKinds.Parse(text));

    [Theory]
    [InlineData("calculte")]
    [InlineData("data")]
    [InlineData("all")]
    public void An_unknown_kind_is_refused_instead_of_becoming_a_full_refresh(string text) {
        var ex = Assert.Throws<OpException>(() => RefreshKinds.Parse(text));
        Assert.Contains("calculate", ex.Message);       // 訊息要列出可以用的
    }
}
