# 上游對照表

每個微軟元件對應的官方頁面、計畫裡依賴它的哪一點，以及用到它的連接器。

**規則**

1. 實作任何連接器之前，先重新讀這張表裡對應的官方頁面。
2. 讀完把「讀到的版本日期」更新成當天。
3. 頁面內容與 `productization-plan.md` 不符時，先停下來回報並修改計畫，再動手。
4. 微軟每個月更新 Power BI。沒有在做連接器的月份，也至少把前四列看一次。

## 官方來源

| 元件 | 官方頁面 | 讀到的版本日期 | 計畫依賴的事實 | 用在哪裡 | 階段 |
| --- | --- | --- | --- | --- | --- |
| Power BI MCP servers 總覽 | https://learn.microsoft.com/en-us/power-bi/developer/mcp/mcp-servers-overview | 2026-12-08 | Authoring MCP 本機版正式發布、代管版預覽；查詢結果會交給 MCP 客戶端並可能轉給 LLM 供應商 | 產品定位；`Connectors/MsAuthoringMcp` | 3 |
| Power BI Authoring MCP server | https://learn.microsoft.com/en-us/power-bi/developer/mcp/power-bi-authoring-mcp | 2026-12-13 | npm 套件 `@microsoft/powerbi-modeling-mcp`，另有獨立執行檔（計畫採用執行檔，不需要 Node.js）；可連 Desktop、PBIP 資料夾、Fabric 工作區；DAX 查詢上限 100,000 列；連工作區需要 XMLA 讀寫；不要同時註冊本機版與代管版 | `Connectors/MsAuthoringMcp`、`Connectors/Fabric` | 3、5 |
| Authoring MCP 的原始碼庫 | https://github.com/microsoft/powerbi-modeling-mcp | 2026-11-09 | 命令列參數（`--readonly`、`--readwrite`）；工具分類清單，分級表要照它寫 | 上游工具分級表 | 3 |
| Power BI Desktop Bridge | https://learn.microsoft.com/en-us/power-bi/developer/agentic/power-bi-desktop-bridge-overview | 2026-12-13 | named pipe `pbi-desktop-bridge-{processId}`；方法：`bridge.manifest`、`application.state.get/v1`、`report.snapshot.capture/v1`、`file.reload/v1`；Desktop 選項與登錄機碼 `DesktopNamedPipeBridge` | `Connectors/DesktopBridge` | 3 |
| Skills for Fabric | https://github.com/microsoft/skills-for-fabric | 2026-10-22 | `powerbi-authoring` 套件會順帶設定微軟的 MCP；報表 skill 用 `powerbi-report-author` 與 `powerbi-desktop` 兩個 CLI；可用 APM 單獨安裝一個 skill | 代理包；介面層衝突的處理 | 1、3 |
| Fabric IQ MCP | https://learn.microsoft.com/en-us/fabric/iq/connectors/fabric-iq-mcp | 2026-12-11 | 唯讀；依登入者權限套用 RLS 與 OLS；預設回傳 250 列 | 只寫進文件說明分工，不整合 | — |
| Fabric MCP servers 清單 | https://learn.microsoft.com/en-us/rest/api/fabric/articles/mcp-servers/fabric-mcp-servers-list | 2026-12-07 | Fabric Core MCP 管工作區、角色、項目 | 不整合，部署類工作交給它 | — |

Skills for Fabric 那一列讀到的版本最舊，階段 1 做代理包之前要先重讀。

## 開發工具的來源

守門程式的代理 hook（`tools/guard/hook.ps1`）依賴各家代理的 hook 行為。五家擋下動作的方式相同：結束代碼 2，原因寫到 stderr。

