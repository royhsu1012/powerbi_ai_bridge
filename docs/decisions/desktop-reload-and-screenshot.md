# 讓 AI 自己重新載入報表與截圖：微軟的 Desktop Bridge

2026-12-18 調查。狀態：已經做進工具，實機測過一輪（見「對這個工具的建議」）。同一天在實機試過四個方法，都能用。

要解決的兩個痛點：AI 改完 PBIP 報表檔之後，使用者要自己在 Power BI Desktop 按「接受變更」；AI 看不到畫面，要靠使用者截圖。

## 結論

1. 微軟有這個功能，但不在 MCP 裡。它是 Power BI Desktop 內建的「Desktop Bridge」，可以從磁碟重新載入開著的專案，也可以擷取報表頁面的 PNG。
2. 微軟官方的 Authoring MCP server 只改語意模型，沒有重新載入與截圖的工具，文件也沒有提到 Desktop Bridge。
3. 建議接進這個工具：先做「查狀態」與「重新載入」。截圖放第二段，預設關閉，由服務把關。

## 查到的事實

這一節除了最後一小節，都來自微軟的文件（Microsoft Learn 與微軟的 GitHub）。方括號是來源編號，連結在文件最後；日期是該頁的更新日期。

### Desktop Bridge（[1]，2026-11-20）

| 項目 | 內容 |
|---|---|
| 用途 | 讓本機的外部程式與 AI 代理和執行中的 Power BI Desktop 溝通：不重開就重新載入變更，截圖來檢查成果 |
| 開關 | 「檔案」→「選項及設定」→「選項」→「安全性」→ Desktop Bridge 底下的「Enable external tool access to Power BI Desktop through secure local APIs」。預設開啟 |
| 管理者停用 | 登錄機碼 `HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Power BI Desktop`，值 `DesktopNamedPipeBridge`（1 啟用、0 停用） |
| 連線方式 | 本機具名管道 `pbi-desktop-bridge-{processId}`，JSON-RPC 2.0，用 Content-Length 分隔訊息。不支援遠端 |
| 多個視窗 | 每個 Power BI Desktop 視窗各有一條管道 |
| 同時執行 | 可以有多個用戶端連線，但一次只跑一個操作。操作進行中再送會回錯誤 |

四個方法：

| 方法 | 參數 | 回傳 |
|---|---|---|
| `bridge.manifest` | 無 | 所有方法的名稱、說明、參數與回傳格式 |
| `application.state.get/v1` | 無 | `currentFilePath`、`hasUnsavedChanges` |
| `file.reload/v1` | `reloadModelDefinition`：預設 true，報表與模型定義都重新載入；false 只載入報表 | `success` |
| `report.snapshot.capture/v1` | `pageId`：必填，PBIR 的頁面 ID。`scale`：1.0 到 3.0，預設 1.0 | Base64 的 PNG、`pageId`、`pageDisplayName` |

微軟另外提供命令列工具：npm 套件 `@microsoft/powerbi-desktop-bridge-cli`，指令是 `powerbi-desktop`，子指令有 `status`、`manifest`、`open`、`reload`、`screenshot <page-id>`、`screenshot-all`。

### 官方的 MCP（[2]，2026-12-04；[3]，2026-12-10；[4]）

- 現在的名稱是 Power BI Authoring MCP server，原本叫 Modeling。套件是 `@microsoft/powerbi-modeling-mcp`。本機版已正式發行，託管版是預覽。
- 工具都是語意模型的操作：資料表、量值、關聯、DAX 查詢、交易、連線。文件明講它不能改報表頁面。
- 工具清單裡沒有重新載入與截圖。文件沒有提到 Desktop Bridge 或具名管道。

### 專案檔（[5]，2026-11-23；[6]，2026-10-02）

- 文件已經更新：外部改了專案檔，Power BI Desktop 會偵測到，並提示使用者按一下套用。這和我們現在的流程一致（`docs/pbip-report-editing.md`）。
- 微軟的報表撰寫技能說：磁碟上的 PBIR 檔是準則。代理動手之前，使用者要先把 Desktop 裡手動改的內容存檔。

