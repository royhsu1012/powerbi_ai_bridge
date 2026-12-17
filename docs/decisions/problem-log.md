# 問題記錄

開發這個工具時遇到的每個問題都記在這裡。每一筆都要指向一個存在的檢查，CI 會核對。流程見 `docs/plan/workflow.md`。

格式：

```
## P-001 一句話描述問題
- 日期：2026-12-20
- 症狀：看到了什麼。
- 根本原因：為什麼會發生。
- 檢查：tools/Test-BridgeClient.ps1
```

「檢查」那一行寫的是 repo 裡的檔案路徑，也就是之後會擋下同一個問題的測試或檢查。

## P-001 守門程式的自我測試在 Windows 上找不到假的 dotnet
- 日期：2026-12-16
- 症狀：第一次在 Windows 的 Git Bash 執行 `git guard test`，「建置通過時可以提交」失敗，接著整個測試中斷。「建置失敗時拒絕提交」顯示通過，但原因是找不到 dotnet，不是建置失敗。
- 根本原因：`git rev-parse --absolute-git-dir` 在 Windows 回傳 `C:/...`。把它放進 `PATH` 時，冒號被當成分隔符號，假工具的資料夾等於沒有加進去。
- 檢查：tools/guard/test.sh

## P-002 白名單加入 hook.ps1 之後無法打包分享版
- 日期：2026-12-16
- 症狀：`tools/Build-ShareBundle.ps1` 的外洩掃描擋下 `tools\guard\hook.ps1`，判定是 32 位十六進位的金鑰。`-SelfTest` 卻是通過的。
- 根本原因：`hook.ps1` 的測試範例用了 32 個連續的 `A`，剛好是合法的十六進位。`-SelfTest` 只測掃描規則，沒有掃描白名單上的檔案本身。
- 檢查：tools/Build-ShareBundle.ps1

## P-003 從代理的指令環境執行檢查時會卡住不結束
- 日期：2026-12-16
- 症狀：`git guard test` 停在 `hook.ps1 -SelfTest`。結果早就印出來了，PowerShell 行程卻一直沒有結束。
- 根本原因：PowerShell 5.1 的標準輸入是一條還開著的管道時，會等到它關閉才結束。代理的 shell 不會關閉輸入，自己的終端機則沒有這個問題。實測：輸入關閉時 0.9 秒結束，管道開 15 秒就等 15 秒。
- 檢查：tools/guard/test.sh

## P-004 guard.sh 覆蓋了系統的 TMP 環境變數
- 日期：2026-12-16
- 症狀：直接執行 `sh tools/guard/guard.sh test` 時，提交用的 hook 回報「cannot create a temporary folder」。經由 `git guard test` 執行則正常。
- 根本原因：`guard.sh` 把自己的暫存變數取名為 `TMP`。這是 Windows 已經匯出的環境變數，所以 git 與 dotnet 都拿到被改掉的值。
- 檢查：tools/guard/test.sh

## P-005 啟動檔漏看原始檔，改了程式卻跑到舊版
- 日期：2026-12-17
- 症狀：讀啟動檔時發現，決定要不要重新編譯的那一行只比對 `Program.cs` 與 `pbibridge_csharp.csproj`。拆檔之後改其他 `.cs` 檔，啟動檔會說「已是最新」，執行的仍是舊程式。
- 根本原因：比對的檔案是寫死的清單，只符合「所有程式都在一個檔案」的結構。
- 檢查：tools/Test-BridgeClient.ps1

## P-006 使用者定義函式的內容沒有被檢查
- 日期：2026-12-17
- 症狀：模型裡有一個函式的內容是受限欄位的 `MAX`，查詢呼叫這個函式會被放行。查詢自己定義的函式，參數或回傳的資料表流進 `UNION` 時也會被放行。
- 根本原因：定義展開只涵蓋量值、計算資料行、計算表、計算群組。掃描器也不認得函式的參數與名稱，認不得的呼叫一律當成沒問題。
- 檢查：tests/Core.Tests/GuardCases.cs

## P-007 註解讓掃描器看到的查詢和引擎執行的不一樣
- 日期：2026-12-17
- 症狀：註解放在函式名稱旁邊時，掃描器會認錯或漏認函式。註解用單獨的 CR 結束時，後面的內容會被當成註解略過。受限欄位因此可能放行。拆檔前就有。
- 根本原因：掃描器一邊掃描一邊跳過註解，往回找函式名稱時看的卻是原文；而且只把 LF 當成單行註解的結尾，引擎連 CR 也算。
- 檢查：tests/Core.Tests/GuardCases.cs
