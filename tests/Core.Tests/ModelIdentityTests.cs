using Xunit;

namespace PBIBridgeCSharp.Tests;

public class ModelIdentityTests {
    /// <summary>還沒存檔的新報表都叫「無標題」：關掉一份的保護，不能連下一份也沒有保護（P-049）。</summary>
    [Fact]
    public void UnsavedReportsAreOnlyTheSameWhileOpen() {
        var first  = ModelIdentity.Of(null, "無標題", null, "100:5001");
        var second = ModelIdentity.Of(null, "無標題", null, "200:5002");
        Assert.NotEqual(first.Identity, second.Identity);
        Assert.Equal(first, ModelIdentity.Of(null, "無標題", null, "100:5001"));
    }

    /// <summary>修正之前存下來的紀錄沒有記是哪一次開啟，一律不算數。</summary>
    [Fact]
    public void RecordsFromBeforeTheFixDoNotMatch() =>
        Assert.NotEqual("無標題_nopath", ModelIdentity.Of(null, "無標題", null, "100:5001").Identity);

    [Fact]
    public void KnownPathOrColumnTagsSurviveReopening() {
        Assert.Equal(ModelIdentity.Of("sales_AB12", "sales", "cd", "100:5001"), ModelIdentity.Of("sales_AB12", "sales", "ef", "200:5002"));
        Assert.Equal(ModelIdentity.Of(null, "sales", "cd", "100:5001"), ModelIdentity.Of(null, "sales", "cd", "200:5002"));
        Assert.NotEqual(ModelIdentity.Of(null, "無標題", "cd", "100:5001").Identity, ModelIdentity.Of(null, "無標題", "ef", "100:5001").Identity);
    }

    /// <summary>檔名不變：逐欄設定照舊存得進去、讀得回來。</summary>
    [Fact]
    public void KeysAreUnchanged() {
        Assert.Equal("sales_AB12", ModelIdentity.Of("sales_AB12", "sales", "cd", "1:1").Key);
        Assert.Equal("sales_mcd", ModelIdentity.Of(null, "sales", "cd", "1:1").Key);
        Assert.Equal("untitled_mcd", ModelIdentity.Of(null, "", "cd", "1:1").Key);
        Assert.Equal("無標題_nopath", ModelIdentity.Of(null, "無標題", null, "1:1").Key);
        Assert.Equal(("", ""), ModelIdentity.Of(null, "", null, "1:1"));
    }
}
