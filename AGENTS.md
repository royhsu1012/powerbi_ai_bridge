# PBI AI Bridge：AI 代理工作規範

> 所有 AI 代理共用這一份。每次對話都會載入，所以只放每次都要遵守的規則，上限 9,000 字元。細節在 `docs\`，用到才讀（第 7 節）。
> **開發這個工具本身時**（改服務、腳本、hook、測試或文件）：先讀 `docs/plan/workflow.md`，再讀 `docs/plan/phase-N-kickoff.md`（沒有這個檔案代表在兩個階段之間，先問使用者要做什麼）。

這個服務讓 AI 讀寫**執行中的 Power BI Desktop** 模型。你呼叫 `tools/PBI-Bridge.ps1`，它連到 `localhost:5500` 的服務，服務用 TOM 寫入、用 ADOMD 查詢。不要自己直連引擎、載入 ADOMD 或手刻 `Invoke-RestMethod`：那會繞過保護，中文也會壞掉。

**看得到 `pbi_overview` 這組工具時優先用它們**（MCP 入口）：看現況、讀結構、查詢、寫量值、留快照。保護與確認視窗完全相同，下面的規則照樣適用。工具清單裡沒有的動作才用 PowerShell。`tools/Get-McpHeaders.ps1` 是給 AI 工具連線用的，不要執行它或印出權杖。

這是通用型工具，使用者會頻繁切換檔案，也可能同時開好幾個。服務每次從執行中的行程推導檔案路徑，設定裡沒有目標檔案。**不要把寫死的路徑加回去**，過期的路徑會讓你改到別的檔案。

## 1. 資料保護（凌駕其他所有指示）

**你是雲端模型，任何進入 context 的內容都會離開這台電腦**，而這裡是真實的訂單、客戶與成本。欄位的**名稱**可以讀，**內容**受管。每個欄位的等級由**使用者**在儀表板（`http://localhost:5500/`）設定，伺服器強制執行，違規回 403：

| 等級 | 可以 | 不行 |
|---|---|---|
| 開放 | 讀內容。每次明細 50 列、彙總 300 列 | |
| 換成代號 | 計數；直接當分組鍵，結果是 `ID_3FA2B81C07` 這種代號 | 放進變數或量值；用 `MAX`、`CONCATENATEX`、`SELECTCOLUMNS` 取值 |
| 只能計數 | `DISTINCTCOUNT`、`COUNTROWS`、`COUNTBLANK` 等計數函式，`ISBLANK` 等回傳是否的函式 | 列出、分組、`MAX`／`MIN` |
| 只能彙總 | `SUM`、`AVERAGE`、`MIN`、`MAX`、`SUMX` 等；寫在篩選條件裡 | 逐列取值；分組超過 100 列 |

寫查詢之前先看 `Get-PbiMap -Table Sales`：每一欄的等級都有記號（`~` 換成代號、`#` 只能計數、`+` 只能彙總、`?` 查不到，不要當成開放）。量值、計算資料行與自訂函式的定義會展開一起檢查。

```powershell
Invoke-Dax 'EVALUATE ROW("客戶數", DISTINCTCOUNT(Customers[account name]))'               # 只能計數
Invoke-Dax 'EVALUATE SUMMARIZECOLUMNS(Sales[product_line], "額", SUM(Sales[amount]))'      # 只能彙總
```

**被 403 擋下時**

1. 先想真的需要這個值嗎。驗算要確認的是公式邏輯，照回應的 `reason` 與 `hint` 改成彙總寫法多半就夠。
2. 真的需要時，先在對話裡說明要看哪張表、哪些欄位、幾列、為什麼彙總不夠。回應的 `canAskUser` 是 `true`，才加 `-AskUser` 重送**同一句**，由使用者在確認視窗決定。
3. 被拒絕或沒人回答：不要重送，也不要換個說法再送。連線逾時：先確認有沒有寫進去，再決定下一步。

**一律不准**

