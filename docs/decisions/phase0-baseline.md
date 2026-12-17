# 階段 0 基準

拆檔之前的結果。步驟 6 與驗收都拿這一份比對。程式版本：`Program.cs` 在 `6c2c940` 的內容。

這個 repo 是公開的，所以只記案例名稱與判定，不寫資料表、欄位或檔案名稱。

## 離線測試

| 項目 | 結果 | 日期 |
| --- | --- | --- |
| 編譯 | 0 個警告、0 個錯誤 | 2026-12-16 |
| `tools/Test-BridgeClient.ps1` | 通過 138、失敗 0 | 2026-12-16 |
| `tools/Build-ShareBundle.ps1 -SelfTest` | 通過 | 2026-12-16 |

## 實機測試：`tools/Test-DataGuard.ps1`（唯讀）

尚未執行，需要開著 Power BI 與服務。

## 公司防毒對 `dotnet test` 的反應

尚未執行（步驟 2）。
