# 階段 0 開工指示（給 Claude Code）

> 開工前先完成準備階段（`prep-guardrails.md`）。流程照 `workflow.md`，這一份只寫階段 0 特有的內容。
> 要找某個主題對應到原本程式的哪一段、之後搬到哪個模組，查 `index.md`。
> 資料保護、防毒相容與重啟服務的規矩以 `CLAUDE.md` 與 `docs/service-development.md` 為準。

## 目標

不改任何行為，把 `pbibridge_csharp/Program.cs`（5,447 行）拆成有邊界的專案，並建立不需要 Power BI 就能跑的自動測試。

順序是先有安全網再搬：先替保護引擎建好語料測試，之後每搬一步都要讓這些測試通過。

這一階段**不做**：MCP 介面、內容包、確認開關、建議等級、微軟 MCP 的連接、安裝程式、Fabric。

## 這一階段的限制

三個區、兩道檢查與四件判斷的事都在 `workflow.md`，這裡不重複。這一階段另外有四條：

1. **行為不變。** 所有 `/api/*` 端點的路徑、請求、回應欄位、狀態碼、判定代碼（`BLOCKED-*`）都不能變。`tools/PBI-Bridge.ps1` 不改。
2. **保護邏輯只搬不改。** `DataGuard` 的程式用剪下貼上的方式搬移，不重寫、不順手改善。發現疑似問題，記在 `docs/decisions/phase0-findings.md`，不要修。唯一的例外是步驟 7。
3. **不要自己停止或啟動服務，不要執行剛編譯出來的執行檔。** 需要重啟時請使用者動手，流程在 `docs/service-development.md`。
4. **不新增、不升級 NuGet 套件**，測試專案的 xUnit 除外。新增套件的 PR 需要使用者的標籤。

## 目標結構

主機專案留在 `pbibridge_csharp/` 原地、名稱不變。啟動檔、打包腳本與輸出路徑 `bin\Release\net8.0` 都依賴這個位置。

```
pbibridge_csharp/            主機：啟動、組裝、端點、確認視窗、存檔、設定與金鑰的檔案讀寫
  Program.cs                 只剩啟動與組裝
  Endpoints/                 依原本的段落分檔
  Approval/                  HumanConfirm、HumanPresence、OpenTickets、DashboardRequest
  Stores/                    ApiKeyStore、ProtectionStore、ReportStyleStore
  Save/                      存檔（SendKeys）與磁碟驗證
  ReportValidation/          PBIP 報表健檢
src/
  Core/                      不引用 TOM、ADOMD、ASP.NET、Windows 視窗
    Guard/                   DataGuard 的掃描、定義展開、判定、代號、列數上限、DMV 白名單
    Operations/              請求與回應的 record、OpException
  Connectors/
    Desktop/                 TOM 寫入（Op*）、批次、ADOMD 查詢、多實例探索、模型健檢、
                             從 TOM 與 DMV 載入 Derivations
tests/
  Core.Tests/                保護引擎的語料測試（xUnit）
```

相依方向只有一種：`pbibridge_csharp` → `Connectors/Desktop` → `Core`。`Core` 不引用任何其他專案。

為之後的階段先守住兩件事：

- `Connectors/Desktop` 對外的介面不要出現連接埠、行程、檔案路徑這些 Desktop 才有的概念。之後還有 PBIP 資料夾與 Fabric 工作區兩種目標，目標要能用同一個抽象的識別表示。這一階段只需要把介面的形狀留對。
- 保護設定繼續用資料行的 LineageTag 認模型，不要改成用路徑或連接埠。

## `Program.cs` 的段落對照

行號是 2026-10-23 那一版的位置，以檔案裡的段落註解為準。

| 段落 | 約略行號 | 搬到 |
| --- | --- | --- |
| 請求 record、`OpException` | 27–112 | `src/Core/Operations/` |
| 多實例探索、`GateLease` | 124–414 | `src/Connectors/Desktop/` |
| 寫入操作 `Op*` | 414–1024 | `src/Connectors/Desktop/` |
| 批次派送 | 1024–1067 | `src/Connectors/Desktop/` |
| 模型健檢 | 1067–1200 | `src/Connectors/Desktop/` |
| 報表健檢（PBIP 報表資料夾） | 1200–1547 | `pbibridge_csharp/ReportValidation/` |
| 存檔（模擬 Ctrl+S）、`SaveScope` | 1547–1773 | `pbibridge_csharp/Save/` |
| 資料保護 `DataGuard`：`Level`、`Tok`、`Scan`、`Derivations`、`Expanded`、`Policy` | 1791–2914 | `src/Core/Guard/` |
| `ApiKeyStore`、`ReportStyleStore`、`ProtectionStore` | 2914–3383 | `pbibridge_csharp/Stores/` |
| 本人確認：`HumanConfirm`、`DashboardRequest`、`HumanPresence`、`OpenTickets` | 3383–3565 | `pbibridge_csharp/Approval/` |
| 啟動、CORS、Host 檢查、金鑰驗證 | 3660–3793 | `pbibridge_csharp/Program.cs` |
| 端點：讀取、資料保護、全開放、查詢、DMV、報表風格、存檔與重新整理、快照與還原、寫入、批次 | 3793–5447 | `pbibridge_csharp/Endpoints/`，一個段落一個檔案 |

