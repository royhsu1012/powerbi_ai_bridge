using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 重新整理的種類。沒寫就是完整重新整理；寫了卻不認得的要拒絕，不能自己改成完整的那一種：
    /// 那會去資料來源重抓全部資料，慢，而且可能對正式系統造成負擔。
    /// </summary>
    public static class RefreshKinds {
        static readonly (string Name, RefreshType Type)[] Known = {
            ("full", RefreshType.Full), ("calculate", RefreshType.Calculate), ("dataOnly", RefreshType.DataOnly),
            ("automatic", RefreshType.Automatic), ("add", RefreshType.Add), ("clearValues", RefreshType.ClearValues),
            ("defragment", RefreshType.Defragment)
        };

        public static RefreshType Parse(string? text) {
            if (string.IsNullOrWhiteSpace(text)) return RefreshType.Full;
            string asked = text.Trim();
            foreach (var (name, type) in Known)
                if (name.Equals(asked, StringComparison.OrdinalIgnoreCase)) return type;
            throw new OpException($"❌ 不認得的 RefreshType「{(asked.Length > 30 ? asked[..30] + "…" : asked)}」。可以用的：{string.Join(" / ", Known.Select(k => k.Name))}");
        }
    }
}
