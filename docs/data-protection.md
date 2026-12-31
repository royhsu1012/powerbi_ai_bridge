# 資料保護的細節

> 這是 [AGENTS.md](../AGENTS.md) 的延伸，用到才讀：查詢被 403 擋下、要用 `-AskUser`、要改欄位等級、欄位是「換成代號」、查 DMV，或要讀 M 腳本之前。

**核心事實：AI 代理是雲端模型。任何進入 context 的內容都會傳送到模型供應商的伺服器。**
橋接服務本身只綁 localhost、不對外連線；唯一的外流管道是「AI 讀到了什麼」。
這裡處理的是**真實的營運資料（訂單、客戶、成本…）**。

## 分界線：結構可讀，內容受管

**欄位的「名稱」不是機密**（AI 要靠它寫程式），**欄位的「內容」才是**。
所以 `/api/schema`、`/api/validate`、`/api/relationships`、`/api/protection`（每一欄的等級）全開，隨你讀；
被管制的是 `/api/query` 的**回傳值**，以及 `/api/dmv` 能查哪些系統檢視。

## 每個欄位有一個等級，由使用者決定

等級是**使用者**在儀表板（`http://localhost:5500/`）的「資料保護」分頁逐欄設定的，每個模型各一份。
你可以讀（`Get-PbiProtection`），不能替使用者決定。

| 等級 | 你可以做的 | 你不能做的 |
|---|---|---|
| **開放** | 讀內容。逐列明細每次最多 50 列、彙總結果 300 列 | —— |
| **換成代號** | 計數；當分組鍵（結果裡的值是 `ID_3FA2B81C07` 這種代號） | 看到真名；放進變數或量值；`MAX` / `CONCATENATEX` / `SELECTCOLUMNS` 取值 |
| **只能計數** | 包在計數類函式裡：`DISTINCTCOUNT` / `COUNTROWS` / `COUNT` / `COUNTA` / `COUNTBLANK` / `COUNTX`…，或回傳是／否的函式（`ISBLANK`、`ISEMPTY`、`HASONEVALUE`、`ISFILTERED`） | 列出、分組、`MAX` / `MIN`（對文字欄位那會吐出一個真實的值） |
| **只能彙總**（數字欄位） | `SUM` / `AVERAGE` / `MIN` / `MAX` / `SUMX`…；寫在篩選條件裡（`FILTER` 的條件、`CALCULATE` 的篩選引數）| 逐列取值。分組結果超過 100 列也會被擋 |

等級怎麼決定：**使用者逐欄設定的 ＞ 通用規則 ＞ 開放**。
通用規則是 `appsettings.json` 裡的欄名樣式（`*customer*`、`*amount*`…），比對前會正規化
（忽略大小寫、空白、底線、連字號），對每一個模型都生效；預設只認得英文欄名。

**寫查詢之前先看一眼**，不要靠被擋下來才知道哪些欄位受限：

```powershell
Get-PbiProtection -Text                # 受限的欄位，一個等級一行（要讀的時候用這個）
Get-PbiProtection                      # 同樣的內容，回傳物件，適合接著用 Where-Object 篩選
Get-PbiProtection -Table Sales -All    # 某張表每一欄的等級
```

以上全部由**伺服器端強制執行**（`src/Core/Guard/` 的 `DataGuard`），違規查詢回 **403**。這代表：
**你不需要靠自律來避免外洩，但也不要把「沒被擋下」當成「這樣做很安全」** —— 擋不住的東西仍然會進 context。
「開放」的欄位每次 50 列、多問幾次就讀得完，所以請把開放的欄位當成「使用者同意你看」，而不是「反正看得到」。

## 寫法對照

```powershell
# ✅ 只能計數 —— 回傳的是個數
Invoke-Dax 'EVALUATE ROW("客戶數", DISTINCTCOUNT(Customers[account name]))'

# ⛔ 403 —— 名稱被當成分組鍵
Invoke-Dax 'EVALUATE SUMMARIZECOLUMNS(Customers[account name], "額", SUM(Sales[amount]))'
# ⛔ 403 —— MAX 對文字欄位會吐出一個真實的名稱，不算計數
Invoke-Dax 'EVALUATE ROW("x", MAX(Customers[account name]))'

# ✅ 只能彙總 —— 聚合，或寫在篩選條件裡
Invoke-Dax 'EVALUATE SUMMARIZECOLUMNS(Sales[product_line], "額", SUM(Sales[amount]))'
Invoke-Dax 'EVALUATE ROW("大單總額", CALCULATE(SUM(Sales[amount]), Sales[amount] > 100000))'
# ⛔ 403 —— 逐列取金額
Invoke-Dax 'EVALUATE SELECTCOLUMNS(Sales, "額", Sales[amount])'
```