| 代理 | 官方頁面 | 讀到的版本日期 | 計畫依賴的事實 | 設定檔 |
| --- | --- | --- | --- | --- |
| Claude Code | https://code.claude.com/docs/en/permissions 、https://code.claude.com/docs/en/hooks-guide | 2026-12-16 | 規則依拒絕、詢問、允許的順序判定，由 Claude Code 執行；PreToolUse 以結束代碼 2 擋下；輸入的指令在 `tool_input.command` | `.claude/settings.json` |
| Codex | https://learn.chatgpt.com/docs/hooks.md | 2026-12-15 | 專案層的 `.codex/hooks.json`；PreToolUse 涵蓋 `Bash` 與 `apply_patch`，指令或修補內容在 `tool_input.command`；結束代碼 2 擋下；不支援詢問；新的或改過的 hook 要在 `/hooks` 信任後才執行；官方說 hook 是防護欄，不是完整的強制邊界 | `.codex/hooks.json`，由 `git guard agent codex` 產生 |
| Cursor（2026-11-30 改名為 Grok Build） | https://docs.grok.com/build/agents-window/hooks.md | 2026-12-15 | 專案層的 `.cursor/hooks.json`，指令從專案根目錄執行；`preToolUse` 的工具名稱有 `Shell`、`Read`、`Write`、`Delete`；結束代碼 2 等於拒絕；其他非零的結束代碼預設放行；`preToolUse` 的詢問不會被執行；Windows 上經由 PowerShell 執行 hook。[第三方匯入](https://docs.grok.com/build/agents-window/reference/third-party-hooks.md)預設開啟，會讀 `.claude/settings.json`，把 `PreToolUse` 對應到 `preToolUse`、`Bash` 對應到 `Shell` | 讀 `.claude/settings.json`；備用 `.cursor/hooks.json` |
| Gemini CLI | https://geminicli.com/docs/hooks/reference.md | 2026-12-16 | `settings.json` 的 `hooks.BeforeTool`，`matcher` 是正規表示式；結束代碼 2 擋下，stderr 當原因；其他非零只是警告；沒有詢問；stdout 只能輸出 JSON | `.gemini/settings.json`，由 `git guard agent gemini` 產生 |
| Copilot CLI | https://docs.github.com/en/copilot/reference/hooks-reference | 2026-10-27 | 會讀 repo 裡的 `.claude/settings.json`；`preToolUse` 結束代碼 2 擋下，其他非零也擋下；雲端代理只讀 `.github/hooks/*.json`，只執行 bash | 讀 `.claude/settings.json` |

還沒驗證的事：各家在 Windows 上把輸入交給 PowerShell 的方式；Cursor 與 Copilot CLI 讀 `.claude/settings.json` 時，指令裡的 `$CLAUDE_PROJECT_DIR` 能不能解析。準備階段實跑時確認，並更新這張表。

## 執行環境與套件的來源

| 項目 | 官方頁面 | 讀到的日期 | 依賴的事實 |
| --- | --- | --- | --- |
| .NET 支援期限 | https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core | 2026-12-18 | .NET 8 在 2026-11-10 停止支援。.NET 10 是唯一支援中的 LTS，到 2028-11-14 |
| TOM 與 ADOMD，2026-12-18 換掉的舊套件 | https://www.nuget.org/packages/Microsoft.AnalysisServices.NetCore.retail.amd64 、https://www.nuget.org/packages/Microsoft.AnalysisServices.AdomdClient.NetCore.retail.amd64 | 2026-12-18 | 已淘汰，頁面寫不再維護，最後一版是 2024-07-02 的 19.84.1 |
| TOM 與 ADOMD，現在用的 | https://www.nuget.org/packages/Microsoft.AnalysisServices 、https://www.nuget.org/packages/Microsoft.AnalysisServices.AdomdClient | 2026-12-18 | 19.120.4，2026-12-10 更新。官方直接支援 .NET 6 與 .NET Framework 4.7.2；.NET 10 已在 2026-12-18 實測可用 |
| MCP 的 C# SDK | https://www.nuget.org/packages/ModelContextProtocol | 2026-12-18 | 2.4.1，支援 .NET 8、9、10 |

各家代理怎麼載入規範檔，2026-12-18 讀到：