### 社群專案怎麼做（[7][8]，不是微軟的說法）

- `sulaiman013/powerbi-mcp` 用的就是同一條具名管道，不是操控畫面，也不是重開 Desktop。它包成 `bridge_open`、`bridge_status`、`bridge_reload`、`bridge_screenshot` 幾個工具。
- 它的 README 說：需要 2026 年 6 月以後的 Power BI Desktop；Desktop Bridge 是預覽功能，協定在 2.159 版改過一次；有未存檔的變更時，重新載入會拒絕，除非強制；橋接不能點擊、停留或存檔。這幾點微軟的文件都沒寫，算未證實。

### 實機試的結果（2026-12-18）

- 用 PowerShell 內建的 `System.IO.Pipes` 連到 `pbi-desktop-bridge-{行程 ID}`，三秒內連上。行程 ID 用服務回報的那一個。同一個使用者連線，沒有額外的驗證步驟。
- 每個方法都要帶 `params`，不帶會回 `-32602`。帶空物件 `{}` 就能查方法清單與查狀態。完整的格式是 `{ client, clientActivityId, args }`，方法自己的參數放在 `args` 裡。
- 方法清單回了四個方法：`application.state.get/v1`、`report.snapshot.capture/v1`、`report.snapshot.capture/v2`、`file.reload/v1`。`bridge.manifest` 自己不在清單裡。
- `report.snapshot.capture/v2` 是微軟文件沒寫的。它多一個 `region` 參數（`x`、`y`、`width`、`height`，單位是 PBIR 的頁面座標），可以只截頁面的一塊。
- 查狀態除了檔案路徑與有沒有未存檔的變更，還回 `serverName`（含連接埠）與 `databaseName`。
- 當時開的是 PBIP 專案，沒有未存檔的變更。有沒有被防毒記錄，要請使用者從防毒軟體的介面確認。
- 重新載入（`reloadModelDefinition` 設 false）：改了一個視覺的檔案之後呼叫，一秒內回 `success`。接著截圖，看到的已經是新內容，沒有人按「接受變更」。連做三次都一樣。重新載入之後 `hasUnsavedChanges` 還是 false，不需要再存檔。
- 截圖（v2 加 `region`）：一秒內回來，是 PNG。`scale` 給 1.0 時，1280 寬的區域回來是 976 像素，大約 0.76 倍。原因沒有確認，可能跟著畫面上的縮放比例。
- 截圖會把 Power BI 自己跳出來的提示框一起截進去，蓋住報表內容。橋接沒辦法關掉它，要使用者自己按。
- 回傳的圖是 Base64 文字。這次用 Git Bash 的 perl 解開，沒有在 PowerShell 裡解。做進服務之後由服務處理。

## 對這個工具的建議