**欄位被設成「換成代號」時**（要區分每一個客戶、但不需要知道是誰：前 20 大、集中度、流失名單）：

```powershell
(Invoke-Dax 'EVALUATE TOPN(20, SUMMARIZECOLUMNS(Customers[account name],
               "額", SUM(Sales[amount])), [額], DESC)').Rows
# → ID_3FA2B81C07 | 12,345,678
```

- 只有「直接當分組鍵／取相異值」會放行：`SUMMARIZECOLUMNS` / `SUMMARIZE` / `GROUPBY` / `VALUES` / `DISTINCT` / `ALL`，
  外面可以再包一層 `TOPN`。那些用法欄位會以原名出現在結果裡，伺服器才換得掉
- 代號**跨查詢穩定**（同一個值永遠同一個代號），可以先查前 20 大、再查這些代號的月趨勢
- 真名只印在**服務主控台** —— 使用者看得到，你看不到。要對照請他看那個視窗
- 回應的 `pseudonymized` 會列出哪些欄位是代號。**不要把 `ID_xxxxxxxxxx` 當成真實名稱解讀或寫進量值**
- **哪些欄位能用代號是使用者設的，不是你能打開的開關**（以前的 `-Pseudonymize` 已經拿掉）。
  欄位是「只能計數」而你需要按它分組時，向使用者說明用途，請他到儀表板把那一欄改成「換成代號」

## 量值參考不算欄位

量值的名稱常常長得像受限欄位 —— `[Total Revenue]`、`[V3_Amt]`、`[Customer Rank]`。
`[X]` 在模型裡**是量值、而且沒有任何資料行叫這個名字**時，這個參考本身不檢查；
被檢查的是**它的定義** —— 伺服器會把定義展開（量值、計算資料行、計算表、計算群組的項目，一路展開到底），接在查詢後面一起掃。

```powershell
# ✅ 放行 — [Total Revenue] 是量值，定義是 SUM(Sales[amount])，金額有聚合
Invoke-Dax 'EVALUATE ROW("值", [Total Revenue])'

# ⛔ 403 — 名稱放行不代表定義也放行：這個量值裡面是 MAX(Customers[account name])
Invoke-Dax 'EVALUATE ROW("值", [Top Customer])'

# ⛔ 403 — 結果欄位的「別名」照樣比對樣式（剛好就是量值的名字時例外）。別名換成不像受限欄位的名稱就好
Invoke-Dax 'EVALUATE ROW("total amount", [Total Revenue])'
```

- 量值和別張表的資料行**同名**時不適用 —— 那個名稱照舊當成欄位管制，寧可誤擋
- **仍然會被擋的合法量值**：定義裡先把受限欄位放進變數、再拿變數去 `COUNTROWS` 的那種
  （例如流失客戶數 `VAR 去年 = VALUES(表[客戶]) … COUNTROWS(EXCEPT(去年, 今年))`）。
  掃描看的是文字上「欄位有沒有被計數函式直接包住」，跟不進變數 —— 這是刻意保守，不是 bug。
  要驗算這類量值，把同一套公式換成不受限的欄位（產品線、型號）跑一次，確認邏輯

## 整個不能用的寫法

| 寫法 | 為什麼 |
|---|---|
| `TOCSV` / `TOJSON` / `COLUMNSTATISTICS` / `DETAILROWS` / `INFO.*` | 不必指名欄位就能把內容（或 M 腳本）帶出來，欄位層級的檢查看不到 |
| 既不是內建 DAX 函式、模型裡也沒有定義的函式名稱 | 看不到內容就沒辦法檢查。多半是打錯字；使用者定義函式有定義就可以用，內容照量值的規則檢查 |
| `ERROR()` 和受限欄位出現在同一句查詢（含它引用的量值） | 它會把任意文字放進錯誤訊息，內容可以從那裡出去 |
| `UNION` / `TREATAS` 的引數裡直接放含受限欄位的資料表或變數 | 輸出欄位會改用第一個引數的名稱，原本的欄名就看不見了。先用 `SELECTCOLUMNS` / `SUMMARIZE` 指定欄位 |

