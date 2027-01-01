# 讀寫模型的細節

> 這是 [AGENTS.md](../AGENTS.md) 的延伸，用到才讀：`Get-PbiOverview` 回報了看不懂的狀況、存檔沒存到、要還原快照或建計算群組之前。
> 資料保護、防毒相容與確認視窗的規矩一律以 AGENTS.md 為準。

## 開工前的檢查

### 1. 一次看完現況

```powershell
. ".\tools\PBI-Bridge.ps1"
Get-PbiOverview                 # 只開一個 Power BI 時
Get-PbiOverview 銷售報表          # 開了多個：用檔名片段或 Port 選定
```

`Get-PbiOverview` 一次回報：服務有沒有跑、選定的是哪一份檔案（含完整路徑）、模型大小、有沒有壞掉的公式、
各保護等級的欄數、報表風格（照原報表，或照哪一份風格文件）、每張表的資料行／量值／受限欄位數。只有結構與計數，沒有 M 腳本，也沒有資料內容。
**沒讀過現況就寫入 = 盲改，一律先跑這一步。**

照它回報的狀況處理：

| 回報 | 你要做的 |
|---|---|
| 連不上橋接服務 | 請使用者雙擊 `PBI AI Bridge.bat` 並**保持視窗開啟**。不要自己在背景啟動服務 |
| 沒有偵測到 Power BI | **停下來**請使用者先開啟檔案 —— 服務靠執行中的引擎找模型，沒開檔完全無法運作 |
| 有多個 Power BI、還沒選定 | 用檔名片段或 Port 選。沒選之前伺服器一律拒絕（連讀取也拒絕）—— **不要為了省事隨便挑一個**，猜錯的代價是改到別的模型 |
| 印出了完整路徑 | **確認那是你要改的那一份**。同一台機器常有多份同名的檔案（桌面一份、專案資料夾一份），改錯檔案比改錯公式難救 |
| 路徑不明 | 使用者先開 Power BI、再從裡面選檔案，服務拿不到路徑（`kind` 是 `Unknown`，名稱來自視窗標題）。讀寫模型、查詢、資料保護照常；`Save-PbiModel` 與 `Test-PbiReport` 不能用 —— 存檔請使用者自己按 Ctrl+S，回報時講明「沒有驗證過存檔內容」；快照與 M 備份重開後找不回來。需要這些功能時，先說明原因，請他關掉 Power BI、改用**雙擊檔案**的方式開啟。認不出是哪一份檔案就問使用者，不要去掃磁碟找 |
| 這份模型還沒設定過保護 | 查資料之前**提醒使用者**到儀表板的「資料保護」分頁花一分鐘設定（他說看過了就不用再提） |
| 資料保護：🔓 全開放 | 使用者在儀表板關掉了「資料保護」的開關，每一欄都讀得到。那是他的決定：不要替他恢復，也不要在別的模型上替他關（見「整個模型全開放」） |
| 有壞掉的公式 | 動手之前先告訴使用者：那是既有的問題，不是你造成的 |
| 報表風格：照風格文件「…」 | 做頁面、加視覺之前先讀那一行指的 `guide.md`，照它做。摘要說找不到那一份時，先告訴使用者，在那之前照原報表做，不要替他改選別的。「照原報表」（預設）時沿用報表既有頁面的寫法，不要套任何風格文件。由使用者在儀表板切換，你只在他要求時才 `Set-PbiReportStyle` |

### 2. 需要更細的資訊時

```powershell
Get-PbiMap                                                   # 整個模型：欄位、保護等級、量值名稱、關聯（不含公式與 M）
Get-PbiMap -Table Sales                                      # 只看一張表與接到它的關聯線（寫查詢之前先看）
                                                             # 模型很大時 Get-PbiMap 只列每張表有幾欄、Get-PbiMeasures -Text 只列名稱：照輸出的提示指定表名或量值名稱
Get-PbiMeasures -Name '*營收*' -Text                         # 指名的量值，完整公式。拿掉 -Name 是全部；超過 30 個量值時只列名稱，確定要全部公式才加 -All
Test-PbiModel -Text                                          # 健檢的完整清單
Get-PbiHelp                                                  # 所有指令
```

- **要讀的輸出都加 `-Text`。** PowerShell 預設的表格只印多行公式的第一行，查詢結果只印前幾列，都不會提醒少了什麼。
  要在管線裡再篩選或計算時，才用沒有 `-Text` 的物件（例如 `(Invoke-Dax '…').Rows`）