> 2026-12-18：已經照下面的建議做進工具（`Get-PbiDesktopState`、`Update-PbiReport`、`Get-PbiScreenshot`），
> 離線測試都通過。同一天實機測了新端點：查狀態與重新載入正常（0.6 秒），截圖有兩個限制。
>
> - 只有 Power BI 目前顯示的那一頁截得到，別頁等 30 秒逾時。兩個方向都試過。
> - 圖是照螢幕上的位置裁的。指定頁面下方的一塊、而畫面停在頁面上方時，拿到的是視窗左上角（P-031）。檢查因此改成一律看整頁。
> - 修正後再測：同一個要求被擋下（403），沒有交出圖。測試用的報表有兩個資料頁，都用到一個定義裡有受限欄位的量值或計算資料行，所以那兩頁每次截圖都要使用者同意。
> - 還沒測到：整頁截圖拿到的是什麼、範圍在畫面上時裁得準不準、視窗最小化有沒有影響（第二次測的時候視窗是最小化的，第一次不確定）。
> - 被擋的原因查出來了：沒有任何量值或計算資料行用到那個受限欄位。三個量值寫的是 `COUNTROWS(整張表)`，一個計算資料行的定義引用整張表，而檢查用的是「確認視窗要列出哪些欄位」的那個函式，它把引用整張表算成提到表裡每一個受限欄位。那個函式是寫給使用者看的清單，刻意多列；拿來當放行的判斷就太嚴。
> - 使用者決定放寬（同一天）：直接放上去的欄位自己必須是「開放」；量值與計算資料行、計算資料表的定義改用查詢的判斷（`CheckQuery`），只是計數或彙總的不用問。只會放寬：沒有提到受限欄位的照舊不列。用執行中的服務逐一問過，測試報表兩頁的 30 個量值與計算資料行都通過查詢的規則。新規則的實機截圖要等重新啟動服務。
> - 第三輪（放寬之後）：兩個資料頁不用同意就截得到，回傳的頁面代號和報表資料夾的名稱一致。新問題兩個：重新載入後馬上截，拿到空白或半透明的圖（P-032）；不在螢幕上的範圍是空白的圖，不給範圍時拿到整個報表區、含篩選窗格與 Power BI 的提示框（P-033）。量到的時間：重新載入 0.6 秒，之後 0.2 秒內回「還沒準備好」，3.9 秒畫完；畫完之後每張圖 0.1 到 0.2 秒，但連續兩張的位元組不會完全相同。
> - 切換頁面試了三條路都不行：頁籤沒有公開給背景的無障礙操作；背景的座標點擊被拒絕；把 `pages.json` 的作用中頁面改掉再重新載入，Power BI 還是停在原來那一頁。剩下的做法是接管整個螢幕去點，或請使用者點。
> - 第四輪（P-032、P-033 修正之後）：檔案沒變時不再重新載入；畫面內的範圍裁得準，只有頁面本身，沒有篩選窗格與提示框；不在螢幕上的範圍是空白的圖，回應有標出來；範圍超出看得到的部分時，下面帶到 Power BI 的頁籤列與狀態列。還有一個問題：重新載入後的第一張等了 8 秒，最下面一張列數多的表格還是空的，因為只看圖的大小看不出某個視覺還在查詢（P-034）。改成同時問引擎有沒有查詢在跑。
> - 第五輪：引擎的狀態欄位不能用。Power BI 閒著的時候它也回報有別的工作階段在使用中，重新載入後連問 22 次都一樣，每張截圖都等滿 30 秒（P-035）。改看每個工作階段最近一次指令的開始與結束時間，並在狀態端點加 `detail` 參數列出數字供核對。
> - 第六輪：看時間也不準，重新載入後 50 秒還回報忙碌（P-036）。改成先實驗再改。直接對 Power BI 連續截圖、只比指紋：靜止時連續 10 張完全相同；重新載入後 0.9 到 13.0 秒連續 27 張每一張都不同，13.4 秒起每一張都和載入前相同；大小在 3.3 到 7.0 秒停在同一個值，只看大小會在 4 秒誤判。定案：每一次截圖都比對整個報表區，連續三張完全相同才算畫完，引擎那一段整個移除。同一輪也發現 Power BI 開著對話框時會拒絕所有操作（`HostNotReady`），原本被說成剛重新載入，已分開（P-037）。
> - 第七輪（2026-12-19，P-038）：上一輪的規則上線後每張圖等 8 到 34 秒。原因是視窗：縮到最小一張要畫 10 秒、常逾時，被蓋住 3.5 秒而且畫面來回跳，看得到才是 0.15 秒。加了不用重啟服務的實機探針，量完才改：截圖前還原視窗、放到最上面一下再放回去（不搶焦點）；只比要的那一塊，和上一張相同就交圖；最多等 3 秒，再截一張會超過就交出手上這張並標明。探針量到：目前顯示的頁 0.6 到 0.7 秒，縮到最小時 0.7 秒（自動還原），別頁 2.2 到 2.6 秒（哪一頁都截得到，不用切換；之前以為截不到，其實是視窗被蓋住），截過別頁之後原本那一頁還在重畫，3 秒交出並標明。同一天使用者指出 AI 不需要靠截圖確認排版：改成讀位置（`Test-PbiReport -Page`），截圖留給使用者要看畫面的時候，並拿掉中途加上的幾個機關（記住畫不完的頁面、追蹤上一張截哪一頁、不動視窗的選項）。
> - 第八輪（2026-12-19，P-039 到 P-041）：新版上線後的總驗證找到三個「剛重新載入」的邊界問題：截別頁白等 20 秒；只看第一張花多久，把目前那一頁還沒畫完的圖交出去；重新載入一回來就截，要求被 Power BI 丟掉、等 30 秒逾時。改成連續兩張都慢才不比對，重新載入後先等 1.5 秒，都先用探針量過。服務重啟後的最後一輪：目前顯示的頁約 2 秒，別頁約 3 秒，重新載入後目前那一頁 4 秒、別頁 13 到 15 秒，看過的圖都完整。規範同時改成使用者要求才截圖：每截一張 Power BI 會跳到最上面一下，連續截的時候使用者看到的是視窗一直閃。
> - 第九輪（2026-12-19，P-042）：實機測寫入時，模型有還沒存檔的寫入就重新載入，Power BI 停在「載入中」。Power BI 不一定把經由工具的寫入算成未存檔，所以服務自己記：寫過模型、`Save-PbiModel` 還沒確認存到之前，拒絕重新載入（409）。重啟後實測：寫過沒存時一兩秒內回 409、沒有卡住；存檔後重新載入與截圖都放行。

