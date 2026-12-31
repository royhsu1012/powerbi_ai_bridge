using System.Collections.Concurrent;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 使用者在儀表板按的「暫停確認」：一段時間內，改寫 Power Query 不再每次跳確認視窗。
    /// 只記在記憶體裡、綁著開著的那一份 Power BI：時間到、服務重啟或關掉 Power BI 就失效。
    /// 只管 Power Query 這一種確認；放寬等級、放行查詢與截圖不看這裡。
    /// </summary>
    public static class ConfirmPause {
        /// <summary>可以選的長度。只收這幾個值，沒有「一直暫停」。</summary>
        public static readonly int[] Minutes = { 15, 30, 60 };

        static readonly ConcurrentDictionary<string, DateTime> _until = new();

        public static DateTime Start(string key, int minutes, DateTime utcNow) {
            if (!Minutes.Contains(minutes)) throw new ArgumentOutOfRangeException(nameof(minutes));
            return _until[key] = utcNow.AddMinutes(minutes);
        }

        /// <summary>立刻恢復確認。回傳原本是不是暫停中。</summary>
        public static bool Stop(string key, DateTime utcNow) => _until.TryRemove(key, out var until) && utcNow < until;

        /// <summary>暫停到什麼時候（UTC）；沒有暫停或已經到期是 null。</summary>
        public static DateTime? Until(string key, DateTime utcNow) =>
            _until.TryGetValue(key, out var until) && utcNow < until ? until : null;
    }
}
