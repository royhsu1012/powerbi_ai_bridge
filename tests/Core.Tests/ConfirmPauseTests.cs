using Xunit;

namespace PBIBridgeCSharp.Tests;

public class ConfirmPauseTests {
    static readonly DateTime Now = new(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NotPausedUntilStarted() => Assert.Null(ConfirmPause.Until("never", Now));

    [Fact]
    public void EndsByItself() {
        ConfirmPause.Start("ends", 15, Now);
        Assert.Equal(Now.AddMinutes(15), ConfirmPause.Until("ends", Now.AddMinutes(14)));
        Assert.Null(ConfirmPause.Until("ends", Now.AddMinutes(15)));
    }

    /// <summary>暫停只對按的那一份 Power BI 有效，同時開著的另一份照樣要確認。</summary>
    [Fact]
    public void AppliesToOneInstanceOnly() {
        ConfirmPause.Start("this one", 30, Now);
        Assert.Null(ConfirmPause.Until("another", Now));
    }

    [Fact]
    public void StopTakesEffectAtOnce() {
        ConfirmPause.Start("stopped", 60, Now);
        Assert.True(ConfirmPause.Stop("stopped", Now));
        Assert.Null(ConfirmPause.Until("stopped", Now));
        Assert.False(ConfirmPause.Stop("stopped", Now));
    }

    /// <summary>沒有時限的不會自己結束，但關掉立刻生效。</summary>
    [Fact]
    public void NoLimitLastsUntilStopped() {
        ConfirmPause.Start("no limit", ConfirmPause.NoLimit, Now);
        Assert.Equal(ConfirmPause.NoEnd, ConfirmPause.Until("no limit", Now.AddYears(1)));
        Assert.Equal("沒有時限", ConfirmPause.Describe(ConfirmPause.NoEnd));
        Assert.True(ConfirmPause.Stop("no limit", Now.AddYears(1)));
        Assert.Null(ConfirmPause.Until("no limit", Now.AddYears(1)));
    }

    /// <summary>有時限的到了就結束，不會自動續。</summary>
    [Fact]
    public void AnHourIsNotRenewed() {
        ConfirmPause.Start("hour", 60, Now);
        Assert.Null(ConfirmPause.Until("hour", Now.AddMinutes(60)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(-15)]
    [InlineData(61)]
    [InlineData(1440)]
    public void OnlyTheOfferedLengths(int minutes) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ConfirmPause.Start("length", minutes, Now));
}