**要接。** 它補上現在流程裡兩個要人動手的步驟，而且不需要操控畫面、不需要終止行程、不需要下載東西。

| 順序 | 做什麼 | 為什麼 |
|---|---|---|
| 1 | 查狀態（`application.state.get/v1`） | 知道開的是哪個檔、有沒有未存檔的變更。重新載入與存檔之前都該先看 |
| 2 | 重新載入（`file.reload/v1`） | 取代「請使用者按接受變更」。順序錯誤造成的問題也會少，例如使用者先匯入主題、後接受變更，主題就不見了 |
| 3 | 截圖（`report.snapshot.capture/v1`） | 取代「請使用者截圖」。風險最高，放最後，預設關閉 |

怎麼接：

- **做在服務裡，不要用微軟的命令列工具。** 命令列工具要另外裝 Node.js 與 npm 套件，和「不下載、不新增套件」的規則衝突。具名管道用 .NET 內建的 `System.IO.Pipes` 就能連，不需要新套件。服務本來就知道每個 Power BI 的行程 ID，管道名稱可以直接組出來。
- **不要讓用戶端腳本自己連管道。** 那樣會繞過服務，沒有紀錄，也沒辦法把關。和現在「不要自己直連引擎」是同一個道理。
- **先問 `bridge.manifest` 再呼叫。** 方法不存在、管道連不上、或公司用登錄機碼停用時，退回現在的做法（請使用者按接受變更、請使用者截圖），並把原因講清楚。
- **重新載入之前一定先查狀態。** `hasUnsavedChanges` 是 true 就不載入，先回報，讓使用者決定要存檔還是放棄。重新載入會用磁碟上的內容取代記憶體裡的，沒存的修改會不見。
- **模型的變更要先存檔，並逐一驗證。** 只在記憶體裡的量值，重新載入之後會消失。2026-12-18 實際發生過：只驗了一個量值名稱就當成全部存好，結果有三個量值不見。

截圖要另外把關，因為它和資料保護直接衝突：

- 截圖會把畫面上的值直接送給雲端模型，欄位等級管不到像素（`AGENTS.md` 第 1 節、`docs/pbi-pitfalls.md` 第 16 條）。
- 建議的條件：
  - 每個模型預設關閉，由使用者在儀表板打開。
  - 服務先讀那一頁的 `visual.json`。只要用到不是「開放」等級的欄位就拒絕，量值要展開來看。
  - 比例預設 1.0。
  - 用 v2 的 `region` 只截需要的那一塊，避開明細表。
  - 每一次都寫進稽核紀錄。
  - 圖存到暫存資料夾，不放進工具資料夾。
