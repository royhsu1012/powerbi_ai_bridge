# 修改服務本身：專案結構、建置與重啟

> 這是 [AGENTS.md](../AGENTS.md) 的延伸，用到才讀：要改服務的程式（`src\`）、設定檔、啟動檔、hook 或 `tools\*.ps1` 之前，先把這一份讀完。
> 資料保護、防毒相容與確認視窗的規矩一律以 AGENTS.md 為準。

## 專案結構

```
PBI_AI_Bridge/
├── AGENTS.md                      ← 所有 AI 代理共用的工作規範：每次對話都會載入，上限 9,000 字元 —— 加東西之前先想能不能放進 docs\
├── CLAUDE.md                      ← 只引用 AGENTS.md（裡面那一行 @AGENTS.md），讓 Claude Code 載入同一份
├── README.md                      ← 產品首頁：一頁介紹與快速開始
├── docs/                          ← 給 AI 的延伸規範，用到才讀（AGENTS.md 第 7 節列出什麼時候讀哪一份）
│   ├── README.md                  ← 文件索引：每份文件寫什麼、什麼時候讀
│   ├── manual.md                  ← 使用說明書，給人看的完整說明都寫在這裡
│   ├── data-protection.md         ← 資料保護的細節：寫法對照、被擋下時的步驟、等級、DMV、M 腳本
│   ├── model-editing.md           ← 讀寫模型的細節：現況摘要、重新整理、存檔、快照、計算群組
│   ├── power-query.md             ← 讀寫 Power Query（M）的流程
│   ├── pbip-report-editing.md     ← 直接改 PBIP 報表檔的步驟與踩過的坑
│   ├── troubleshooting.md         ← 錯誤訊息與狀態碼對照
│   ├── pbi-pitfalls.md            ← DAX／M／報表檔／PowerShell 的通用坑（症狀 → 原因 → 做法 → 驗法）
│   ├── service-development.md     ← 本文件
│   ├── plan/                      ← 開發用：workflow.md（流程與守門規則，每次開工先讀）、structure.md（模組與套件的位置）、
│   │                                 upstream-sources.md（微軟元件的官方頁面與版本）、owner-todo.md（等使用者處理的事）
│   └── decisions/                 ← 記錄：problem-log.md（每個問題與對應的檢查）、plan-change-requests.md、階段回顧
├── PBI AI Bridge.bat                ← 唯一的啟動檔（自動偵測階段：已在跑就開儀表板 → 缺 SDK／套件時詢問並安裝 → 程式有改才編譯 → 起服務）
│                                     ⚠️ 只能有 ASCII 字元、行尾必須 CRLF（cmd 以位元組定位，否則 goto 會錯位）。
│                                     畫面文字在 tools\launcher-text.txt，.bat 只寫代號（call :SAY 代號）
├── .mcp.json                     ← Claude Code 的 MCP 連線設定；標頭由 tools\Get-McpHeaders.ps1 提供。入口在 Endpoints\Mcp.cs，工具在 src\Core\Mcp\
├── src/Console/PowerBI_Visualizer.html ← 網頁儀表板：總覽、資料保護、模型、資料表說明、客製五個分頁，加上左下角的「API 文件」（使用者在「資料保護」逐欄設定 AI 能讀什麼）。
│                                     由服務在 http://localhost:5500/ 提供並帶入金鑰（直接雙擊會自動轉址）
├── data_catalog/                  ← 資料表說明，使用者自己放的（也可以放在上一層）。公司內部的內容，不進 repo 與分享包。
│                                     格式與更新方式見 docs/data-catalog.md，由 src/Core/Packs/DataCatalog.cs 讀
├── tools/
│   ├── guard/                     ← 守門程式。policy.txt 是唯一的規則來源：hook.ps1（代理動手之前）與 guard.sh（提交與 CI）都讀它。
│   │                                 規則的意思、被擋下時怎麼辦見 docs\plan\workflow.md。改這個資料夾要使用者同意
│   ├── PBI-Bridge.ps1             ← PowerShell 輔助函式（一律用這個呼叫 API）⚠️ 必須保留 UTF-8 BOM
│   ├── Test-DataGuard.ps1         ← 資料保護紅隊測試（只回報擋下與否，不印出資料）。要開著服務與 Power BI
│   ├── Test-BridgeClient.ps1      ← 用戶端自我檢查，不需要服務：BOM／控制字元／啟動檔編碼與畫面文字，
│                                     以及每個函式送出的請求。**改過 tools\*.ps1、hook 或啟動檔之後一定要跑**
│   ├── Build-ShareBundle.ps1      ← 打包分享版 zip 到 dist\：白名單複製 → 外洩掃描（命中就不產生 zip，只印檔名:行號:規則）。
│                                     新增要分享的檔案時加進它的白名單；改過規則跑 -SelfTest。⚠️ 必須保留 UTF-8 BOM
│   └── launcher-text.txt          ← 啟動檔畫面上的所有中文（UTF-8，「代號|文字」一行一行）。
│                                     視窗切到 65001 讀它，之後不切回（切碼頁會讓 Windows Terminal 清掉整個畫面）；
│                                     服務自己判斷：不在 Windows Terminal（沒有 WT_SESSION）就印文字標記，不印 emoji
├── src/PbiBridge.sln              ← 四個專案（測試在 tests\）。相依方向固定：主機 → Desktop 連接層 → Core
├── src/Core/                      ← 不依賴 Power BI 與網頁的部分（不准引用 TOM、ADOMD、ASP.NET，測試會檢查）
│   ├── Guard/                     ← 資料保護的判定：DataGuard.cs（等級、代號）與 .Scan／.Derivations／.Policy／.Checks、DmvGuard.cs（DMV 白名單）、KnownFunctions.cs
│   │                                （內建 DAX 函式清單，Power BI 出新函式要補）。改這裡的 PR 需要使用者的標籤
│   ├── Approval/                  ← 暫停確認的計時（ConfirmPause.cs）、關閉保護認的是哪一份（ModelIdentity.cs）。確認視窗本身在主機的 Approval/
│   └── Operations/                ← 請求的型別、連接層的介面與執行結果，以及改名時改寫 DAX 引用（DaxRename.cs）
├── src/Connectors/Desktop/        ← 連接執行中的 Power BI Desktop：找實例、讀寫模型、執行查詢、模型健檢，以及 Power BI 本身的重新載入與截圖（DesktopBridge.cs、ReportPages.cs、SnapshotGuard.cs）。
│                                    模型裡多了一種放 DAX 的地方時加進 ModelDax.cs，改名與健檢都靠它
├── tests/Core.Tests/              ← 離線測試，不需要服務與 Power BI。verdicts.txt 是每個保護案例的判定，只能變嚴。
│                                    Desktop/ 用記憶體裡的假模型測寫入、改名與健檢，改寫入動作時先在這裡加案例
├── src/Host/                      ← C# 橋接服務（主機）。專案檔叫 pbibridge_csharp.csproj
│   ├── Program.cs                 ← 只有啟動與組裝
│   ├── Endpoints/                 ← API 端點，一段一檔；ConnectorCalls.cs 把連接層的結果轉成 HTTP 回應
│   ├── Stores/                    ← 金鑰、逐欄保護設定、報表風格的存取
│   ├── Approval/                  ← 確認視窗，以及分辨請求是不是使用者本人送的
│   ├── Save/                      ← 送出 Ctrl+S 與磁碟驗證
│   ├── ReportValidation/          ← 報表健檢（讀 PBIP 的報表資料夾）
│   ├── appsettings.template.json  ← 設定範本（可分享；啟動檔第一次執行時由它產生 appsettings.json）
│   └── appsettings.json           ← 資料保護的通用規則等設定（沒有機密 —— 金鑰不在這裡，見下方「專案資料夾之外」）
│                                     ⚠️ 這裡「沒有」目標檔案路徑 —— 見 AGENTS.md 開頭的說明
├── .githooks/pre-commit           ← 提交前跑一遍檢查：建置、用戶端自我檢查、打包自我測試；單元測試預設只在 CI 跑（見 docs\plan\workflow.md）。被擋下就回報，不要跳過
├── .github/workflows/check.yml    ← CI 對每個 PR 跑同一套檢查
├── .claude/
│   ├── settings.json              ← PreToolUse hook 設定，以及禁止檔案工具讀寫保護設定資料夾的權限規則
│   └── hooks/guard-data-access.ps1 ← 舊的那一支，規則已經都在 tools\guard\policy.txt（要不要移除由使用者決定）。檢查 Bash／PowerShell 指令的文字，擋掉繞過橋接服務的寫法：直接連 ADOMD、
│                                     手刻 HTTP 請求、指令裡出現保護設定資料夾。只看指令文字 —— 指令裡只是「提到」
│                                     那些字串（提交訊息、heredoc 寫文件）也會被擋，那種情況改用 Write／Edit／Grep 工具
│                                     ⚠️ stdin 必須以 UTF-8 讀取：用系統碼頁（cp950）讀，專案路徑的中文會讓
│                                        JSON 解析失敗，而腳本解析失敗時是放行 —— hook 會變成全部放行而且毫無徵兆
├── packs/                         ← 風格文件：一個資料夾一份（pack.yaml ＋ guide.md），服務每次請求現讀（src/Core/Packs/StylePacks.cs）。
│                                     只有 README.md 與 style.neutral 進版控與分享版；自己加的資料夾被 .gitignore 排除
├── my-data/                       ← 使用者的記錄，全部不進版控與分享版。2027-01 之前散在最外層，啟動檔會自動搬進來
│   ├── audit/                     ← 查詢稽核記錄（每月一檔，TSV，服務自動建立）。只記查詢文字與判定結果，不記回傳值
│   ├── snapshots/                 ← 模型快照，每個模型一個子資料夾 <檔名>_<路徑雜湊>（服務自動建立）
│   └── PowerQuery_Scripts/        ← M 腳本備份 (.pq)，子資料夾命名相同，Get-PbiMQuery 第一次執行時建立
└── dist/                          ← 分享版 zip（Build-ShareBundle.ps1 的輸出，.gitignore 排除）

