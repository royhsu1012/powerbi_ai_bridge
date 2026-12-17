namespace PBIBridgeCSharp {

    /// <summary>
    /// 一份可以操作的模型。現在只有執行中的 Power BI Desktop，之後還有 PBIP 資料夾與 Fabric 工作區，
    /// 所以這裡不出現連接埠、行程或檔案路徑。
    /// </summary>
    public interface IModelTarget {
        string Id { get; }
        string DisplayName { get; }
    }
}