- 沒有這個功能時，代理可能改用通用的螢幕擷取，那條路完全沒有把關（2026-12-18 就是這樣做的）。做進服務反而比較管得住。
- 截圖只能確認版面，不能確認數字。數字還是要用 DAX 驗算。

四個方法都在實機試過，結果在上面。還有三種情況沒試，實作時要補：

- ~~有未存檔的變更時呼叫重新載入會怎樣。~~ 2026-12-19 遇到一次：模型有經由工具寫入、還沒存檔的量值時重新載入，Power BI 停在「載入中」，要關掉重開。服務改成先擋下（409，P-042）。
- `reloadModelDefinition` 設成 true 時，模型要不要重新整理、要花多久。
- 重新載入之後，Power BI 畫面上還會不會出現「接受變更」的提示。這要使用者看畫面才知道。

新增端點，以及動到 `src/Core/Guard/`，都在需要使用者核准的範圍內。

## 還不確定的地方

- Desktop Bridge 是正式功能還是預覽、從哪一版開始有：微軟的文件沒寫。社群專案說是預覽、2026 年 6 月以後的版本。
- 有未存檔的變更時重新載入會怎樣：微軟的文件沒寫，只建議先查 `hasUnsavedChanges`。實測只試過沒有未存檔變更的情況，那時不用按任何東西。2026-12-19 補：模型有還沒存檔的寫入時重新載入，Power BI 停在「載入中」（發生一次，因果沒有另外驗證），服務現在一律先擋下（409，P-042）。
- 管道有沒有驗證機制：文件沒寫。實測同一個使用者不需要額外步驟，其他使用者能不能連沒試。
- 截圖的 v2 方法微軟的文件沒寫，之後可能會變。每次先問方法清單，不要把方法名稱寫死。
- 截圖裡有資料這件事，微軟的文件沒有任何說明或管控。
- 微軟 2026 年 9 月的功能摘要 [9] 據稱宣布了這套功能，但那一頁讀不到（回 403），只看到搜尋結果的摘要。
- 這份文件的事實是代理讀網頁後整理的，沒有逐字核對原文。動手實作之前請再對一次 [1]。

## 來源

1. [Power BI Desktop Bridge overview（Microsoft Learn）](https://learn.microsoft.com/power-bi/developer/agentic/power-bi-desktop-bridge-overview)
2. [Power BI MCP servers overview（Microsoft Learn）](https://learn.microsoft.com/power-bi/developer/mcp/mcp-servers-overview)
3. [Power BI Authoring MCP server（Microsoft Learn）](https://learn.microsoft.com/power-bi/developer/mcp/power-bi-authoring-mcp)
4. [microsoft/powerbi-modeling-mcp（GitHub）](https://github.com/microsoft/powerbi-modeling-mcp)
5. [Power BI Desktop projects overview（Microsoft Learn）](https://learn.microsoft.com/power-bi/developer/projects/projects-overview)
6. [Power BI report authoring skill overview（Microsoft Learn）](https://learn.microsoft.com/power-bi/developer/agentic/power-bi-report-authoring-skill-overview)
7. [sulaiman013/powerbi-mcp（GitHub，社群專案）](https://github.com/sulaiman013/powerbi-mcp)
8. [Power BI Desktop Bridge and Authoring MCP: How the Agent Loop Works（Nixi Consulting，第三方）](https://www.nixiconsulting.com/blog/power-bi-desktop-bridge-authoring-mcp)
9. [Power BI September 2026 Feature Summary（微軟部落格，未能讀取）](https://community.fabric.microsoft.com/blog/fbc_pbiupdatesblog/power-bi-september-2026-feature-summary/5325831)