查詢碰到受限欄位而引擎報錯時，錯誤訊息裡引用的資料內容會換成 `‹已遮蔽›`（原文印在服務主控台）。
錯誤的種類、位置、函式名都還在，改公式夠用 —— 不要想辦法把被遮的部分弄出來。

## 被擋下時該怎麼辦

**先想「我真的需要這個值嗎」。** 多數情況答案是不需要 —— 換個彙總寫法就解決了。
驗算要確認的是**公式邏輯**，不是某一筆訂單是誰下的。

真的需要時，照這個順序：

1. **先在對話裡向使用者說明**：要看哪張表、哪些欄位、幾列、為什麼彙總不夠
2. 用 `-AskUser` 重送**同一句**查詢。使用者的螢幕會跳出 Windows 確認視窗（列出被擋的原因、
   受限欄位、列數與查詢內容），他按「是」才放行這一次

```powershell
Invoke-Dax 'EVALUATE ...' -AskUser -MaxRows 20     # 沒給 -MaxRows 時照逐列明細的上限（50）
```

- `-AskUser` **不是讓你自己放行的開關**，按鈕在使用者那邊。沒有先說明就跳視窗，等於要他對一件沒頭沒尾的事按「是」
- **先看 403 回應的 `canAskUser`**。`false` 就不要加 `-AskUser` 重送 —— 那種情況不會跳視窗，只會再被擋一次：
  - 寫法本身被禁（`TOCSV`、`INFO.*`、`ERROR()` 配受限欄位…）、模型定義讀不完整、保護設定檔讀不出來（`verdict` 是
    `BLOCKED-FUNC` / `BLOCKED-LOAD` / `BLOCKED-INCOMPLETE` / `BLOCKED-SETTINGS`）
  - 查詢連同它用到的量值碰到超過 12 個受限欄位，或去掉註解後超過 700 個字 —— 確認視窗列不完，
    使用者沒辦法對看不到全貌的東西做決定。把查詢拆小、寫短再問
- 使用者同意的是**他在視窗裡看到的那一句，連同當時的量值定義**。按「是」之後伺服器會重讀定義比對，
  中間有人改過量值就回 403（`BLOCKED-CHANGED`）—— 重新說明、重新問，不要想辦法避開比對
- 放行之後的結果沒有經過遮蔽（回應的 `approvedByUser` 是 `true`）—— 只用在說好的那件事上。
  上限是 1000 列、每格 200 個字（超過的部分會截斷並標示）
- 被拒絕（或 120 秒沒人回答）會回 403，`answer` 說明原因。**不要連續重送**：`retryAfterSeconds`
  之內伺服器不會再跳視窗。使用者按「否」就是答案，改用彙總寫法，或問他想怎麼做
- **不要請使用者「按是就好」**，也不要為了過關把查詢改寫成掃描看不出來的樣子
  （`CONCATENATEX`、變數、中介量值…）。想不出合規寫法就直接問使用者

## 改等級：收緊立刻生效，放寬要使用者本人按

```powershell
Set-PbiProtection -Table Customers -Column phone, address -Level countOnly    # 收緊：立刻生效
```

- **放寬不是你能決定的。** 服務會在使用者的螢幕跳出確認視窗、列出要放寬哪些欄位，他按「是」才生效
  （一次最多 12 欄）。要放寬之前先向使用者說明是哪些欄位、為什麼 —— 更好的做法是請他自己到儀表板改
