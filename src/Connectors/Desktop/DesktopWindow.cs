using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PBIBridgeCSharp {

    /// <summary>
    /// Power BI 視窗的狀態決定截一張圖要多久（P-038，2026-12-19 實測）：
    /// 看得到時約 0.2 秒；被其他視窗蓋住約 3.5 秒；縮到最小約 10 秒，常常逾時。
    /// 這裡只還原視窗、調整前後順序，不搶焦點：使用者正在別的視窗打字時，按鍵不會跑進 Power BI。
    /// </summary>
    public static class DesktopWindow {

        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        const int  ShowNoActivate = 4;
        const uint NoSize = 0x0001, NoMove = 0x0002, NoActivate = 0x0010;
        static readonly IntPtr TopMost = new(-1), NotTopMost = new(-2);

        /// <summary>放到最上面之前的狀態，PutBack 用。</summary>
        public sealed record Raised(IntPtr Window, IntPtr Front);

        static IntPtr Handle(int pid) {
            try { using var p = Process.GetProcessById(pid); return p.MainWindowHandle; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return IntPtr.Zero; }
        }

        /// <summary>找不到視窗回 null。</summary>
        public static bool? IsMinimized(int pid) {
            IntPtr h = Handle(pid);
            return h == IntPtr.Zero ? null : IsIconic(h);
        }

        /// <summary>縮到最小就還原。true：原本縮小、已還原；false：本來就沒有縮小；null：找不到視窗，或還原不了。</summary>
        public static async Task<bool?> RestoreAsync(int pid) {
            IntPtr h = Handle(pid);
            if (h == IntPtr.Zero) return null;
            if (!IsIconic(h)) return false;
            ShowWindow(h, ShowNoActivate);
            for (int i = 0; i < 15 && IsIconic(h); i++) await Task.Delay(100);
            return IsIconic(h) ? null : true;
        }

        /// <summary>把視窗放到最上面，讓它真的被畫出來。已經在最前面，或做不到，回 null。</summary>
        public static Raised? Raise(int pid) {
            IntPtr h = Handle(pid);
            if (h == IntPtr.Zero) return null;
            IntPtr front = GetForegroundWindow();
            if (front == h) return null;
            return SetWindowPos(h, TopMost, 0, 0, 0, 0, NoMove | NoSize | NoActivate) ? new Raised(h, front) : null;
        }

        /// <summary>放回原本在最前面的那個視窗後面。</summary>
        public static void PutBack(Raised? raised) {
            if (raised == null) return;
            SetWindowPos(raised.Window, NotTopMost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
            if (raised.Front != IntPtr.Zero)
                SetWindowPos(raised.Window, raised.Front, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
        }
    }
}