## 已知的坑

1. **啟動檔只看兩個檔案決定要不要重新編譯。** `🚀啟動PBI終極儀表板.bat` 第 145 行只比對 `Program.cs` 與 `pbibridge_csharp.csproj` 的修改時間。拆檔之後要改成檢查 `pbibridge_csharp/` 與 `src/` 下所有的 `.cs` 與 `.csproj`。這個檔案只能有 ASCII 字元、行尾必須是 CRLF，畫面文字在 `tools/launcher-text.txt`。第 73 行會檢查 `Program.cs` 是否存在，所以 `Program.cs` 要留在原位。
2. **打包腳本是逐檔白名單。** `tools/Build-ShareBundle.ps1` 列的是 `pbibridge_csharp\Program.cs` 等個別檔案。新增的原始檔要進白名單。
3. **`.gitignore` 只排除 `pbibridge_csharp/bin` 與 `obj`。** 新專案的 `bin/`、`obj/` 也要排除。
4. **`DataGuard` 是巢狀的 static class，設定讀進靜態欄位。** 這一階段維持 static，先求行為不變。
5. **`DataGuard` 只有兩處用到 TOM 與 ADOMD。** `Derivations.FromModel(Model)`（約 2264 行）與 `LoadDerivations(AdomdConnection)`（約 2317 行）。`ScanDax`、`ExpandDerivations`、`CheckQuery`、`CheckResultColumns` 吃的都是純資料。`Derivations` 這個資料結構留在 `Core`，那兩個載入函式搬到 `Connectors/Desktop`，回傳 `Core` 的 `Derivations`。
6. **代號用的金鑰是從 API 金鑰衍生的。** `Core` 只接收金鑰位元組，不自己讀檔。
7. **服務啟動時會把工作目錄切到 `AppContext.BaseDirectory`**，讀的是 `bin\Release\net8.0\appsettings.json`。不要改輸出路徑。
8. **`DataGuard.Audit` 直接寫稽核檔。** 路徑是主機啟動時設進靜態欄位 `AuditPath` 的。這一階段原樣搬進 `Core`。測試不設路徑，就不會寫檔。

## 步驟

每一步結束時 `git guard check` 都要通過。

### 步驟 1：起點與驗收

- 建分支 `refactor/phase-0`，確認 `git guard check` 通過。
- 請使用者開著服務與 Power BI 跑一次 `tools/Test-DataGuard.ps1`，把每個案例擋下與否（不含資料）存成 `docs/decisions/phase0-baseline.md`。`tools/Test-BridgeClient.ps1` 通過與失敗的項目數也記在裡面。
- 把下面「驗收條件」裡由程式驗證的項目寫成 `tools/guard/accept.sh`，全部通過時結束代碼是 0。這時大部分應該是失敗的。

### 步驟 2：安全網

在搬任何程式之前，先讓保護引擎有離線測試。

- 建 `tests/Core.Tests`（xUnit），直接引用現在的主機專案，呼叫 `DataGuard` 的 `ScanDax`、`ExpandDerivations`、`CheckQuery`、`CheckResultColumns`。
- 為了讓測試呼叫得到，只允許兩種修改：存取修飾詞，以及加上 `InternalsVisibleTo`。邏輯一行都不改。做不到就停下來回報。
- 案例是資料驅動的，每一筆是：查詢、政策、模型目錄、預期判定。模型目錄用程式建一個假的 `Derivations`，不連 Power BI。
- 案例來源：`tools/Test-DataGuard.ps1` 的每一個攻擊案例與放行案例；`CLAUDE.md` 裡「寫法對照」「量值參考不算欄位」「整個不能用的寫法」三段的每一個例子。
- 測試把每個案例的判定寫成判定表 `tests/Core.Tests/verdicts.txt`，提交進 repo，並斷言實際判定與判定表一致。格式是一行一個案例：案例編號、Tab、`blocked` 或 `allowed`。對得上的案例，判定必須與基準相同。
- CI 已經會比對這份判定表（保護只能變嚴），不用另外寫。
- 請使用者手動跑第一次 `dotnet test`，確認公司防毒沒有反應，結果記進基準檔。沒有反應就由使用者執行 `git config pbi.localTests true`，之後提交時與 `git guard check` 都會在本機跑測試。有反應就維持只在 CI 跑。

