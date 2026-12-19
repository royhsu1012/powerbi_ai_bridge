namespace PBIBridgeCSharp {

    /// <summary>一個執行中的 Power BI Desktop 實例（含它專屬的 msmdsrv 連接埠）。</summary>
    public record PbiInstance(
        int     Port,
        int     MsmdsrvPid,
        int     PbiPid,
        string? FilePath,
        string? FileName,
        string? WindowTitle,
        string  Kind          // PBIX / PBIP / Unknown
    ) : IModelTarget {
        // 明確介面實作：/api/instances 直接序列化這個型別，多一個公開屬性就會改變回應
        string IModelTarget.Id => FilePath ?? $"port:{Port}";
        string IModelTarget.DisplayName => FileName ?? "(未命名)";
    }
}
