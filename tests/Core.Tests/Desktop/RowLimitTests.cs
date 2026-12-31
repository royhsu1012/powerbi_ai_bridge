using Xunit;

namespace PBIBridgeCSharp.Tests;

public class RowLimitTests {
    [Theory]
    [InlineData(10_000, true, 50)]      // 保護開著：明講要一萬列也只給上限
    [InlineData(1_000, false, 50)]
    [InlineData(20, true, 20)]          // 要更少就給更少
    public void ProtectionOnNeverExceedsTheCap(int maxRows, bool asked, int expected) =>
        Assert.Equal(expected, QueryRunner.RowLimit(maxRows, asked, cap: 50, allOpen: false));

    [Theory]
    [InlineData(10_000, true, 10_000)]
    [InlineData(1_000, false, 50)]      // 沒有明講要幾列：照舊，不會一次倒出一大堆
    [InlineData(20, true, 20)]
    public void ProtectionOffGivesWhatWasAskedFor(int maxRows, bool asked, int expected) =>
        Assert.Equal(expected, QueryRunner.RowLimit(maxRows, asked, cap: 50, allOpen: true));
}
