using Microsoft.AnalysisServices.AdomdClient;

namespace PBIBridgeCSharp {

    /// <summary>
    /// Power BI 自己的查詢跑完了沒有。截圖之前用：視覺的查詢還在跑，那一塊就還沒畫出來，
    /// 而圖的大小看不出來（P-034）。只讀每個工作階段的狀態與時間，不讀查詢的文字。
    /// </summary>
    public static class EngineActivity {

        /// <summary>一個工作階段最近一次指令的開始與結束時間。End 是 null 代表引擎沒有給結束時間。</summary>
        public sealed record Session(string? Id, int Status, DateTime? Start, DateTime? End, long Commands);

        /// <summary>Busy 是 null 代表問不到。</summary>
        public sealed record Reading(bool? Busy, IReadOnlyList<Session> Sessions, string? Self);

        const string Query = "SELECT SESSION_ID, SESSION_STATUS, SESSION_LAST_COMMAND_START_TIME, SESSION_LAST_COMMAND_END_TIME, "
                           + "SESSION_COMMAND_COUNT FROM $SYSTEM.DISCOVER_SESSIONS";

        /// <summary>多久以前開始的指令還算「這一次畫面的查詢」。更早開始而一直沒結束的，是長期開著的連線。</summary>
        const double RecentSeconds = 120;

        /// <summary>除了自己這條連線以外，有沒有查詢正在跑。問不到回 null。</summary>
        public static bool? Busy(int port) => Read(port).Busy;

        public static Reading Read(int port) {
            try {
                using var gate = ModelGate.EnterGate(port, write: false);
                using var conn = new AdomdConnection($"Data Source=localhost:{port};");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = Query;
                var sessions = new List<Session>();
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read())
                        sessions.Add(new Session(Convert.ToString(reader.GetValue(0)), (int)Number(reader.GetValue(1)),
                                                 Time(reader.GetValue(2)), Time(reader.GetValue(3)), Number(reader.GetValue(4))));
                return new Reading(AnyOtherRunning(sessions, conn.SessionID), sessions, conn.SessionID);
            } catch (Exception ex) when (ex is AdomdException or InvalidOperationException or FormatException
                                             or InvalidCastException or OverflowException or IOException) {
                return new Reading(null, Array.Empty<Session>(), null);
            }
        }

        static DateTime? Time(object? value) => value is DateTime t && t.Year > 1900 ? t : null;
        static long Number(object? value) => value == null || value is DBNull ? 0 : Convert.ToInt64(value);

        static bool Running(Session s) => s.Start != null && (s.End == null || s.End < s.Start);

        /// <summary>問這句話的連線：認得出代號就用代號，認不出來時是最新開始的那一個（它正在跑這句查詢）。</summary>
        static Session? Asking(IReadOnlyList<Session> sessions, string? self) =>
            sessions.FirstOrDefault(s => !string.IsNullOrEmpty(self) && string.Equals(s.Id, self, StringComparison.OrdinalIgnoreCase))
            ?? sessions.Where(s => s.Start != null).OrderByDescending(s => s.Start).FirstOrDefault();

        /// <summary>
        /// 2026-12-18 實測：狀態欄位在 Power BI 閒著的時候也有別的工作階段是 1，分不出「連線開著」和「查詢正在跑」（P-035）。
        /// 所以看時間：最近一次指令開始之後還沒結束，而且是最近才開始的，才算查詢在跑。
        /// 「現在」用問這句話的連線自己的開始時間，不用這台電腦的時鐘。
        /// </summary>
        public static bool AnyOtherRunning(IReadOnlyList<Session> sessions, string? self) {
            var me = Asking(sessions, self);
            if (me?.Start == null) return false;
            foreach (var s in sessions)
                if (!ReferenceEquals(s, me) && Running(s) && (me.Start.Value - s.Start!.Value).TotalSeconds <= RecentSeconds)
                    return true;
            return false;
        }

        /// <summary>核對用：每個工作階段一行，只有數字。</summary>
        public static List<string> Describe(Reading reading) {
            var me = Asking(reading.Sessions, reading.Self);
            var lines = new List<string>();
            foreach (var s in reading.Sessions.Take(40)) {
                string age(DateTime? t) => t == null || me?.Start == null ? "?" : $"{(me.Start.Value - t.Value).TotalSeconds:0.0}";
                lines.Add($"{(ReferenceEquals(s, me) ? "self " : "other")} status={s.Status} running={(Running(s) ? 1 : 0)} "
                        + $"startAgo={age(s.Start)} endAgo={age(s.End)} commands={s.Commands}");
            }
            return lines;
        }
    }
}
