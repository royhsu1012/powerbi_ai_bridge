# 模組、套件與位置

每個模組現在在哪裡、最後要放哪裡、哪一個階段搬，以及它用到的套件。搬動或新增模組時更新這一頁。

盤點日期：2026-12-18。

## 分層

相依只往內：介面與連接器引用核心，彼此不互相引用。內容包只有資料與文字，不放程式。

| 層 | 放什麼 | 最終位置 |
|---|---|---|
| 核心 | 資料保護、操作的定義、確認與稽核的規則。不引用 TOM、ASP.NET、Windows 視窗 | `src/Core/` |
| 連接器 | 連到模型所在的地方，一個來源一個資料夾 | `src/Connectors/` |
| 介面 | 讓外部呼叫的入口 | `src/Surfaces/` |
| 主機與控制台 | 組裝、確認視窗、啟動、儀表板 | `src/Host/`、`src/Console/` |
| 內容包 | 風格、保護政策、健檢規則、代理設定。使用者可以替換 | `packs/` |

## 模組

| 模組 | 現在的位置 | 最終位置 | 階段 |
|---|---|---|---|
| 資料保護引擎 | `src/Core/Guard/` | 不變 | 0，完成 |
| 請求與回應的型別 | `src/Core/Operations/` | 不變，加上操作目錄 | 1 |
| 連接 Power BI Desktop | `src/Connectors/Desktop/` | 不變 | 0，完成 |
| Power BI Desktop 本身：狀態、重新載入、截圖 | `src/Connectors/Desktop/DesktopBridge.cs`（微軟的 Desktop Bridge）、`DesktopWindow.cs`（截圖前還原視窗、放到最上面）、`ReportPages.cs`（頁面用到的欄位）、`SnapshotGuard.cs`（截圖前的檢查）、`src/Host/Endpoints/Desktop.cs` | `src/Connectors/DesktopBridge/` | 3，提前做（見 `docs/decisions/plan-change-requests.md`） |
| HTTP 端點 | `src/Host/Endpoints/` | `src/Surfaces/Http/` | 4 |
| 給 AI 的 MCP 工具 | `src/Core/Mcp/`（協定、工具、文字輸出）、`src/Host/Endpoints/Mcp.cs`（HTTP 與權杖）。先做五個工具 | `src/Surfaces/Mcp/` | 1，進行中 |
| PowerShell 指令 | `tools/PBI-Bridge.ps1` | `src/Surfaces/PowerShell/`，只維持相容 | 1 之後凍結，4 搬 |
| 等級解析與通用規則 | `src/Host/Stores/ProtectionStore.cs`、`appsettings.json` | `src/Core/Policy/`，規則內容移到政策包 | 2 |
| 確認的規則 | `src/Host/Approval/` | 規則在 `src/Core/Approval/`，視窗在 `src/Host/` | 2 |
| 報表風格 | `src/Core/Packs/StylePacks.cs`（讀取與檢查）、`src/Core/Packs/StyleChoiceFile.cs`（每份報表的選擇）、`src/Host/Stores/ReportStyleStore.cs`、`Endpoints/ReportStyle.cs` | 風格包。第一步已完成：`packs/` 裡一個資料夾一份 | 2 |
| 模型健檢 | `src/Connectors/Desktop/ModelValidation.cs` | 檢查項目移到規則包 | 2 |
| 報表健檢 | `src/Host/ReportValidation/` | `src/Connectors/Pbip/` 與規則包 | 2、3 |
| 快照、稽核 | `Endpoints/Snapshots.cs`、`DataGuard.Audit` | `src/Core/Snapshot/`、`src/Core/Audit/` | 1 |
| 存檔 | `src/Host/Save/` | `src/Host/`，接上 Desktop Bridge 之後只當退路 | 3 |
| 啟動與組裝 | `src/Host/Program.cs` | 不變 | 完成 |
| 儀表板 | `src/Console/PowerBI_Visualizer.html` | 不變 | 完成 |
| API 說明 | `src/Console/PowerBI_Visualizer.html` 的「API 文件」分頁（`<template id="apiDoc">`），手寫 | 由操作目錄產生 | 1 |
| 啟動檔 | `PBI AI Bridge.bat`、`tools/launcher-text.txt` | `installer/` | 4 |
| 離線測試 | `tests/Core.Tests/`，寫入、改名與模型健檢的測試在 `Desktop/` | 不變，另加內容包的測試 | 2 |
| 實機測試 | `tools/Test-DataGuard.ps1` | `tests/live/` | 4 |

主機專案與儀表板原本排在階段 4 搬，2027-01-01 提前（見 `docs/decisions/plan-change-requests.md`）。專案檔與執行檔還叫 `pbibridge_csharp`，等階段 4 統一改名。`tests/` 留在最外層：CI 用 `main` 上的規則比對 `tests/Core.Tests/verdicts.txt`，換位置會被當成案例被刪除。

## 內容包

