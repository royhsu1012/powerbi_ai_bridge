# 資料索引

查找用的對照表：每份文件放在哪裡，以及每個主題在計畫、原本的程式、目標模組與上游來源之間怎麼對應。

新增檔案或模組時更新這一份。計畫本體修改後，重新匯出 `productization-plan.md`。

## 文件在哪裡

| 檔案 | 內容 | 誰讀 | 何時更新 |
| --- | --- | --- | --- |
| `docs/plan/productization-plan.md` | 產品化重構計畫的匯出版，不直接修改。只放在維護者的電腦，不進這個公開的 repo，也不進分享版 | 人與 AI | 計畫每次修改後重新匯出 |
| `docs/plan/workflow.md` | 開發流程，只有一頁：守門程式、三個區、兩道檢查、階段的形狀、問題怎麼處理 | 每一家代理，每次開工先讀 | 流程本身要調整時 |
| `docs/plan/prep-guardrails.md` | 準備階段：裝上守門程式並驗證的步驟與驗收條件 | 代理與使用者 | 準備階段進行中 |
| `tools/guard/policy.txt` | 守門規則的唯一出處：三個區與禁止的指令 | 守門程式 | 規則要調整時，PR 需要使用者的標籤 |
| `docs/plan/phase-0-kickoff.md` | 階段 0 的步驟、限制、已知的坑、驗收條件 | 代理 | 階段 0 進行中。之後每個階段各有一份 |
| `docs/plan/upstream-sources.md` | 微軟元件與開發工具的官方頁面、讀到的版本日期、計畫依賴的事實 | 人與 AI | 實作連接器之前；每月一次 |
| `docs/plan/index.md` | 這張索引 | 人與 AI | 新增檔案或模組時 |
| `docs/decisions/problem-log.md` | 問題記錄：症狀、根本原因、對應的檢查 | 人與 AI | 每次發現問題時 |
| `docs/decisions/plan-change-requests.md` | 開發中發現計畫要改的地方 | 使用者 | 計畫與實際不一致時 |
| `docs/decisions/loosening-approvals.md` | 使用者核准放寬保護的記錄，CI 會讀 | 使用者 | 需要放寬保護時 |
| `docs/decisions/phase-N-retro.md` | 階段回顧：發生的問題、加的檢查、給下一階段的建議 | 人與 AI | 每個階段結束時 |
| `docs/decisions/` 的其他檔案 | 設計決定、階段 0 的基準與發現 | 人與 AI | 每次做出設計決定時 |
| `CLAUDE.md` | 使用工具時的工作規範。最上面有一段指向開發流程 | Claude Code 自動載入 | 階段 1 之後大幅縮減 |
| `AGENTS.md` | 其他代理的入口 | Codex、Cursor 等 | 階段 1 改由代理包產生 |
| `docs/service-development.md` | 修改服務本身的規矩：建置、重啟、專案結構 | AI | 階段 0 更新專案結構 |
| `docs/pbi-pitfalls.md`、`docs/power-query.md`、`docs/pbip-report-editing.md`、`docs/troubleshooting.md` | 實際踩過、而且無法自動檢查的坑，以及各類工作的流程 | AI | 只在做不出自動檢查時才新增 |

## 主題對照

位置是階段 0 拆檔之後的檔案。計畫章節指的是 `productization-plan.md` 的標題。

