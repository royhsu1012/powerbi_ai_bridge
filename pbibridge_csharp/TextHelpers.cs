using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 基礎設施
        // =====================================================================

        // 剝除查詢開頭的空白與註解（// 、-- 、/* */），只為了取得第一個有效關鍵字做安全檢查。
        // 回傳值僅供判斷用，實際送往 ADOMD 的仍是使用者的原始查詢字串。
        static string StripLeadingComments(string query) {
            string s = query ?? "";
            int i = 0;
            while (i < s.Length) {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i + 1 < s.Length && s[i] == '/' && s[i + 1] == '/') {
                    while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                    continue;
                }
                if (i + 1 < s.Length && s[i] == '-' && s[i + 1] == '-') {
                    while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                    continue;
                }
                if (i + 1 < s.Length && s[i] == '/' && s[i + 1] == '*') {
                    int end = s.IndexOf("*/", i + 2);
                    if (end < 0) { i = s.Length; break; }
                    i = end + 2;
                    continue;
                }
                break;
            }
            return i >= s.Length ? "" : s.Substring(i);
        }

        static string CollapseWhitespace(string? s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

        /// <summary>
        /// 要放進確認視窗的文字：壓成一行、去掉控制字元與改變顯示方向的字元、限制長度。
        /// 視窗是使用者做決定的唯一依據，而裡面的名稱（資料表、欄位、共用查詢、查詢文字）是呼叫端給的 ——
        /// 不處理的話，名稱裡塞幾個換行就能在視窗裡排出一段「例行更新，直接按是」之類的假說明。
        /// </summary>
        static string OneLine(string? s, int max = 160) {
            string t = CollapseWhitespace(Regex.Replace(s ?? "", @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]", " "));
            return t.Length <= max ? t : t.Substring(0, max) + "…";
        }
        /// <summary>確認視窗裡用「」括起來的名稱：名稱自己帶的括號換掉，免得提早收尾、後面接上假的說明。</summary>
        static string Quoted(string? name) => OneLine(name, 60).Replace('「', '『').Replace('」', '』').Replace('[', '(').Replace(']', ')');

    }
}