| 代理 | 官方頁面 | 依賴的事實 |
| --- | --- | --- |
| Claude Code | https://code.claude.com/docs/en/memory | `CLAUDE.md` 用 `@AGENTS.md` 引用。沒有 `CLAUDE.md` 時才會自己讀 `AGENTS.md` |
| Codex | https://learn.chatgpt.com/docs/agent-configuration/agents-md | 從 repo 根目錄自動讀 `AGENTS.md`，預設上限 32 KiB |
| Copilot CLI | https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-custom-instructions | 自動讀 `AGENTS.md`，也會讀 `CLAUDE.md`，相同的內容會去掉重複 |
| Antigravity | https://antigravity.google/docs/rules-workflows | 自動讀 `AGENTS.md`，每個檔案上限 24,000 位元組，超過的部分會被截掉 |
| Gemini CLI | https://geminicli.com/docs/cli/gemini-md/ | 預設只讀 `GEMINI.md`，用 `context.fileName` 改。頁面說它已由 Antigravity CLI 取代 |

## 還沒有官方頁面的項目

| 事實 | 目前的來源 | 讀到的版本日期 | 待辦 |
| --- | --- | --- | --- |
| DAX 使用者定義函式在 2026 年 6 月正式發布，需要相容層級 1702，PBIP 裡存成 `functions.tmdl` | https://databear.com/reusable-dax-power-bi/ | 2026-12-16 | 階段 0 已結束，還沒補上。下一次動到使用者定義函式之前，補上微軟官方的 DAX 文件頁面 |
| Authoring MCP 沒有內建的欄位遮蔽；`--readonly` 不擋讀取；RLS 對 Desktop 檔案與 Contributor 以上角色不生效；Desktop 上的操作不進稽核記錄 | https://databear.com/power-bi-mcp-servers-ai-data-privacy/ | 2026-12-15 | 第三方整理。產品定位依賴這幾點，每季對照官方文件確認一次 |
| Desktop Bridge 的重新載入會丟掉 Desktop 裡未存檔的變更，改以磁碟上的檔案為準 | https://powerbimvp.com/posts/power-bi-desktop-bridge-claude-edit-verify.html | 2026-12-16 | 第三方的實作記錄。「PBIP 專案以磁碟為準」的做法依賴這一點。2026-12-19 實測：模型有還沒存檔的寫入時重新載入，Power BI 停在「載入中」，所以服務遇到未存檔的變更一律先擋下（409，P-042），「會不會丟掉變更」沒有再試。還沒測：大模型重新載入要多久、加 `-Model` 時會不會重抓資料 |
| Desktop Bridge 在 2026 年 6 月進入預覽 | https://powerbimvp.com/posts/power-bi-desktop-bridge-claude-edit-verify.html | 2026-12-16 | 官方頁面沒有標示目前是預覽還是正式發布，階段 3 之前確認 |
| 微軟的報表 CLI 與 Desktop Bridge CLI 都是 npm 套件（`@microsoft/powerbi-report-authoring-cli`、`@microsoft/powerbi-desktop-bridge-cli`） | https://lukasreese.com/2026/08/12/power-bi-desktop-bridge/ | 2026-12-16 | 只看到搜尋摘要，沒有開啟原頁。計畫據此把「報表」列為唯一需要 Node.js 的選用功能。階段 3 之前到 Skills for Fabric 的原始碼庫確認套件名稱與是否有不需要 Node.js 的版本 |
| PBIR 是預設報表格式 | https://solv-systems.com/resources/power-bi-projects-after-fabcon-2026 | 2026-12-16 | 第三方轉述 Power BI 2026 年 9 月的功能摘要，階段 2 做風格包之前找到原文 |
| 每個模型有一個設定，決定唯讀使用者能否透過 Copilot、data agent 與遠端 MCP 存取它 | https://solv-systems.com/resources/power-bi-projects-after-fabcon-2026 | 2026-12-16 | 該頁沒有寫出設定的名稱。階段 5 要讀取這個設定之前，先找到官方頁面與讀取方式 |
| Fabric 的 Git 整合：比對後提交、選擇性分支、批次匯入匯出 API 已正式發布；部署計畫仍在預覽 | https://solv-systems.com/resources/power-bi-projects-after-fabcon-2026 | 2026-12-16 | 階段 5 做正式工作區的 Git 同步之前，改以官方的 Fabric Git 整合文件為準 |
| Ignite 2026 的 Fabric 更新：data agent、ontology MCP、semantic views | https://www.jamesserra.com/archive/2026/12/microsoft-ignite-announcements-nov-2026/ | 2026-12-15 | 只列為觀察，不依賴 |