- **不要為了讓查詢通過而去放寬保護**
- 設定檔存在 `%LOCALAPPDATA%\PBI_AI_Bridge\protection\`，刻意不放在專案資料夾。
  **不要讀寫那個資料夾** —— 繞過確認視窗去改檔，就是不經同意放寬。
  hook 會擋掉指令列上提到它的 Bash／PowerShell 指令，`.claude/settings.json` 的權限規則會擋掉檔案工具
  （整個 `%LOCALAPPDATA%\PBI_AI_Bridge\`，包含金鑰檔）；
  但這兩層看的是文字與路徑，**沒被擋到不代表可以做**
- 使用者沒有設定過的模型（`(Get-PbiProtection -Raw).configured` 是 `false`）只有通用規則在擋，
  中文欄名幾乎都是開放的。動手查資料之前**提醒使用者**到儀表板的「資料保護」分頁花一分鐘設定。
  `configured` 是「存過至少一筆逐欄設定」；使用者看過、決定都不用改的話它會一直是 `false`
  （那個「看過了」只記在他的瀏覽器裡，你看不到）—— 他說看過了就不要再提醒
- 設定跟著**模型**走，不是跟著路徑：搬家、改名、另存新檔、或從 Power BI 裡面開啟（服務拿不到路徑）時，
  服務靠模型裡資料行的固定代號（LineageTag）認回同一份設定，`Get-PbiProtection -Raw` 的 `inheritedFrom`
  會寫出當時的檔案。這種情況請使用者到儀表板掃一眼等級，不要自己判斷「應該沒問題」
- 用 `Rename-PbiObject` 改資料表／資料行的名稱時，受限的欄位會**維持原本的等級**（通用規則是看欄名的，
  不這樣做的話把欄名改掉就等於解除保護）。補了幾筆逐欄設定只印在服務主控台 ——
  改名之後跑一次 `Get-PbiProtection -Text`，確認那幾欄的等級沒變

## 整個模型全開放：使用者在儀表板一鍵關閉的

使用者做全新的報表、或模型裡沒有敏感資料時，可以在儀表板關掉「資料保護」的開關：這份模型每一欄都變成「開放」，
`Get-PbiOverview` 印「資料保護：🔓 全開放」，`Get-PbiProtection` 會警告並且列不出受限欄位（`-All` 多一欄 `Underlying`
是恢復後會回到的等級；`-Raw` 的 `allOpen` / `allOpenSince`）。

- **這是使用者的決定，不是你的。** 關閉與恢復都請他到儀表板按；`tools\PBI-Bridge.ps1` 刻意沒有包裝這個動作，
  hook 也會擋掉指令列上出現那個端點或瀏覽器標頭的指令。從 API 送關閉請求一樣會跳確認視窗 —— 不要為了讓查詢通過去送
- 全開放時每一欄都是開放。查詢沒有指定 `-MaxRows` 時照舊回 50／300 列，明確指定時最多 10,000 列
- 全開放時改寫 Power Query 不跳確認視窗，每一次記一筆稽核 `AUTO-CONFIRMED`。模型的保護狀態讀不到時照常詢問
- `TOCSV`／`INFO.*` 的禁令與 DMV 白名單照舊
- 恢復保護只恢復欄位等級。全開放期間用 Power Query 搬進別的欄位的內容不會跟著收回，恢復之後要重看一次各欄的等級
- 全開放時 `Set-PbiProtection` 回 409（逐欄設定暫停生效）；他要逐欄設定得先恢復保護
- 全開放的模型算「設定過」（`configured` 是 `true`），不要再提醒他去設定；要不要恢復也是他的事，
  不過查到敏感內容前講一句「這份模型目前是全開放」沒有壞處

## 確認視窗的共通規矩

四種情況服務會在使用者的螢幕跳確認視窗：放行單一句查詢（`-AskUser`）、放行一張截圖（`Get-PbiScreenshot -AskUser`）、放寬欄位等級、
經由 API 改寫 Power Query（`Set-PbiMQuery`、`Set-PbiExpression`、`New-PbiTable -Kind m`、
`Add-PbiColumn -SourceColumn`、含 M 的還原與批次 —— 因為 M 可以把受限欄位的內容搬進開放的欄位）。

- 使用者關掉整個模型的保護（全開放）時，Power Query 這一種不問。
- 使用者可以在儀表板打開「讓 AI 直接改 Power Query」，開 15／30／60 分鐘或一直開著，期間這一種不問（`Get-PbiProtection -Raw` 的 `confirmPausedUntil`，UTC；一直開著時是 9999 年）。
  暫停時照樣先講要改什麼再送。開始暫停只有他按得到，從 API 送會回 403；不要為了省事請他去按
- 會跳視窗的動作，**送出之前先在對話裡講**：等一下會跳什麼視窗、裡面會列什麼
- 你的呼叫會等到使用者回答為止（最多 120 秒；`tools/PBI-Bridge.ps1` 裡會跳視窗的指令，用戶端都多等一段，
  所以你拿到的會是伺服器的回應而不是連線逾時）。回 403 時看 `answer`：
  `No`（拒絕）、`Timeout`（沒人回答）、`Busy`（已經有一個視窗開著）、`CoolingDown`（剛被拒絕過，
  `retryAfterSeconds` 秒內不會再問）、`Unavailable`（這台電腦跳不出視窗）
- 萬一真的遇到連線逾時（不是 403）：**不要直接重送**。使用者可能在最後一刻按了「是」——
  先確認有沒有寫進去（`Get-PbiProtection`、`(Get-PbiMQuery <表> -Show) -eq $m`），再決定下一步
- 被拒絕之後不要換個說法再送一次。如實回報，問使用者想怎麼做

## 截圖：比查詢嚴格

`Get-PbiScreenshot` 截到的圖會原樣進入 context，遮蔽與代號都作用不到圖上。
**那一頁會把受限欄位的內容顯示出來，就要使用者同意。** 每一個用到的欄位分開判斷：

- **直接放在視覺或篩選條件裡的欄位**：自己的等級必須是「開放」。這一點比查詢嚴格：「換成代號」的欄位在查詢結果裡會換成代號，在圖上是真名；
  把數值欄位直接拖進視覺讓 Power BI 自動加總，也算直接放
- **量值，以及計算資料行、計算資料表的定義**：照查詢的規則。只是計數或彙總（`COUNTROWS`、`DISTINCTCOUNT`、`SUM`…）不用問，
  畫面上的內容就是查詢本來查得到的；會把受限欄位的值取出來的（對「只能計數」的欄位用 `MAX`、把「換成代號」的欄位接進文字）照舊要問
- 定義裡引用整張表（`COUNTROWS(表)`）不等於用到表裡的受限欄位

2026-12-18 使用者決定放寬成這樣。之前只要定義裡提到受限欄位或整張表就一律要問，實測一份報表的每一頁、每一張圖都要按一次同意。

- 服務讀的是 PBIP 的報表檔：這一頁每個視覺引用到的欄位（投影、篩選、條件式格式），加上頁面層級與報表層級的篩選條件。PBIX 讀不到，所以不能截
- **`-Visual` 與 `-Region` 只讓圖變小，檢查的範圍一律是整頁。** Power BI 照螢幕上的位置裁圖：那一塊在螢幕上時裁得準，被捲到畫面外時拿到的不是它。
  2026-12-18 實測：要的是頁面下方的圖，一次拿到視窗左上角、帶到別的視覺的值（P-031），一次拿到空白的圖（P-033）；不給範圍時圖裡還有篩選窗格
- 磁碟上的報表和上一次載入時不一樣，服務才重新載入；Power BI 有未存檔的變更時一律拒絕（409），因為畫面上的不是檢查到的那一份；需要重新載入、而經由這個工具寫進模型的變更還沒確認存檔時也拒絕（P-042），先用 `Save-PbiModel -Expect <名稱>` 或 `Save-PbiModel -VerifyOnly -Expect <名稱>` 確認存檔
- Power BI 回傳的不是要的那一頁時，圖不會交出來（502）。哪一頁都可以截，檢查的一律是要截的那一頁
- 有檔案讀不懂、量值的定義展開不完整、保護設定讀不到：直接拒絕，不能用 `-AskUser` 放行
- 403 而且 `canAskUser` 是 `true`：換範圍沒有用。只是要看數字就改用查詢；真的要看畫面才加 `-AskUser`，規矩同上一節。受限欄位超過 12 個時視窗列不完，不能詢問
- 每一次截圖都寫進稽核紀錄：放行、擋下、使用者同意或拒絕
- 使用者把整個模型全開放時，每一欄都算開放

## 這套機制做不到的事（不要對使用者說成做得到）

- 「只能計數」擋的是列出與分組。`COUNTROWS(FILTER(客戶, 客戶[名稱] = "某公司"))` 仍然會回一個數字 ——
  也就是可以問「有沒有這個值」。**不要用這種方式一步步把內容問出來**
- 「只能彙總」在條件篩到只剩一筆時，加總就等於那一筆
- 截圖的檢查看的是那一頁的報表檔用到哪些欄位。全部是「開放」就直接截，圖上的值一樣會進入 context。圖裁錯時會帶到 Power BI 視窗的其他部分（功能區、檔名），那些不在檢查範圍內
- 「換成代號」不是加密：同一個客戶永遠是同一個代號，客戶不多或特徵明顯時，從金額與地區仍然猜得出是誰

## DMV：只開放中繼資料與儲存統計

資料保護啟用時 `/api/dmv` 是白名單制（`TMSCHEMA_TABLES` / `COLUMNS` / `MEASURES` / `RELATIONSHIPS`…、
`DISCOVER_STORAGE_*`、`DISCOVER_OBJECT_MEMORY_USAGE`）。其他檢視一律 403：有些會回傳欄位的每一個相異值
（`MDSCHEMA_MEMBERS`）、M 腳本（`TMSCHEMA_PARTITIONS`）或別的連線跑過的查詢文字。被擋時回應的 `allowed` 會列出可以查的。

- 寫法只接受**單一來源**：`SELECT <欄位或 *> FROM $SYSTEM.<檢視> [WHERE … | ORDER BY …]`。
  前面有註解、出現兩個 `$SYSTEM`、兩個 `FROM`（子查詢、JOIN）都會被擋 —— 那些寫法可以把別的檢視夾帶進來
- **相依性檢視（`DISCOVER_CALC_DEPENDENCY`）不在名單內。** 要知道量值之間誰引用誰，讀 `Get-PbiMeasures` 的定義

## M 腳本：預設不輸出內容

M 腳本是 schema 中最敏感的部分 —— 連線字串、伺服器位址、資料庫名稱、檔案路徑都在裡面，
而且**篩選步驟裡很可能有寫死的客戶名稱**（`Table.SelectRows(…, each [customer] = "…")`）。
伺服器端的欄位管制**管不到這裡**（它管的是查詢回傳值，不是 schema），所以這條要靠自律。

`Get-PbiMQuery` 已改為**預設只存檔、回傳路徑，不回傳內容** —— 存到本機磁碟不等於送進雲端。
要讀內容必須明確加 `-Show`，加之前先想清楚為什麼需要整段 M 進入 context。

**不要直接 `Get-PbiSchema | ConvertTo-Json`**，那會把全部 M 腳本拉進 context。

```powershell
# ✅ 只看結構
Get-PbiSchema | ForEach-Object { $_.Tables } |
  Select-Object Name, @{n='欄位數';e={$_.Columns.Count}}, @{n='量值數';e={$_.Measures.Count}}