| 主題 | 計畫章節 | 現在的位置 | 目標模組 | 上游來源 | 階段 |
| --- | --- | --- | --- | --- | --- |
| 資料保護引擎 | 目標架構 | `src/Core/Guard/DataGuard.cs`、`DmvGuard.cs`；讀取模型定義在 `src/Connectors/Desktop/DerivationLoader.cs` | Core / Guard | 無 | 0 |
| 使用者定義函式的漏洞檢查 | 現況盤點 | `DataGuard.ExpandDerivations` 與 `CheckQuery`、`src/Core/Guard/KnownFunctions.cs` | Core / Guard | DAX 使用者定義函式 | 0 |
| 寫入操作與批次 | 目標架構 | `src/Core/Operations/`、`src/Connectors/Desktop/ModelOperations.cs`、`ModelSession.cs` | Core / Operations、Connector / Desktop | 無 | 0、1 |
| 查詢的執行 | 目標架構 | `src/Connectors/Desktop/QueryRunner.cs` | Connector / Desktop | 無 | 0、1 |
| 多實例探索 | 目標架構 | `src/Connectors/Desktop/InstanceDiscovery.cs` | Connector / Desktop | Desktop Bridge | 0、3 |
| 存檔與磁碟驗證 | 目標架構 | `pbibridge_csharp/Save/` | Host | 無 | 0 |
| 端點 | 目標架構 | `pbibridge_csharp/Endpoints/` | Surface / Http | 無 | 0 |
| 測試 | Repo、文件與測試結構 | `tests/Core.Tests/`（離線）、`tools/Test-DataGuard.ps1`（實機）、`tools/Test-BridgeClient.ps1` | `tests/` | 無 | 0 |
| AI 的入口 | 目標架構、擴充機制 | `tools/PBI-Bridge.ps1` | Surface / Mcp、Surface / PowerShell | 無 | 1 |
| 給 AI 的規範 | 擴充機制 | `CLAUDE.md`、`AGENTS.md`、`.claude/hooks/` | 代理包與伺服器強制 | Skills for Fabric | 1 |
| 金鑰 | 目標架構 | `pbibridge_csharp/Stores/ApiKeyStore.cs`，以及代號用的 HMAC | Host | 無 | 1 |
| 欄位等級與建議等級 | 擴充機制 | `pbibridge_csharp/Stores/ProtectionStore.cs`、`appsettings.json` 的通用規則 | Core / Policy、政策包 | 無 | 2 |
| 確認開關 | 擴充機制 | `pbibridge_csharp/Approval/` | Core / Approval、Host | 無 | 2 |
| 報表風格 | 擴充機制 | `pbibridge_csharp/Stores/ReportStyleStore.cs`、`.claude/skills/moxa-pbi-style/` | 風格包 | PBIP 與 PBIR | 2 |
| 模型與報表健檢 | 擴充機制 | `src/Connectors/Desktop/ModelValidation.cs`、`pbibridge_csharp/ReportValidation/` | 規則包、Connector / Pbip | Skills for Fabric | 2、3 |
| 踩過的坑與根治做法 | 踩過的坑怎麼根治 | `docs/pbi-pitfalls.md`、`docs/troubleshooting.md`、`docs/power-query.md`、`docs/pbip-report-editing.md` | 依根本原因分散在各模組，見該章的表 | Desktop Bridge | 1、3、4 |
| 安裝、相依與更新 | Repo、文件與測試結構 | 啟動檔、`appsettings.json` | Host、`installer/`、相容清單 | Authoring MCP | 3、4 |
| 建模的其餘功能 | 與微軟、Fabric 的堆疊方式 | 無 | Connector / MsAuthoringMcp | Authoring MCP | 3 |
| 看畫面與重新載入 | 與微軟、Fabric 的堆疊方式 | `docs/pbip-report-editing.md` 的流程 | Connector / DesktopBridge | Desktop Bridge | 3 |
| 目標與環境標籤 | 目標架構 | 多實例的選定規則 | Core / Operations | 無 | 3 |
| 領域量值庫 | 擴充機制、產品與服務的切分 | 無 | 領域包 | DAX 使用者定義函式 | 4 |
| 啟動與安裝 | Repo、文件與測試結構 | 啟動檔、`tools/Build-ShareBundle.ps1` | `installer/` | 無 | 4 |
| Fabric 工作區 | 與微軟、Fabric 的堆疊方式 | 無 | Connector / Fabric | Authoring MCP、Fabric MCP 清單 | 3、5 |

「上游來源」欄的每一項，官方頁面與讀到的版本日期都在 `upstream-sources.md`。