- 先看地圖找到名稱，再指名讀公式。模型有幾十個量值時，一次讀完全部公式是最花 token 的做法
- 每次工具呼叫都是全新的 PowerShell：**每次都要重新載入 `PBI-Bridge.ps1`**；開了多個 Power BI 時，每次呼叫的開頭也要重新
  `Use-PbiInstance`（只開一個時不用）。載入時只印一行，連那一行都不要就先設 `$env:PBI_BRIDGE_QUIET = '1'`
- **不要自己手刻 `Invoke-RestMethod`**（原因見 `docs\troubleshooting.md` 的「編碼陷阱」），一律用 `tools/PBI-Bridge.ps1` 的指令。
  指令的用途與參數寫在那個檔案的註解裡；端點層級的說明在儀表板的「API 文件」分頁，平常用不到

---
## 標準開發循環

**核心原則：寫入後一定要驗算。不驗算就不算完成。**

```
0. New-PbiSnapshot        破壞性操作前先留退路（刪除、改名、覆寫 M）
1. Get-PbiOverview        讀現況；再用 Get-PbiMap 看命名，用 Get-PbiMeasures -Text 看既有邏輯
2. Set-PbiMeasure         寫入（多筆請用 Invoke-PbiBatch）
3. Invoke-PbiRefresh      讓變更生效 ← 結構性變更必做，見下方
4. Invoke-Dax             查詢結果，比對預期值
5. 不符預期 → 回到 2 修正公式
6. 符合預期 → Save-PbiModel -Expect <剛寫的量值名稱>，確認 expectFound = true
```

### ⚠️ 什麼時候必須 refresh

**只寫量值不用 refresh**，但以下情況不 refresh 就查不到東西（會出現「需要重新計算」的錯誤）：

| 做了什麼 | 要跑什麼 | 大約耗時 |
|---|---|---|
| 改計算表的公式（`New-PbiTable` 建計算表時已一併計算，回應帶列數） | `Invoke-PbiRefresh -Table <表>` | 秒級 |
| 建立／修改關聯線 | `Invoke-PbiRefresh -RefreshType calculate` | 秒級 |
| 新增計算項目到計算群組 | `Invoke-PbiRefresh -Table <計算群組>` | 秒級 |
| 新增計算資料行 | `Invoke-PbiRefresh -RefreshType calculate` | 秒級 |
| 用 API 寫了 M，Desktop **沒有**出現套用提示 | `Invoke-PbiRefresh -Table <表>`（full） | 看資料源，可能數分鐘 |
| M 多輸出了新欄位 | 先 `Add-PbiColumn -SourceColumn`，再 `Invoke-PbiRefresh -Table <表>` | 同上 |

使用者自己在 Power Query 編輯器「關閉並套用」、或按了套用提示時，Power BI 會自己重整，不必再跑
（見 `docs\power-query.md`）。

`calculate` 只重算 DAX、不重抓資料源，很便宜 —— 結構性變更後直接跑一次就好。
`full` 會重抓資料源：資料源憑證過期時沒有 UI 可以輸入密碼，會直接失敗。

**回應是「跑完之後」才回來的**（`message` 是「已完成」，`elapsedMs` 是實際耗時）——
收到就可以直接驗算，不用等、也不用再跑一次確認。失敗會是錯誤回應，不會是「已完成」。

### 存檔

`Save-PbiModel` 會把 PBI Desktop 帶到前景送出 Ctrl+S，然後輪詢到檔案寫完為止（預設最多 30 秒，
寫完就提早回來）。它回報三件事，**三件事回答的問題不一樣**：

| 欄位 | 回答什麼 | 不能回答什麼 |
|---|---|---|
| `fileChanged` | 有沒有檔案被寫了 | 寫進去的是不是你剛改的東西 |
| `changedFiles` | 被寫的是哪些檔（PBIP 看得到是哪張表的 `.tmdl`、哪個視覺） | 同上 |
| `expectFound` | 你用 `-Expect` 指定的文字在不在磁碟上 | —— 這才是「存到了」的證據 |

**為什麼需要 `-Expect`**：實際遇過好幾次 —— 回報存檔成功、檔案時間也變了，去看磁碟上的 TMDL
卻沒有剛寫的量值，要再存一次才進去。推測是用 API 寫進模型之後，Power BI Desktop 要一點時間
才同步到自己那邊，Ctrl+S 太早到就存了**同步前的舊狀態**（原因是推測，現象是實測）。
不管原因是什麼，結論一樣：`fileChanged = true` 不是「存到了」的證據。

```powershell
Save-PbiModel -Expect 'V3_Amt'                 # 量值名稱，或公式裡一小段有辨識度的文字
Save-PbiModel -VerifyOnly -Expect 'V3_Amt'     # 不送按鍵，只看磁碟 —— 回頭確認用
```