（專案資料夾之外 —— 整個 %LOCALAPPDATA%\PBI_AI_Bridge\ 都不要用檔案工具或指令去讀寫）
%LOCALAPPDATA%\PBI_AI_Bridge\api-key.txt
                                   ← API 金鑰。服務第一次啟動時產生；Get-PbiApiKey 會自己讀
%LOCALAPPDATA%\PBI_AI_Bridge\protection\<檔名>_<雜湊>.json
                                   ← 每個模型的逐欄保護設定。刻意不放在專案資料夾：那是 AI 平常讀寫檔案的地方。
                                     只由服務讀寫 —— 不要碰（指令列與檔案工具都有規則在擋，但沒被擋到也不要碰）。
                                     設定跟著「模型」走：先比完整路徑，對不上就靠資料行的固定代號（LineageTag）認，
                                     所以搬家、改名、另存新檔、從 Power BI 裡面開啟都還在
%LOCALAPPDATA%\PBI_AI_Bridge\report-style.json
                                   ← 每份報表選的報表風格（default，或一份風格文件的 id），使用者在儀表板切換。
                                     只照完整路徑認（不知道路徑時用視窗標題）：搬家、改名之後回到預設 —— 這只是偏好，不做內容比對
```

**不要在這裡放特定模型的產物**（資料字典、schema 匯出、單一模型的備份）。
這種東西會過期，而過期的參考資料比沒有更糟 —— 需要時用 `Get-PbiSchema`、
`Get-PbiMeasures`、`Get-PbiMQuery` 取得當下的真實狀態。

這個資料夾**只放通用 PBI 開發工具**。不相干的專案請放到這個資料夾外面、各自獨立的地方，
不要混進來 —— 混在一起會讓 `.gitignore`、專案結構、與這份文件全部失真。

## 建置指令

```powershell
dotnet build .\src\Host -c Release
```

改完任何 `.cs` 或 `.csproj` 都必須重新建置，**並重啟服務**才會生效。

服務開著的時候，`Release` 的輸出檔被它鎖住。這時用另一個組態檢查編譯與離線測試，不會碰到執行中的檔案：

```powershell
dotnet test .\src\PbiBridge.sln -c GuardCheck
```

**重啟服務的正確流程（不要自己動手，會觸發防毒）：**

1. 請使用者**自己關掉**主控台視窗（或在該視窗按 Ctrl+C）
2. 使用者回報關好了 → 你才跑 `dotnet build`
   （服務沒停時 DLL 被鎖住，會出現 `MSB3027 檔案鎖定者` —— 那不是程式碼有問題，
   編譯本身是過的，只是複製不進 `bin`）
3. 建置成功 → 請使用者**雙擊 `PBI AI Bridge.bat`**，並保持視窗開啟
4. 使用者回報啟動了 → 你再 `Test-PbiBridge` 驗證

**不要用 `Stop-Process` 停服務，也不要用 `Start-Process` 啟動剛編出來的 `.exe`。**
這兩個動作連在一起（終止行程 → 執行新編譯的未簽章執行檔）是防毒的高危特徵組合。

### ⚠️ 改 `appsettings.json` 不會立刻生效

服務啟動時會 `SetCurrentDirectory(AppContext.BaseDirectory)`，讀的是
**`bin\Release\net10.0\appsettings.json`** —— 那是建置時複製過去的副本，不是 `src\Host\` 那份。

改完設定請使用者**關掉黑窗、重新雙擊啟動檔** —— 啟動檔每次啟動都會把 `src\Host\` 那份**直接複製**到 bin（不看時間戳）。
不經過啟動檔、只跑 `dotnet build` 則不保險，因為 MSBuild 是**依時間戳做增量複製**：
如果你是還原備份或用較舊的檔案覆蓋，時間戳沒變新，建置會直接跳過複製，設定依然是舊的。

不經過啟動檔時的保險做法：

```powershell
(Get-Item .\src\Host\appsettings.json).LastWriteTime = Get-Date
Copy-Item .\src\Host\appsettings.json .\src\Host\bin\Release\net10.0\ -Force
```

**驗證方式**：比對兩份的 `Get-FileHash`，或看服務啟動時印出的設定摘要。
不要假設「我改了檔案所以生效了」。
