using Microsoft.AnalysisServices.AdomdClient;

namespace PBIBridgeCSharp {

    /// <summary>
    /// Power BI 自己的查詢跑完了沒有。截圖之前用：視覺的查詢還在跑，那一塊就還沒畫出來，
    /// 而圖的大小看不出來（P-034）。只讀每個工作階段「有沒有指令在跑」，不讀查詢的文字。
    /// </summary>
    public static class EngineActivity {

        /// <summary>除了自己這條連線以外，有沒有工作階段正在執行指令。問不到回 null。</summary>
        public static bool? Busy(int port) {
            try {
                using var gate = ModelGate.EnterGate(port, write: false);
                using var conn = new AdomdConnection($"Data Source=localhost:{port};");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT SESSION_ID, SESSION_STATUS FROM $SYSTEM.DISCOVER_SESSIONS";
                var sessions = new List<(string? Id, int Status)>();
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read())
                        sessions.Add((Convert.ToString(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1))));
                return AnyOtherActive(sessions, conn.SessionID);
            } catch (Exception ex) when (ex is AdomdException or InvalidOperationException or FormatException or InvalidCastException or IOException) {
                return null;
            }
        }

        /// <summary>
        /// 狀態 1 是有指令在跑。問這句話的連線自己也在跑：認得出自己就不算它；
        /// 認不出來時，要有兩個以上在跑才算別人在忙，不然每一次都會把自己當成別人。
        /// </summary>
        public static bool AnyOtherActive(IEnumerable<(string? Id, int Status)> sessions, string? self) {
            int others = 0, all = 0;
            bool found = false;
            foreach (var (id, status) in sessions) {
                bool mine = !string.IsNullOrEmpty(self) && string.Equals(id, self, StringComparison.OrdinalIgnoreCase);
                found |= mine;
                if (status != 1) continue;
                all++;
                if (!mine) others++;
            }
            return found ? others > 0 : all > 1;
        }
    }
}