- **PBIP 一律帶 `-Expect`**，看 `expectFound`。只回傳找到與否，檔案內容不進 context。
  更新既有量值時名稱本來就在磁碟上，要給「新公式裡才有的那一段」才驗得到
- **PBIX 是二進位檔，沒辦法檢查內容**（`expectFound` 會是空的）—— 只能看 `fileChanged`，
  回報時要講明「檔案有寫入，但無法確認內容」
- `expectFound = false`：等幾秒**最多再存一次**。還是找不到就如實回報，請使用者手動 Ctrl+S，
  之後用 `-VerifyOnly` 確認
- `fileChanged = false`：30 秒內沒有任何檔案變動 —— 沒有待存的變更、按鍵沒送達，或大檔還在寫。
  **不要重送按鍵來「確認」**，過一會兒用 `-VerifyOnly` 看
- 跨行程送合成按鍵會被防毒視為鍵盤側錄／UI 劫持，短時間重複會放大可疑度 —— 所以重試上限是一次
- 會短暫搶走鍵盤焦點，這是 SendKeys 的固有限制
- 驗證範圍只有**選定實例自己的檔案**：PBIX 看那一個檔；PBIP 看它的 `.Report` 與 `.SemanticModel`
  兩個資料夾（照 `.pbip` 與 `definition.pbir` 裡的指標找，不是看檔名猜）。
  Ctrl+S 也只送給那一個行程 —— 不會誤存到別的 PBI，旁邊不相干的檔案被寫入也不會被當成存檔成功
- ⚠️ **Ctrl+S 存的是整份檔案，包含報表版面**。你剛直接改過報表檔案、還沒重新載入（`Update-PbiReport`，或使用者按「接受變更」）時，
  這一存會把 Power BI 記憶體裡的舊版面寫回去，蓋掉你的修改（見 `docs\pbip-report-editing.md`）

### 驗算範例

```powershell
# 寫入
Set-PbiMeasure -Table "量值" -Name "銷售總額" -Expression "SUM(FactSales[Amount])" -Format "#,0"

# 立刻驗算
Invoke-Dax 'EVALUATE ROW("結果", [銷售總額])' -Text

# 交叉比對：換個寫法看數字是否一致
Invoke-Dax 'EVALUATE ROW("對照", SUMX(FactSales, [Amount]))' -Text
```

驗算時的實用招式（皆為彙總，不外洩明細）：
- 用 `ROW()` 取單一純量值
- 用 `COUNTROWS` 確認篩選條件影響的列數是否合理
- 用 `SUMMARIZECOLUMNS` 檢查分組後的小計
- 用 `IF([舊] = [新], "YES", "NO")` 比對兩個公式是否等價
- 改寫公式後比較 `ElapsedMs`，確認沒有寫出效能地雷

> 驗算查詢一樣受資料保護管制（見 `AGENTS.md` 第 1 節）。受限的欄位只能計數或彙總 ——
> 這對驗算幾乎沒有影響，因為驗算要確認的是**公式邏輯**，不是某一筆訂單是誰下的。
> 被 403 擋下時**不要改寫查詢去繞**，先問自己需不需要那個值；
> 真的需要就向使用者說明，再用 `-AskUser` 請他在確認視窗決定。

### 查詢回應怎麼讀

- `Invoke-Dax` 的查詢必須以 `EVALUATE` 或 `DEFINE` 開頭（唯讀）
- `-MaxRows` **只能把上限調低，不能調高**。伺服器封頂：逐列明細 50 列、彙總結果 300 列。
  使用者關掉整個模型的保護（全開放）時例外：明確指定可以要到 10,000 列。列數越多花的 token 越多，先想能不能彙總
- 回應的 `truncated` 是 `true` 代表**還有資料沒帶回來** —— 不要當成「這就是全部」，
  尤其不要據此下「總共只有 N 筆」的結論。要總數請改用 `COUNTROWS`
- `elapsedMs` 可以用來比較不同 DAX 寫法的效能
- DAX 語法錯誤回 **400**，內含引擎的訊息與錯誤位置，據此直接修正。被資料保護擋下回 **403**，
  內含 `reason`（為什麼）、`hint`（怎麼改寫）、`verdict`（判定代碼）、`canAskUser`
- 同一份模型上，查詢與寫入不會交錯執行（每份模型各自排隊，不同的 Power BI 檔互不影響）。
  另一邊跑超過 30 秒時會回 400「…等了 30 秒還沒結束」—— 稍後再試即可，不是壞掉

### 多筆寫入用批次

寫 20 個量值不要呼叫 20 次：`Invoke-PbiBatch` 一次連線、一次存檔，模型只重算一次。
預設任一步失敗就**整批不套用**，模型維持原狀；只有後面的步驟依賴前面「已經生效」時才加 `-SavePerOp`（那時失敗不會回滾）。