| 種類 | 現在的內容在哪裡 | 最終位置 | 階段 |
|---|---|---|---|
| 政策包 | `appsettings.template.json` 的欄名樣式，只認得英文 | `packs/policy.default/`、`packs/policy.zh-tw/` | 2 |
| 規則包 | 健檢的檢查項目，寫在程式裡 | `packs/rules.*/` | 2 |
| 風格包 | `packs/style.neutral/`：`pack.yaml`、`guide.md`、`theme.json`。服務只讀身分與指南的長度 | 公開版只附這份中性的範例，公司專屬的風格放各自的私有 repo。還要加：四層的分層、`layout.yaml`、`templates/`、`lint.yaml`、相容版本的檢查 | 2 |
| 代理包 | `AGENTS.md`、`CLAUDE.md`、`.claude/` | `packs/agent.*/`，安裝時產生各家的設定檔 | 1 |

## 套件

| 套件 | 現在 | 狀態 | 目標 | 誰用 |
|---|---|---|---|---|
| .NET | 10 | 支援到 2028-11-14。2026-12-18 由已停止支援的 .NET 8 換過來 | | 全部 |
| `Microsoft.AnalysisServices` | 19.120.4 | 2026-12-18 由已淘汰的 `Microsoft.AnalysisServices.NetCore.retail.amd64` 19.82.0 換過來 | | Desktop 連接器 |
| `Microsoft.AnalysisServices.AdomdClient` | 19.120.4 | 2026-12-18 由已淘汰的 `Microsoft.AnalysisServices.AdomdClient.NetCore.retail.amd64` 19.82.0 換過來 | | Desktop 連接器 |
| `Microsoft.Identity.Client`（自動帶入） | 4.83.3 | 換套件之後跟著升上來。原本的 4.56.0 有已知的低風險弱點 GHSA-x674-v45j-fwxw，新版還有沒有，沒查過 | 查一次 | 間接 |
| `System.Management` | 10.0.16 | 跟著 .NET 的主版本 | | Desktop 連接器 |
| `xunit`、`Microsoft.NET.Test.Sdk` | 2.9.2、17.11.1 | xunit 2 已淘汰 | `xunit.v3` | 只有測試 |
| `ModelContextProtocol` | 未使用 | 官方 C# SDK，2.4.1。只做工具時自己寫約 150 行就夠，暫時不加 | 需要工具以外的功能時再評估 | `src/Surfaces/Mcp/` |

核心專案沒有任何套件，這一點要維持。版本與支援期限是 2026-12-18 從官方頁面與 `dotnet list package` 讀到的，連結在 [upstream-sources.md](upstream-sources.md)。

**.NET 與兩個微軟套件已經在 2026-12-18 換完，離線測試與實機測試都跑過（見 [owner-todo.md](owner-todo.md)）。** 下次再換時一起要改的地方：四個 `.csproj`、啟動檔的 SDK 檢查與輸出路徑、`tools/launcher-text.txt`、`check.yml`、打包腳本的檢查、使用說明書的需求與套件清單。換完要重跑判定表、實機測試與回應比對，因為兩個微軟套件負責所有的讀寫。

## 要優化的地方

| 項目 | 現況 | 做法 | 階段 |
|---|---|---|---|
| 過期的執行環境與套件 | .NET 與微軟套件已換完，見上表。剩測試用的 xunit 2 | 換成 `xunit.v3` | 1 之前 |
| 查詢結果與模型結構太長 | PowerShell 端已完成：`Get-PbiMap` 與 `-Text` | MCP 轉接層沿用同一種格式，HTTP 格式不變 | 1 |
| API 說明手寫 | 一個 HTML 檔，要人工保持一致 | 由操作目錄產生 | 1 |
| 單檔太長（上限 400 行） | C# 已完成：`DataGuard.cs` 拆成 5 個檔案，`ModelOperations.cs` 拆成 7 個，逐行比對沒有改動。剩下 `tools/PBI-Bridge.ps1`（約 1,600 行） | 階段 1 之後凍結，不拆 | 完成 |
| 儀表板是單一檔案 | `src/Console/PowerBI_Visualizer.html` 約 2,900 行 | 拆成樣式、程式與文字資源 | 4 |
| 內部名稱不一致 | 命名空間 `PBIBridgeCSharp`，組件 `PbiBridge.*` | 產品名稱定案後一次改完 | 4 |
| 兩支 hook 檢查同一組規則 | `.claude/hooks/guard-data-access.ps1` 的 5 條樣式都已在 `tools/guard/policy.txt` | 由使用者決定要不要移除舊的那支。移除後每個指令少啟動一次 PowerShell | 使用者 |
| 沒有授權檔 | repo 是公開的，但沒有 `LICENSE` | 由使用者決定授權方式 | 使用者 |

## 盤點結果

| 範圍 | 結果 |
|---|---|
| 47 個 API 端點 | 都有指令或儀表板在用。API 說明有沒有漏，由 `tools/Test-BridgeClient.ps1` 檢查 |
| PowerShell 指令、啟動檔文字、儀表板的函式 | 沒有沒用到的 |
| C# 程式 | 沒有沒用到的類別或方法。3 行多餘的 `using` 已刪除 |
| 文件 | 5 份用完的文件已刪除，使用說明集中成一份 |
