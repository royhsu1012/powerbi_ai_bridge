namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 儀表板專用的放寬動作（一鍵關閉整個模型的保護）要分辨「是使用者在瀏覽器裡按的」還是「API 用戶端送的」。
        ///
        /// 金鑰分不出這兩者（儀表板與 AI 用同一把）。分得出的是瀏覽器自己帶、網頁腳本改不了的來源標頭
        /// （Sec-Fetch-Site / Sec-Fetch-Dest / Origin / Referer）：同源頁面送出的 fetch 才會長這樣；
        /// tools\PBI-Bridge.ps1 與任何正常的 API 用戶端都不會帶 —— 要帶就得刻意偽裝成瀏覽器，那不是「悄悄」。
        /// 這一關只是第一層；還要有看過說明的票（OpenTickets）與人在儀表板前面（HumanPresence），
        /// 三樣都成立才直接套用，任何一樣不成立就退回 Windows 確認視窗（HumanConfirm），和 API 放寬一樣。
        ///
        /// 這不是密碼學上的證明：一個刻意偽造標頭、又剛好在使用者看著儀表板時送出的程式擋不住。擋得住的是
        /// 「AI 透過這個端點悄悄把保護關掉」：它得偽裝成瀏覽器、hook 會攔下指令列上出現這些字串的指令，稽核與黑窗都會記下來源。
        /// </summary>
        static class DashboardRequest {
            static readonly string[] PagePaths = { "/", "/PowerBI_Visualizer.html" };

            public static bool IsFromDashboard(HttpContext ctx, out string why) {
                var h = ctx.Request.Headers;
                string origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
                if (!h["Sec-Fetch-Site"].ToString().Equals("same-origin", StringComparison.OrdinalIgnoreCase)) { why = "不是同源頁面送出的（Sec-Fetch-Site）"; return false; }
                if (!h["Sec-Fetch-Dest"].ToString().Equals("empty", StringComparison.OrdinalIgnoreCase)) { why = "不是頁面腳本的 fetch（Sec-Fetch-Dest）"; return false; }
                string mode = h["Sec-Fetch-Mode"].ToString();
                if (!mode.Equals("cors", StringComparison.OrdinalIgnoreCase) && !mode.Equals("same-origin", StringComparison.OrdinalIgnoreCase)) { why = "不是頁面腳本的 fetch（Sec-Fetch-Mode）"; return false; }
                if (!h.Origin.ToString().Equals(origin, StringComparison.OrdinalIgnoreCase)) { why = "Origin 不是本服務"; return false; }
                if (!Uri.TryCreate(h.Referer.ToString(), UriKind.Absolute, out var referer)
                    || !referer.GetLeftPart(UriPartial.Authority).Equals(origin, StringComparison.OrdinalIgnoreCase)
                    || !PagePaths.Contains(referer.AbsolutePath, StringComparer.OrdinalIgnoreCase)) { why = "Referer 不是儀表板頁面"; return false; }
                if (!h.UserAgent.ToString().Contains("Mozilla/", StringComparison.Ordinal)) { why = "User-Agent 不像瀏覽器"; return false; }
                why = ""; return true;
            }
        }

    }
}
