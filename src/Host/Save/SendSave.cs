using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PBIBridgeCSharp {

    partial class Program {

        // Win32：把視窗搶到前景並送出按鍵。
        // ⚠️ WScript.Shell 的 AppActivate 在這裡行不通 —— 背景服務沒有前景權限，
        //    必須先 AttachThreadInput 到目前前景視窗的執行緒才能繞過 Windows 的前景鎖。
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        const int SW_RESTORE = 9;
        const byte VK_CONTROL = 0x11, VK_S = 0x53;
        const uint KEYEVENTF_KEYUP = 0x0002;

        static bool ForceForeground(IntPtr hWnd) {
            if (IsIconic(hWnd)) { ShowWindow(hWnd, SW_RESTORE); Thread.Sleep(300); }

            IntPtr fg = GetForegroundWindow();
            if (fg == hWnd) return true;

            uint fgThread  = GetWindowThreadProcessId(fg, out _);
            uint curThread = GetCurrentThreadId();
            bool attached = false;
            if (fgThread != 0 && fgThread != curThread)
                attached = AttachThreadInput(curThread, fgThread, true);
            try {
                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);
            } finally {
                if (attached) AttachThreadInput(curThread, fgThread, false);
            }
            Thread.Sleep(400);
            return GetForegroundWindow() == hWnd;
        }

        /// <summary>對指定的 PBI Desktop 行程送出 Ctrl+S。pid 必須是解析到的那個實例，不能隨便抓一個。</summary>
        static async Task<string> SendCtrlS(int pbiPid) {
            Process proc;
            try { proc = Process.GetProcessById(pbiPid); } catch { return "not_running"; }
            if (proc.MainWindowHandle == IntPtr.Zero) return "not_running";

            if (!ForceForeground(proc.MainWindowHandle)) return "activate_failed";

            keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
            keybd_event(VK_S,       0, 0, UIntPtr.Zero);
            await Task.Delay(60);
            keybd_event(VK_S,       0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            return "sent";
        }

    }
}
