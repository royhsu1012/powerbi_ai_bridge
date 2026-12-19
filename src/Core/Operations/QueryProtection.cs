namespace PBIBridgeCSharp {

    /// <summary>查詢要套用的保護設定，由主機讀設定檔後交給連接層。Problem 不是 null 時一律擋下查詢。</summary>
    public sealed record QueryProtection(Dictionary<string, DataGuard.Level>? Levels, bool AllOpen, string? Problem);
}