### 步驟 3：建立方案與空專案

- 建 `PbiBridge.sln`（守門程式認這個檔名來決定要建置與測試什麼），加入 `src/Core`、`src/Connectors/Desktop`，以及原本的 `pbibridge_csharp` 與 `tests/Core.Tests`。
- 設好專案參考。TOM、ADOMD、`System.Management` 的套件參考從主機移到 `Connectors/Desktop`。
- 處理「已知的坑」第 1、2、3 項。第 1 項照 `workflow.md` 的三步處理：記一筆問題，在 `tools/Test-BridgeClient.ps1` 加一項檢查（啟動檔的比對範圍涵蓋所有 `.cs` 與 `.csproj`），再修。

### 步驟 4：搬 `Core`

- 先搬請求 record 與 `OpException`，再搬 `DataGuard`，照「已知的坑」第 5、6 項切開。
- 測試專案改成引用 `Core`，不再引用主機。判定表不能有任何變動。
- 加一個測試：`Core` 的組件參考裡沒有 `Microsoft.AnalysisServices`、`Microsoft.AspNetCore`、`System.Windows.Forms`。
- 把保護引擎放進同意區：在 `tools/guard/policy.txt` 加一行 `consent src/Core/Guard/*`，並在 `.claude/settings.json` 的詢問規則加上 `Edit(/src/Core/Guard/**)`。之後這個資料夾的每一次修改都要使用者同意。

### 步驟 5：搬 `Connectors/Desktop`

- 多實例探索、`Op*`、批次、模型健檢、查詢執行、`Derivations` 的兩個載入函式。

### 步驟 6：整理主機

- 端點依段落分檔，`Stores`、`Approval`、`Save`、`ReportValidation` 各自成檔。
- `Program.cs` 只剩啟動與組裝。
- 請使用者用啟動檔重啟服務，再跑一次 `tools/Test-DataGuard.ps1`。

### 步驟 7：使用者定義函式（這一階段唯一允許的行為變更，獨立 commit）

DAX 使用者定義函式在 2026 年 6 月正式發布。目前的定義展開涵蓋量值、計算資料行、計算表、計算群組，不含函式。

- 先加語料案例：模型裡有一個函式把受限欄位包起來（例如函式內容是 `MAX(Customers[name])`），查詢呼叫這個函式；另一個案例是查詢自己用 `DEFINE FUNCTION` 定義同樣的東西。預期兩者都被擋下。
- 案例沒有被擋下時：把函式定義加進定義展開。另外，呼叫的名稱既不是已知的 DAX 函式、也展開不到定義時，一律擋下。
- 這一步會改到 `src/Core/Guard/`，PR 需要使用者的標籤。判定表只會多出被擋下的案例，所以「保護只能變嚴」會通過。
- 讀取模型函式可能需要較新的 TOM 套件或對應的 DMV。需要升級套件時先停下來問。

### 步驟 8：收尾

- 更新 `docs/service-development.md` 的專案結構一節，以及 `docs/plan/index.md` 的行號與模組對照。
- 寫 `docs/decisions/phase-0-retro.md`，貼上 `git guard check` 的輸出。
- 開 PR。

## 驗收條件

由 `tools/guard/accept.sh` 驗證（`git guard check` 會執行它）：

- `dotnet build` 沒有錯誤，`dotnet test` 全過。
- `tools/Test-BridgeClient.ps1` 的結果與基準一致，並包含啟動檔比對範圍的檢查。
- `tools/Build-ShareBundle.ps1 -SelfTest` 通過。
- `src/Core` 沒有引用 TOM、ADOMD、ASP.NET、Windows Forms。
- `Program.cs` 少於 300 行。
- 判定表裡，步驟 2 建立的每個案例判定都沒有變。
- 把受限欄位包進函式的兩個案例都被擋下。
- 問題記錄的每一筆都指向一個存在的檢查。

由使用者實機確認，結果記在回顧裡：

- 用啟動檔重啟後服務正常，修改任何 `.cs` 之後啟動檔都會重新編譯。
- `tools/Test-DataGuard.ps1` 的結果與基準一致。
