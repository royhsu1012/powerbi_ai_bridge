# 等使用者處理的事

需要實際開 Power BI、安裝軟體、操作 GitHub 或做決定的事都列在這裡。做完就刪掉那一項，全部做完就刪掉這份文件。

## 一、實機測試（建議一次做完）

照順序做，每一步做完告訴 AI，中間的測試由 AI 執行。

- [ ] **1. 安裝 .NET 10 SDK。** 在 PowerShell 執行下面這一行，Windows 問是否允許變更時按「是」。裝好後告訴 AI，它會套用已經寫好的 .NET 10 修改，編譯並跑完離線測試。

  ```powershell
  winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
  ```

- [ ] **2. 開一份 Power BI 檔案。** 最好是上次測試用的那一份，才能比對新舊回應。
- [ ] **3. 雙擊 `PBI AI Bridge.bat`。** 第一次會詢問是否下載約 53 MB 的套件，按 Y。要確認的事：
  - 儀表板會自己打開，畫面正常。
  - 防毒軟體沒有反應。有的話先不要重試，把訊息貼給 AI。
- [ ] **4. 請 AI 跑實機測試。** 黑窗與 Power BI 都保持開著。AI 會做：

  | 測試 | 預期結果 |
  |---|---|
  | `tools/Test-DataGuard.ps1`（資料保護，唯讀） | 29 項通過 |
  | 29 個唯讀請求的回應，和換套件之前比對 | 除了時間與耗時，其他都相同 |
  | `Get-PbiMap`、`Get-PbiMeasures -Text`、`Invoke-Dax -Text` 對真實模型執行 | 名稱與公式完整，受限欄位的記號和儀表板一致 |

- [ ] **5. 測一次寫入與存檔。** 請用可以丟掉的測試檔。寫入動作的邏輯已經有離線測試，這裡只確認 Power BI 接受，而且內容進了檔案：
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
