using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 逐欄保護設定（每個模型一份）
        // =====================================================================

        // 存逐欄設定要認得出這份模型：檔案路徑、報表名稱（視窗標題）、模型裡資料行的固定代號，有一樣就行。
        const string NoIdentityMessage =
            "❌ 服務認不出這份報表（沒有檔名，模型裡也沒有可以辨識的資料行），沒有地方記錄逐欄設定。"
          + "請先在 Power BI 存檔，再重新掃描。";

        /// <summary>模型的代號：檔名 + 完整路徑的雜湊。快照資料夾用它；保護設定檔優先用它（見 ProtectionStore.Find）。</summary>
        static string? ModelKey(PbiInstance inst) {
            if (string.IsNullOrEmpty(inst.FilePath)) return null;
            var name = Regex.Replace(Path.GetFileNameWithoutExtension(inst.FilePath), @"[\\/:*?""<>|]", "_");
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = Convert.ToHexString(
                sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(inst.FilePath.ToLowerInvariant())))[..8];
            return $"{name}_{hash}";
        }

    }
}
