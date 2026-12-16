# 階段 0 拆檔計畫

依據 `docs/plan/phase-0-kickoff.md`。行號是 `Program.cs` 在 `6c2c940` 的位置（5,447 行，拆檔前沒有再變過）。

分支 `refactor/phase-0` 從 `chore/guardrails`（`c925060`）切出，因為 `main` 還沒有守門程式。`chore/guardrails` 合併之後才開階段 0 的 PR，否則 PR 會混進準備階段的 commit。

## 搬移的做法

- **剪下貼上，縮排也不動。** 搬過去的程式保留原本的縮排，逐行比對才看得出有沒有改到內容。
- **命名空間維持 `PBIBridgeCSharp`。** 只分組件，不改名，呼叫端因此不用跟著改。
- **主機用 `partial class Program` 分檔。** 原本互相呼叫的靜態函式不用加前綴。搬進其他組件的函式用 `using static` 引入，理由相同。
- **每搬一步就做逐行比對。** 把新檔案的所有行與 `6c2c940` 的 `Program.cs` 比對，多出來與少掉的行必須都在該步的 commit 訊息裡說明得出原因（命名空間、`using`、存取修飾詞、函式外殼、呼叫端改名）。

## 步驟 2 需要的最小修改

只有三處，都屬於允許的兩種修改：

| 位置 | 現在 | 改成 | 原因 |
| --- | --- | --- | --- |
| 第 1813 行 | `static class DataGuard` | `internal static class DataGuard` | 它是 `Program` 裡的私有巢狀類別，測試看不到 |
| 第 1858 行 | `static string Norm` | `internal static string Norm` | 假模型的 `Derivations.ColumnNames` 要存正規化後的名稱，測試不能自己重寫一份規則 |
| `pbibridge_csharp.csproj` | 沒有 | `<InternalsVisibleTo Include="Core.Tests" />` | 讓測試組件看得到 `internal` |

`ScanDax`、`ExpandDerivations`、`CheckQuery`、`CheckResultColumns`、`Derivations`、`Policy` 已經是 `public`，不用改。

測試的政策用靜態欄位設定（`Enabled`、`DenyColumns`、`MoneyColumns`、`AllowColumns` 與三個列數上限），因此測試不能平行執行。

## 目標檔案

### `src/Core`（不引用 TOM、ADOMD、ASP.NET、Windows Forms）

| 檔案 | 內容 | 原本的行號 |
| --- | --- | --- |
| `Operations/Requests.cs` | 請求 record | 37–109 |
| `Operations/OpException.cs` | `OpException` | 111–115 |
| `Guard/DataGuard.cs` | `DataGuard` 全部，扣掉下面兩個載入函式 | 1791–2901 |
| `Guard/AllowedDmvViews.cs` | DMV 白名單 | 2902–2912 |

`DataGuard` 內部沒有呼叫主機的任何函式，用到 TOM／ADOMD 的只有 `Derivations.FromModel`（2264）與 `LoadDerivations`（2317），已逐行確認。

### `src/Connectors/Desktop`

| 檔案 | 內容 | 原本的行號 |
| --- | --- | --- |
| `PbiInstance.cs`、`InstanceDiscovery.cs` | 多實例探索、依名稱或連接埠挑選目標 | 26–35、124–253 |
| `ModelGate.cs` | 每個模型一把的讀寫鎖 | 256–278 |
| `ModelSession.cs` | 連線、執行、存檔 | 280–313 |
| `ModelHelpers.cs`、`SchemaReader.cs` | `FindTable`、`FindColumn`、`ParseDataType`、`ExtractSchema` | 316–413 |
| `ModelOperations.cs` | `Op*` 與批次派送 | 414–1066 |
| `ModelValidation.cs` | 模型健檢 | 1067–1199 |
| `DerivationLoader.cs` | `FromModel`、`LoadDerivations` | 2263–2280、2306–2454 |
| `QueryRunner.cs` | 查詢執行（`RunAdomd`）與 `GuardOutcome` | 3551–3557、4333–4562 |

### `pbibridge_csharp`（主機）

