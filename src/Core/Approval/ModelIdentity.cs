namespace PBIBridgeCSharp {

    /// <summary>
    /// 一份模型的保護設定存在哪個檔名（Key），以及「這次打開的是不是同一份」（Identity）。
    /// 「關閉整個模型的保護」只對 Identity 相同的模型有效。
    /// </summary>
    public static class ModelIdentity {
        /// <param name="pathKey">完整路徑的代號；不知道路徑是 null。</param>
        /// <param name="name">報表名稱（視窗標題），可能是空的。</param>
        /// <param name="columnTag">模型裡資料行固定代號的雜湊；沒有固定代號是 null。</param>
        /// <param name="opening">這次開啟的 Power BI；關掉再開就不一樣。</param>
        public static (string Key, string Identity) Of(string? pathKey, string name, string? columnTag, string opening) {
            if (pathKey != null) return (pathKey, pathKey);
            if (columnTag != null) {
                var tagged = (name.Length > 0 ? name : "untitled") + "_m" + columnTag;
                return (tagged, tagged);
            }
            if (name.Length == 0) return ("", "");
            // 沒有路徑也沒有固定代號時，每一份新報表都叫「無標題」，光看名稱分不出來（P-049）
            var key = name + "_nopath";
            return (key, key + "@" + opening);
        }
    }
}