# ✅ 只看量值（不含 M）
Get-PbiMeasures -Text
```

確實需要讀某張表的 M 腳本時，**指名單一表格**並先說明用途，不要整包拉。

## 機密值不輸出到主控台

- **API Key**：`Get-PbiApiKey` 內部使用即可，不要 `Write-Host` 或 echo 出來，也不要去讀金鑰檔（位置見下面的「API Key」）
- `appsettings.json` 現在沒有機密（金鑰已經搬走），但從舊版升級上來的那一份可能還留著一行失效的 `Security.ApiKey` ——
  需要哪個欄位就只取那個欄位，不要整份印出來

## 錯誤訊息會遮蔽資料內容

引擎的錯誤會引用資料，例如轉換失敗的值、重複的鍵值。查詢、健檢、寫入、重新整理與批次的錯誤都只留公式寫的字與模型裡的名稱，
其他引號裡的內容換成 `‹已遮蔽›`。需要知道是哪個值時，請使用者看服務主控台（黑窗），不要請他貼過來。

## 在 PowerShell 端過濾，不要在 context 裡過濾

PowerShell 管線中的資料**不會**進入 AI 的 context，只有最終輸出會。
善用這點：`Select-Object`、`Where-Object`、`Measure-Object` 都在本機執行。

```powershell
# ✅ 完整 schema 留在本機，只有計數進入 context
(Get-PbiSchema).Tables | Where-Object { $_.Measures.Count -gt 0 } | Measure-Object