`Args` 裡的名稱和對應的單一指令送出的相同，例如 `FormatString`、`IsHidden`、`TablePermissions` 裡的 `FilterExpression`。
名稱寫錯會被拒絕，錯誤訊息會列出那個操作可用的名稱；不分大小寫。先加 `-DryRun` 可以在不寫入的情況下檢查。

---

## 安全守則

### 修改是寫進記憶體，不是檔案

TOM 的 `SaveChanges()` 只改 Power BI Desktop **記憶體中**的模型。畫面會立刻更新，
但要進到 `.pbip`/`.pbix` 必須存檔。

→ 完成一段工作後跑 `Save-PbiModel -Expect <剛寫的東西>` 並**確認 `expectFound = true`**
   （PBIX 沒辦法檢查內容，只能看 `fileChanged`）；沒存到就如實告訴使用者，並請他手動按 Ctrl+S。

### 寫入前先確認

- **破壞性操作前先 `New-PbiSnapshot`** —— 刪除、改名都算
- 覆寫既有量值前，先用 `Get-PbiMeasures` 把**原本的公式記下來**，並在回報中附上
- 請使用者動 M 之前，先 `Get-PbiMQuery <表名> -Label <標籤>` 留一份 `.pq`
- 刪除量值、資料表、資料行（`Remove-PbiMeasure` / `Remove-PbiTable` / `Remove-PbiColumn`）無法復原，執行前先向使用者確認
- **改計算表的公式用 `Set-PbiTableExpression`**，不要刪掉重建：重建會丟掉表上的計算資料行、關聯、格式與說明。
  快照還原不含計算表公式，改之前先用 `Get-PbiTableExpression <表>` 記下原本的公式，改錯了就把它寫回去；改完 `Invoke-PbiRefresh -Table <表>` 才會重算
- **改名會改寫哪些地方**：量值（含動態格式、明細資料列、KPI）、計算資料行、計算表、計算項目、安全性規則與使用者定義函式。
  字串、註解、別的名稱裡剛好有同一個字時不會動。沒寫資料表的 `[名稱]` 如果也可能是別張表的同名欄位，會照上下文判斷，所以還是要看清單
- **改名一律先 `-DryRun`**：`Rename-PbiObject` 會改寫全模型的 DAX 引用，先看過 `rewrites` 清單確認沒誤改

### 快照是每個模型各自獨立的

`my-data/snapshots/<檔名>_<路徑雜湊>/<時間戳>__標籤.json`

路徑雜湊是必要的：桌面的 `X.pbix` 和專案裡的 `X.pbip` 檔名相同但是**完全不同的模型**，
混在一起會互相污染。`Get-PbiSnapshots` 只列出目前選定實例的快照，
`Restore-PbiSnapshot` 也只在該資料夾裡找 —— **結構上就不可能跨模型還原**。

路徑不明的實例（從 Power BI 裡面開啟的檔案）沒有路徑可以算雜湊，資料夾是 `unsaved_port<Port>`。
Port 每次開啟都不同，所以那些快照**只在這次開啟期間找得到** —— 存之前先告訴使用者這一點。

### `Restore-PbiSnapshot` 的邊界

還原**不是**把模型完整倒回快照當時的狀態，它只處理量值、資料行（計算資料行的公式，以及格式、隱藏、排序等屬性）、關聯、M 腳本、共用運算式。

- 快照之後改過名的資料表、資料行與量值會改回原名，引用它們的公式一起改。範圍沒有包含 `columns` 時，資料表與資料行維持現在的名稱，只列在 `uncovered`
- 快照之後搬到別張表的量值會搬回原來的表
- 快照之後**新建的表格與角色不會被刪除**，連帶它們底下的量值與接到它們的關聯也不會動；被刪除的表格與角色不會重建
- 不會改模型層級屬性（例如 DiscourageImplicitMeasures）
- 角色、計算項目、計算表的公式與使用者定義函式不還原，改過的會列出來
- 回應的 `uncovered.items` 會逐項列出沒有還原的東西與原因 —— **回報時要一併轉述**，不要讓使用者以為已完全還原
- 反過來，在還原範圍內的東西是「回到當時狀態」：快照中不存在的量值與關聯**會被刪掉**，不是合併

### 計算群組的前提

模型的 `DiscourageImplicitMeasures` 必須是 `true` 才能建立計算群組（引擎強制）。
開啟後**使用者無法再把數值欄位直接拖進視覺自動彙總**，一律得改用量值。

→ 這是模型層級的行為改變，**務必先向使用者說明並取得同意**，不要自作主張開啟。

