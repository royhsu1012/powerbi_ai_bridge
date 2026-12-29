using Xunit;

namespace PBIBridgeCSharp.Tests;

public class AutoSnapshotTests {
    static readonly DateTime Now = new(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FirstWriteAlwaysGetsOne() => Assert.True(AutoSnapshot.Due("never written", Now));

    [Fact]
    public void OnlyOnceInTheInterval() {
        AutoSnapshot.Taken("busy", Now);
        Assert.False(AutoSnapshot.Due("busy", Now.AddMinutes(29)));
        Assert.True(AutoSnapshot.Due("busy", Now.AddMinutes(30)));
    }

    /// <summary>同時開著兩份時，一份剛留過不代表另一份也有。</summary>
    [Fact]
    public void EachModelIsCountedSeparately() {
        AutoSnapshot.Taken("this one", Now);
        Assert.True(AutoSnapshot.Due("another", Now));
    }

    [Fact]
    public void KeepsTheNewestAndNeverTouchesNamedOnes() {
        var automatic = Enumerable.Range(1, 12).Select(d => $"202612{d:00}_090000+auto.json").ToArray();
        var named = new[] { "20261101_090000__before-refactor.json", "20261101_090000__auto.json", "20261101_090000.json" };
        var expired = AutoSnapshot.Expired(automatic.Concat(named).Reverse()).OrderBy(n => n).ToArray();
        Assert.Equal(automatic.Take(2), expired);
    }

    [Fact]
    public void NothingToRemoveUntilThereAreTooMany() =>
        Assert.Empty(AutoSnapshot.Expired(Enumerable.Range(1, AutoSnapshot.Keep).Select(d => $"202612{d:00}_090000+auto.json")));
}