# ❌ 全部倒進 context 之後才用眼睛找
Get-PbiSchema | ConvertTo-Json -Depth 6
```

---
## API Key

由**服務在第一次啟動時自己產生**，存在 `%LOCALAPPDATA%\PBI_AI_Bridge\api-key.txt` —— **不在專案資料夾裡**
（2026-10-08 從 `appsettings.json` 搬出來：專案資料夾會被複製、壓縮、分享，金鑰不該跟著走）。

- `tools/PBI-Bridge.ps1` 的 `Get-PbiApiKey` 會自動讀，**你不需要、也不應該自己去讀那個檔案**。
  `.claude/settings.json` 的權限規則禁止檔案工具讀寫 `%LOCALAPPDATA%\PBI_AI_Bridge\` 整個資料夾
- **不要 echo 到主控台**，不要寫死在任何腳本或文件裡。服務的黑窗也不再印出金鑰（連開頭幾碼都不印）
- 「找不到 API 金鑰檔」= 服務還沒用新版啟動過。請使用者關掉黑窗、重新雙擊啟動檔（不要自己去建那個檔案）
- 金鑰擋的是別的 Windows 帳號與別的網站，**不是用來防你的** —— 你本來就拿得到。防你的是伺服器端的檢查與確認視窗
- 「換成代號」的代號是從金鑰衍生的：金鑰重新產生（升級、或使用者刪掉金鑰檔）之後，代號會整批換新，
  先前對話裡記下的 `ID_xxxxxxxxxx` 就對不上了

