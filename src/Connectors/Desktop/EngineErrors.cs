using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 回傳給 AI 的引擎錯誤。引擎會把資料內容寫進訊息：型別轉換失敗時是那個轉不過去的值，
    /// 建立關聯時是重複的鍵值。所以引號裡只留公式寫的與模型裡的名稱，和查詢錯誤用同一套遮蔽。
    /// 原文印在服務主控台，使用者看得到。
    /// </summary>
    public static class EngineErrors {

        // Power Query 把出錯的值放在「Details:」後面，沒有引號
        static readonly Regex Details = new(@"\s*\b(?:Details|Detail)\s*[:：].*|\s*(?:詳細資料|详细信息|詳細資訊)\s*[:：].*",
                                            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        // 存檔與重新整理的錯誤，連線程式庫會再包一層：Error returned: '引擎的訊息'.
        // 外面那對引號會讓裡面的引號錯開一格配對：名稱被遮掉，引號裡的值反而露出後半段。所以先拆掉外層
        static readonly Regex Wrapped = new(@"^(?<head>.*?Error returned:\s*)'(?<body>.*)'\s*\.?\s*$", RegexOptions.Singleline);

        public static string Mask(string? message, string? written, DataGuard.Derivations? names) {
            string text = message ?? "";
            var wrapped = Wrapped.Match(text);
            if (wrapped.Success) return wrapped.Groups["head"].Value + Mask(wrapped.Groups["body"].Value.Trim(), written, names);
            return DataGuard.RedactError(Details.Replace(text, ""), written, names);
        }

        /// <summary>任何例外都能給：自己丟的 OpException 只有名稱與說明，照原文；其他的都當成引擎的訊息。</summary>
        public static string Shown(Exception ex, Model? model) {
            if (ex is OpException) return ex.Message;
            if (model == null) return Mask(ex.Message, null, null);
            try {
                var written = ModelDax.Slots(model).Select(s => s.Expression)
                    .Concat(model.Tables.SelectMany(t => t.Columns.OfType<DataColumn>()).Select(c => c.SourceColumn ?? ""));
                return Mask(ex.Message, string.Join("\n", written), DerivationLoader.FromModel(model));
            } catch {
                return Mask(ex.Message, null, null);      // 連線已經斷掉、模型讀不到：全部遮掉，不能因為整理訊息失敗就送出原文
            }
        }
    }
}