| 檔案 | 內容 | 原本的行號 |
| --- | --- | --- |
| `Program.cs` | 啟動、組裝、CORS、Host 檢查、金鑰驗證、網頁、找專案根 | 1776–1789、3610–3791、5434–5447 |
| `ConsoleSymbolWriter.cs`、`TextHelpers.cs` | 主控台符號、`OneLine`、`Quoted`、`CollapseWhitespace`、`StripLeadingComments` | 3559–3608、1667–1679、337–361 |
| `ReportValidation/ReportValidator.cs` | 報表健檢 | 1200–1546 |
| `Save/SaveScope.cs`、`Save/SendSave.cs` | 存檔範圍與磁碟驗證、Ctrl+S | 1547–1772 |
| `Stores/` | `ApiKeyStore`、`ReportStyleStore`、`ProtectionStore`、`ModelKey` | 2914–3382 |
| `Approval/` | `HumanConfirm`、`DashboardRequest`、`HumanPresence`、`OpenTickets`、`DataShapeGate`（Power Query 變更的確認） | 3383–3549、5193–5254 |
| `Endpoints/Read.cs` | 讀取 | 3793–3866 |
| `Endpoints/Protection.cs` | 逐欄設定 | 3867–4145 |
| `Endpoints/AllOpen.cs` | 一鍵關閉與恢復 | 4146–4329 |
| `Endpoints/Query.cs` | 查詢、DMV | 4564–4738 |
| `Endpoints/ReportStyle.cs` | 報表風格 | 4739–4771 |
| `Endpoints/SaveAndRefresh.cs` | 存檔、重新整理 | 4772–4929 |
| `Endpoints/Snapshots.cs` | 快照、還原 | 4930–5192 |
| `Endpoints/Writes.cs` | 單一寫入 | 5256–5363 |
| `Endpoints/Batch.cs` | 批次 | 5363–5432 |

## 三個要切開的地方

其餘都是整段搬移，只有這三處原本把兩層混在一起：

1. **挑選目標。** `ResolveInstance` 從 `HttpContext` 讀 `X-PBI-Target`。主機留下讀標頭的外殼，挑選規則搬到 `InstanceDiscovery.Resolve(string? target)`。
2. **執行與回應。** `RunModel` 與 `RunAdomd` 直接回傳 `IResult`。連接層改成回傳「狀態碼＋內容」，主機再轉成原本的 `Results.Ok`、`BadRequest`、`NotFound`、`Json`、`Problem`，所以呼叫端收到的回應不變。
3. **查詢時的保護設定。** `RunAdomd` 直接呼叫主機的 `ProtectionStore`。改成由主機傳入一個函式：給它 `Derivations`，回傳逐欄等級、是否全開放與問題說明。設定檔的讀寫留在主機。

連接層對外用 `IModelTarget`（一個識別字串與一個顯示名稱）指稱模型。`PbiInstance` 以明確介面實作的方式提供它：`/api/instances` 會把 `PbiInstance` 直接序列化，多一個公開屬性就會改變回應。只有 Desktop 才有的功能（存檔、快照資料夾、`/api/pbi-info`）才直接使用 `PbiInstance`。

## 連帶要改的檔案

| 檔案 | 修改 | 步驟 |
| --- | --- | --- |
| `🚀啟動PBI終極儀表板.bat` 第 145 行 | 比對 `pbibridge_csharp/` 與 `src/` 下所有 `.cs`、`.csproj`。先記問題、先加檢查再修 | 3 |
| `tools/Test-BridgeClient.ps1` | 加一項：啟動檔的比對範圍涵蓋所有原始檔 | 3 |
| `tools/Build-ShareBundle.ps1` 第 53–54 行 | 新的原始檔進白名單；`-SelfTest` 加一項：會被編譯的原始檔都在白名單裡 | 3 起，每步補 |
| `.gitignore` | 排除 `src/`、`tests/` 的 `bin`、`obj` | 2 |
| `tools/guard/policy.txt`、`.claude/settings.json` | `src/Core/Guard/` 放進同意區 | 4 |
| `docs/service-development.md`、`docs/plan/index.md` | 專案結構、行號對照 | 8 |

## 每一步怎麼確認行為沒變

- 判定表 `tests/Core.Tests/verdicts.txt` 在步驟 2 建立之後，步驟 3 到 6 不能有任何一行變動。
- 逐行比對（見上）。
- 端點清單：從原始碼取出所有 `app.Map*` 的方法與路徑，與 `6c2c940` 相同。
- `tools/Test-BridgeClient.ps1` 的結果與基準相同。
- 步驟 6 的實機測試：`tools/Test-DataGuard.ps1` 的結果與基準相同。
