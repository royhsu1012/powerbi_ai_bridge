using System.Runtime.InteropServices;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 請使用者本人確認
        // =====================================================================

        /// <summary>
        /// 由服務自己跳出一個 Windows 確認視窗，使用者按「是」才繼續。
        ///
        /// 為什麼需要：設定端點與 AI 用的是同一把 API 金鑰 —— 只靠金鑰的話，AI 可以自己呼叫端點放寬保護。
        /// 確認視窗是服務行程自己畫的，內容由伺服器決定（列出到底要改什麼），按鈕只有坐在電腦前的人按得到。
        /// 不用「把一組代碼貼到某處」的做法，是因為代碼可以被轉手：使用者把它貼給 AI，同意的就不是他親眼看到的那件事。
        ///
        /// 三種情況會用到：放寬逐欄設定、放行單一句被擋下的查詢、經由 API 改寫 Power Query。
        ///
        /// 預設按鈕是「否」，一段時間沒回應也算否。被拒絕之後短時間內不再詢問，免得被連續跳出的視窗疲勞轟炸到按下去。
        /// 視窗蓋在最上層，但不主動搶鍵盤焦點（沒有 MB_SETFOREGROUND）：Yes/No 訊息方塊按 Y 就是「是」，
        /// 搶到焦點的話，使用者正在別處打的字會落進來，剛好打到 y 就等於同意。同意必須是看過內容之後動手點的。
        /// </summary>
        static class HumanConfirm {
            [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxTimeoutW")]
            static extern int MessageBoxTimeoutW(IntPtr hWnd, string text, string caption, uint type, ushort langId, uint ms);

            const uint MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_DEFBUTTON2 = 0x100,
                       MB_SYSTEMMODAL = 0x1000, MB_TOPMOST = 0x40000;
            const int IDYES = 6, IDTIMEOUT = 32000;
            public const int TimeoutSeconds  = 120;
            public const int CooldownSeconds = 30;

            public enum Answer { Yes, No, Timeout, Busy, CoolingDown, Unavailable }

            static readonly SemaphoreSlim _one = new(1, 1);
            static DateTime _refuseUntil = DateTime.MinValue;

            public static async Task<Answer> AskAsync(string caption, string text) {
                if (DateTime.UtcNow < _refuseUntil) return Answer.CoolingDown;
                if (!await _one.WaitAsync(0)) return Answer.Busy;
                try {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 🔐 等待使用者在確認視窗回答（{TimeoutSeconds} 秒內沒回應視為「否」）…");
                    int r = await Task.Run(() => {
                        uint flags = MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SYSTEMMODAL | MB_TOPMOST;
                        try { return MessageBoxTimeoutW(IntPtr.Zero, text, caption, flags, 0, (uint)TimeoutSeconds * 1000); }
                        // 沒有這個進入點的系統就不問（回 0 → Unavailable）。退回沒有計時的 MessageBoxW 的話，
                        // 沒人回答時視窗永遠不關，之後每一次確認都會得到「已經有一個視窗開著」
                        catch (EntryPointNotFoundException) { return 0; }
                    });
                    if (r == IDYES) { Console.WriteLine("   使用者按了「是」"); return Answer.Yes; }
                    _refuseUntil = DateTime.UtcNow.AddSeconds(CooldownSeconds);
                    var answer = r == IDTIMEOUT ? Answer.Timeout : r == 0 ? Answer.Unavailable : Answer.No;
                    Console.WriteLine($"   沒有同意（{answer}）");
                    return answer;
                } finally {
                    _one.Release();
                }
            }

            /// <summary>為什麼沒有獲得同意。只講原因；「所以什麼沒有發生」由呼叫端接在後面。</summary>
            public static string Explain(Answer a) => a switch {
                Answer.No          => "你在確認視窗選了「否」。",
                Answer.Timeout     => $"確認視窗 {TimeoutSeconds} 秒內沒有人回答，當成「否」。視窗可能在另一個螢幕，或沒有跳到最前面，下次可以按 Alt+Tab 找。先告訴使用者，他說可以之前不要再送。",
                Answer.Busy        => "已經有另一個確認視窗開著，請先回答那一個。",
                Answer.CoolingDown => $"剛剛才按過「否」或逾時，{CooldownSeconds} 秒內不會再跳出確認視窗。",
                _                  => "這台電腦現在跳不出確認視窗（服務可能不是在你的桌面工作階段裡執行的）。"
            };

            /// <summary>隔多久再問才有意義（給畫面倒數用）。</summary>
            public static int RetryAfterSeconds(Answer a) => a switch {
                Answer.Yes or Answer.Unavailable => 0,
                Answer.Busy => 5,
                _ => Math.Clamp((int)Math.Ceiling((_refuseUntil - DateTime.UtcNow).TotalSeconds), 1, CooldownSeconds)
            };
        }

    }
}
