# 等使用者處理的事

需要實際開 Power BI、安裝軟體、操作 GitHub 或做決定的事都列在這裡。做完就刪掉那一項，全部做完就刪掉這份文件。

## 一、實機測試（建議一次做完）

照順序做，每一步做完告訴 AI，中間的測試由 AI 執行。

已完成（2026-12-18）：安裝 .NET 10 SDK；新套件在 .NET 8 上的唯讀實機測試全部通過。結果記在 `docs/decisions/plan-change-requests.md`。

- [ ] **1. 重新啟動服務，換成 .NET 10 編譯的版本。** 關掉服務的黑窗，再雙擊 `PBI AI Bridge.bat`。它會重新編譯，可能再問一次是否下載套件，按 Y。Power BI 不用關。要確認的事：
  - 儀表板會自己打開，畫面正常。
  - 防毒軟體沒有反應。有的話先不要重試，把訊息貼給 AI。
- [ ] **2. 告訴 AI，它會重跑唯讀測試。** 資料保護 29 項，以及 29 個回應和重啟之前比對（Power BI 沒關的話應該全部相同）。
- [ ] **3. 測一次寫入與存檔。** 請用可以丟掉的測試檔。寫入動作的邏輯已經有離線測試，這裡只確認 Power BI 接受，而且內容進了檔案：
  - 建一個量值、存檔、確認檔案裡有它。
  - 搬移一個有動態格式的量值，確認格式還在。
  - 把一張資料表改名，確認公式都還能算。
  - 留快照，改一個量值並把一個資料行改名，再還原，確認名稱與公式都回來，保護等級沒有變寬鬆。
  - 逐步存檔的批次裡放一個會失敗的操作，確認後面的操作不受影響（`docs/decisions/phase0-findings.md` 的 F-007）。

## 二、GitHub

每個分支都疊在前一個上面，要照順序開 PR 與合併。

- [ ] **1. `chore/guardrails`。** 先看到 CI 因為沒有標籤而失敗，再加上 `consent-approved`，通過後合併，並保護 `main`。
- [ ] **2. `refactor/phase-0`。** 需要 `consent-approved`。
- [ ] **3. `chore/naming`。** 名稱與文件，不需要標籤。
- [ ] **4. `chore/dotnet10`。** 等第一節測完再開。需要 `consent-approved`，因為它換了套件、拆了資料保護的檔案。

## 三、要你決定

- [ ] **授權方式。** repo 是公開的，但沒有授權檔，別人在法律上不能使用。
- [ ] **移除重複的安全檢查 `.claude/hooks/guard-data-access.ps1`。** 建議移除：5 條規則和 `tools/guard/policy.txt` 一字不差，留著只是每個指令多啟動一次 PowerShell（單獨執行約 0.65 秒；兩個檢查可能同時跑，實際省下的時間會比較少）。這是約束 AI 的程式，所以要由你動手：
  1. 打開 `.claude/settings.json`，在 `PreToolUse` 底下刪掉提到 `guard-data-access.ps1` 的那一整組（從 `"matcher": "Bash|PowerShell",` 的前一個 `{` 到對應的 `},`）。留下提到 `hook.ps1` 的那一組。
  2. 刪掉 `.claude/hooks/guard-data-access.ps1`。
  3. 告訴 AI，它會更新打包清單與文件，並跑完整檢查。這個修改要 `consent-approved` 標籤。
