using System.Collections.Concurrent;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 寫入之前自動留快照的規則：每份開著的模型每 30 分鐘最多一份，每個模型只留最近 10 份自動快照。
    /// 只決定「該不該留」與「哪些可以清掉」，存檔由主機做。人或 AI 自己留的快照永遠不會被清掉。
    /// </summary>
    public static class AutoSnapshot {
        public const int Minutes = 30;
        public const int Keep    = 10;

        /// <summary>自動快照的檔名結尾。自訂標籤只會有文字、數字、底線與連字號，不可能撞到這個加號。</summary>
        public const string Suffix = "+auto";

        static readonly ConcurrentDictionary<string, DateTime> _last = new();

        public static bool Due(string key, DateTime utcNow) =>
            !_last.TryGetValue(key, out var last) || utcNow - last >= TimeSpan.FromMinutes(Minutes);

        /// <summary>剛留了一份（自動或手動都算）。</summary>
        public static void Taken(string key, DateTime utcNow) => _last[key] = utcNow;

        /// <summary>可以清掉的自動快照。檔名以時間開頭，照名稱排就是照時間排。</summary>
        public static IEnumerable<string> Expired(IEnumerable<string> fileNames) => fileNames
            .Where(n => n.EndsWith(Suffix + ".json", StringComparison.Ordinal))
            .OrderByDescending(n => n, StringComparer.Ordinal)
            .Skip(Keep);
    }
}