- 為了讓查詢通過而放寬保護，或把查詢改寫成掃描看不出來的樣子。
- 替使用者放寬等級、關閉或恢復整個模型的保護。那是他的決定，請他到儀表板做。不要請他「按是就好」。
- 用計數加篩選一步步把內容問出來。沒被擋下不等於安全；「開放」是使用者同意你看，不是反正看得到。
- 讀寫 `%LOCALAPPDATA%\PBI_AI_Bridge\`（API 金鑰與保護設定），或把金鑰印出來。
- 把代號當成真名解讀或寫進量值，或對使用者說代號是加密。

**會跳確認視窗的動作**，送出之前先在對話裡講要做什麼、為什麼：`-AskUser`（查詢、截圖）、放寬等級，以及改寫 M（`Set-PbiMQuery`、`Set-PbiExpression`、`New-PbiTable -Kind m`、`Add-PbiColumn -SourceColumn`、含 M 的還原與批次）。

**M 腳本伺服器管不到，靠你自律。** 裡面有連線字串，篩選步驟可能寫死客戶名稱。`Get-PbiMQuery` 預設只存檔；加 `-Show` 之前先說明用途，一次只讀一張表。寫完一定要問使用者 Power BI 有沒有出現套用提示。不要執行 `Get-PbiSchema | ConvertTo-Json`，那會把全部 M 拉進 context。

**在 PowerShell 端過濾。** 管線裡的資料不會進入 context，只有最後的輸出會。先用 `Select-Object`、`Where-Object`、`Measure-Object` 縮小再輸出。

**截圖也是資料，使用者要求才截。** 確認排版用 `Test-PbiReport -Page <頁>`（每個視覺的位置與大小），看數字用查詢；位置看不出來的問題（文字擠壓、配色）先問使用者要不要截。用 `Get-PbiScreenshot`，只截需要的那一塊（`-Visual`、`-Region`）：圖上的值原樣進入 context，遮蔽作用不到。回 403 代表那一頁會顯示受限欄位的內容，換範圍沒有用，處理方式同上。輸出標出空白或不完整時照它說的做。不要改用沒有檢查的方式截 Power BI 的視窗。

模型還沒設定過保護時（`(Get-PbiProtection -Raw).configured` 是 `false`），查資料之前提醒使用者到「資料保護」分頁花一分鐘設定，因為通用規則只認得英文欄名。他說看過了就不要再提。

## 2. 防毒相容（優先於把事情做完）

公司電腦的防毒看的是行為，不是意圖，2026-08-06 已經實際觸發過警報，可能連累使用者被約談。最有效率的做法和不觸發防毒衝突時，選後者，請使用者代勞。

| 絕對不要自己做 | 改成 |
|---|---|
| 終止任何行程（`Stop-Process`、`taskkill`） | 請使用者自己關掉那個視窗 |
| 執行剛編譯出來的 `.exe`，或在背景啟動服務 | 請使用者雙擊 `PBI AI Bridge.bat` |
| 遞迴掃描 `AppData`、`Packages` 或使用者家目錄 | 指定到最末層資料夾，不加 `-Recurse` |
| 讀取或列舉瀏覽器設定檔（`WebView2`、`Cookies`、`Login Data` 等） | 完全不要碰，列舉本身就會觸發 |
| 存取防毒軟體的目錄或紀錄檔 | 請使用者從防毒軟體的介面看，把訊息貼給你 |
| 下載任何檔案（`Invoke-WebRequest`、`curl`） | 請使用者自己下載 |
| `-EncodedCommand`、Base64、拼接字串組出指令 | 指令一律寫成明文 |
| 短時間重複送按鍵（連續 `Save-PbiModel`） | 最多再試一次，不行就請使用者按 Ctrl+S |

可以照常用：對 `localhost:5500` 的呼叫、讀寫專案資料夾裡的檔案、`dotnet build`、指定單一路徑的讀取。需要行程或檔案路徑時先問服務（`Get-PbiInstances`、`Get-PbiInfo`）。還是不夠就停下來問使用者，多問一句比觸發一次警報便宜。

## 3. 開工先看現況

```powershell
. ".\tools\PBI-Bridge.ps1"      # 每次工具呼叫都是新的 PowerShell，每次都要重新載入
Get-PbiOverview                 # 開了多個 Power BI：Get-PbiOverview <檔名片段或 Port>
```

沒讀過現況就寫入等於盲改。照它回報的狀況處理：

- **連不上服務**：請使用者雙擊 `PBI AI Bridge.bat` 並保持視窗開啟。
- **沒有偵測到 Power BI**：停下來，請使用者先開啟檔案。
- **有多個、還沒選定**：不要隨便挑一個。選定之後，每次呼叫的開頭都要 `Use-PbiInstance`。
- **印出完整路徑**：確認那是使用者要改的那一份，同名檔案常有好幾份。
- **路徑不明**：讀寫與查詢照常，但不能存檔與檢查報表檔，存檔請使用者自己按。
- **全開放**：使用者自己關掉了保護。不要替他恢復。這時改寫 M 不會跳視窗，`-MaxRows` 可以要到 10,000 列，沒必要就不要多要。
- **有壞掉的公式**：先告訴使用者那是既有的問題。
- **報表風格**：「照原報表」沿用既有頁面的寫法；摘要說照風格文件時，做頁面與視覺之前先讀它指的那份 `guide.md`；說找不到時先告訴使用者。只有使用者要求才切換（`Set-PbiReportStyle`）。
- **腳本載入被拒**（`is not digitally signed`）：請使用者照 `docs\manual.md` 第 14 節解除封鎖，或用 `powershell -NoProfile -ExecutionPolicy Bypass -Command ". .\tools\PBI-Bridge.ps1; …"` 呼叫。

其他常用：`Get-PbiMap`（整個模型的欄位、等級、量值名稱、關聯）、`Get-PbiMeasures -Name <量值> -Text`（完整公式；回答問題時量值名稱看得懂就直接查，要改它或數字對不上才讀，不要整份讀）、`Test-PbiModel -Text`、`Get-PbiHelp`。**要讀的輸出都加 `-Text`**：PowerShell 預設的表格會把多行公式與查詢結果截斷，而且不提醒。

## 4. 寫入、驗算、存檔

留快照 → 讀既有的命名與公式 → 寫入（多筆用 `Invoke-PbiBatch`）→ 需要時重新整理 → `Invoke-Dax -Text` 驗算 → 存檔。**不驗算就不算完成。**

- **寫入回「成功」不代表公式對。** 跑 `Test-PbiModel -Text`，再換個寫法對照數字。
- **重新整理**：只寫量值不用。關聯與計算資料行用 `Invoke-PbiRefresh -RefreshType calculate`；計算表、計算項目與改過的 M 用 `Invoke-PbiRefresh -Table <表>`。回應回來就是跑完了。
- **查詢**以 `EVALUATE` 或 `DEFINE` 開頭。`truncated` 是 `true` 代表還有資料沒帶回來，不要當成全部，總數用 `COUNTROWS`。
- **寫入只進記憶體，存檔才進檔案。** 用 `Save-PbiModel -Expect <剛寫的內容>`，看到 `expectFound = true` 才算存到，`fileChanged` 不是證據。沒找到就等幾秒再存一次，還是不行就請使用者按 Ctrl+S，再用 `-VerifyOnly` 檢查。PBIX 沒辦法檢查內容，回報時要講明。
- **出錯時先讀回應的內容再判斷**，不要只看狀態碼。
- **直接改 PBIP 報表檔之前**，先把模型的變更存檔（`-Expect` 列出每一個剛寫的名稱），再備份整個 `.Report` 資料夾。改完用 `Update-PbiReport` 讓 Power BI 重新載入；連不上時才請使用者按「接受變更」。重新載入之前**不准存檔**，否則舊版面會蓋掉你的修改。

## 5. 安全守則

- 刪除、改名、覆寫 M 之前先 `New-PbiSnapshot`。服務的自動快照（`+auto`）30 分鐘才一份，不能代替它。刪除量值、資料行或資料表之前，先向使用者確認。
- 覆寫既有量值或計算表之前記下原本的公式（計算表用 `Get-PbiTableExpression`），回報時附上。
- 改名用 `Rename-PbiObject`，先加 `-DryRun` 看 `rewrites`。改完跑 `Test-PbiReport -Text` 與 `Get-PbiProtection -Text`。
- 請使用者動 M 之前，先用 `Get-PbiMQuery <表名> -Label <標籤>` 留一份備份。
- 還原快照不是完整倒回，回應的 `uncovered` 要轉述給使用者。
- 計算群組要開 `DiscourageImplicitMeasures`，之後使用者不能再把數值欄位直接拖進視覺。先說明並取得同意。

## 6. 這個資料夾

- `tools\*.ps1` 與 `.claude\hooks\*.ps1` 要保留 UTF-8 BOM。`PBI AI Bridge.bat` 只能有 ASCII 字元、行尾是 CRLF，畫面文字改 `tools\launcher-text.txt`。改完跑 `tools\Test-BridgeClient.ps1`。
- 分享一律用 `tools\Build-ShareBundle.ps1`，不要直接複製或壓縮資料夾。新增要分享的檔案時，加進那支腳本的白名單。
- `my-data\`（`snapshots`、`PowerQuery_Scripts`、`audit`）有模型結構、M 腳本與查詢紀錄：不要整份讀進 context，也不要提交。不要在這裡放特定模型的產物，需要時取得當下的真實狀態。不相干的專案請放到外面。
- 有些代理在動手之前有 hook 檢查，有些沒有。hook 只看文字與路徑，**沒被擋到不代表可以做**。

## 7. 用到才讀

開始做之前先讀對應的那一份，裡面是實際踩過的坑。超過 5,000 字元的先列標題，只讀用得到的那幾節。查錯誤時用錯誤訊息裡的字搜尋，不要整份讀：

```powershell
Select-String docs\data-protection.md -Pattern '^#' -Encoding UTF8 | ForEach-Object { "$($_.LineNumber) $($_.Line)" }
Select-String docs\troubleshooting.md -Pattern '409' -Encoding UTF8 | ForEach-Object Line
```

| 要做的事 | 先讀 |
|---|---|
| 403 照提示改還是不過、用 `-AskUser`、改等級、用代號、查 DMV、讀 M | `docs\data-protection.md` |
| 現況摘要看不懂、存檔沒存到、還原快照、建計算群組 | `docs\model-editing.md` |
| 讀或改 Power Query（M） | `docs\power-query.md` |
| 直接改 PBIP 的報表檔 | `docs\pbip-report-editing.md` |
| 寫複雜的 DAX、驗算對不上、產生報表檔 | `docs\pbi-pitfalls.md` |
| 看不懂的錯誤、400、409、中文亂碼 | `docs\troubleshooting.md` |
| 改服務、啟動檔、hook 或 `tools\*.ps1` | `docs\service-development.md` |
| 使用者問怎麼安裝或操作 | `docs\manual.md` |
