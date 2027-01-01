namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 報表風格：AI 做頁面與視覺時照哪一份風格文件。每份報表各一個，使用者在儀表板的「客製」分頁切換。
        ///   default ＝ 照原報表（沿用報表既有頁面的寫法）；其他 ＝ 一份風格文件的 id（見 StylePacks）。
        /// 這裡只記使用者選了什麼，不檢查那一份風格文件還在不在：檔案暫時不見時設定要留著，
        /// 放回來就接著用。舊版存下來的模式名稱也照這個規則處理。
        ///
        /// 存在 %LOCALAPPDATA%\PBI_AI_Bridge\report-style.json。不是機密，但它是這台電腦使用者的偏好，
        /// 不該跟著專案資料夾被複製給別人。以完整路徑認報表（不知道路徑時用視窗標題）：
        /// 檔案搬家或改名之後會回到預設，請使用者再切一次 —— 這只是偏好，認錯的代價比保護設定小得多，所以不做內容比對。
        /// 檔案的讀寫，以及讀不到、寫不進去、內容壞掉時怎麼辦，都在 StyleChoiceFile（有測試）。
        /// </summary>
        static class ReportStyleStore {
            static readonly StyleChoiceFile _file = new(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PBI_AI_Bridge", "report-style.json"));

            static string KeyOf(PbiInstance inst) => !string.IsNullOrEmpty(inst.FilePath)
                ? "path:" + inst.FilePath.ToLowerInvariant()
                : "title:" + (inst.FileName ?? "").ToLowerInvariant();

            public static string Get(PbiInstance inst) => _file.Get(KeyOf(inst));

            public static void Set(PbiInstance inst, string mode) => _file.Set(KeyOf(inst), mode, inst.FilePath ?? inst.FileName);
        }

    }
}
