using System.Runtime.InteropServices;

namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 使用者是不是「剛剛」在儀表板的「資料保護」頁按了東西：最前面的視窗標題是那一頁，而且幾秒內有鍵盤或滑鼠動作。
        /// 從 API 送來、偽裝成瀏覽器的請求，要剛好碰上使用者正看著那一頁才過得了這一關。
        /// 檢查不過不是拒絕，是退回 Windows 確認視窗 —— 使用者在別的瀏覽器視窗、或系統讀不到前景視窗時，還是按得到「是」。
        /// </summary>
        static class HumanPresence {
            [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);
            [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
            [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

            /// <summary>儀表板在「資料保護」檢視時的頁面標題（PowerBI_Visualizer.html 的 setView 會設），瀏覽器會把它放進視窗標題。</summary>
            public const string DashboardTitleMark = "資料保護 · PBI AI Bridge";
            public const int RecentInputSeconds = 8;

            public static bool AtDashboard(out string why) {
                try {
                    var hwnd = GetForegroundWindow();
                    if (hwnd == IntPtr.Zero) { why = "沒有前景視窗"; return false; }
                    var sb = new System.Text.StringBuilder(512);
                    GetWindowTextW(hwnd, sb, sb.Capacity);
                    string title = sb.ToString();
                    if (!title.Contains(DashboardTitleMark, StringComparison.Ordinal)) {
                        why = $"最前面的視窗不是儀表板的「資料保護」頁，是「{OneLine(title, 60)}」"; return false;
                    }
                    var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                    if (!GetLastInputInfo(ref lii)) { why = "讀不到最近一次輸入的時間"; return false; }
                    uint idleMs = unchecked((uint)Environment.TickCount - lii.dwTime);
                    if (idleMs > RecentInputSeconds * 1000) { why = $"最近 {idleMs / 1000} 秒沒有鍵盤或滑鼠動作"; return false; }
                    why = ""; return true;
                } catch (Exception ex) {
                    why = "無法檢查前景視窗：" + ex.Message; return false;
                }
            }
        }

    }
}
