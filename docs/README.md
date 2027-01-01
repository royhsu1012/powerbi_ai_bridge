# 文件索引

一個事實只寫在一份文件裡，其他地方用連結指過去。新增或刪除文件時更新這一頁。

## 使用這個產品

| 文件 | 內容 |
|---|---|
| [manual.md](manual.md) | 使用說明書：安裝、設定、日常使用、運作原理、疑難排解 |
| 儀表板的「API 文件」分頁 | API 端點。服務開著時從儀表板左下角開啟（`http://localhost:5500/#api`）。內容在 `src/Console/PowerBI_Visualizer.html` 裡 |
| [packs/README.md](../packs/README.md) | 風格文件：有哪些檔案、怎麼做一份自己的、之後怎麼改 |
| [data-catalog.md](data-catalog.md) | 公司資料表說明（`data_catalog`）的格式：放在哪裡、一頁怎麼寫、怎麼更新 |

## 給 AI 代理的規範

| 文件 | 什麼時候讀 |
|---|---|
| [AGENTS.md](../AGENTS.md) | 所有代理共用的規範，每次對話自動載入。[CLAUDE.md](../CLAUDE.md) 只是引用它 |
| [data-protection.md](data-protection.md) | 查詢被擋下、改欄位等級、用代號、查 DMV |
| [model-editing.md](model-editing.md) | 存檔沒存到、還原快照、建計算群組 |
| [power-query.md](power-query.md) | 讀或改 Power Query（M） |
| [pbip-report-editing.md](pbip-report-editing.md) | 直接改 PBIP 的報表檔 |
| [pbi-pitfalls.md](pbi-pitfalls.md) | 寫 DAX、驗算、產生報表檔之前 |
| [troubleshooting.md](troubleshooting.md) | 遇到看不懂的錯誤或狀態碼 |

## 開發這個產品

| 文件 | 內容 |
|---|---|
| [plan/workflow.md](plan/workflow.md) | 開發流程與守門程式。每次開工先讀 |
| [service-development.md](service-development.md) | 專案結構，以及建置、重啟與測試的規矩 |
| [plan/owner-todo.md](plan/owner-todo.md) | 等使用者處理的事：實機測試、GitHub、待決定 |
| [plan/structure.md](plan/structure.md) | 每個模組、內容包與套件的位置，現在與最終，以及要優化的地方 |
| [plan/upstream-sources.md](plan/upstream-sources.md) | 微軟元件的官方頁面與版本。實作連接器之前讀 |
| [decisions/problem-log.md](decisions/problem-log.md) | 問題記錄，每一筆都有對應的檢查 |
| [decisions/plan-change-requests.md](decisions/plan-change-requests.md) | 計畫要改的地方，以及使用者的決定 |
| [decisions/phase-0-retro.md](decisions/phase-0-retro.md)、[phase0-findings.md](decisions/phase0-findings.md) | 階段 0 的結果，以及還沒處理的發現 |
| [decisions/loosening-approvals.md](decisions/loosening-approvals.md) | 使用者核准放寬保護的記錄，CI 會讀 |
| [decisions/desktop-reload-and-screenshot.md](decisions/desktop-reload-and-screenshot.md) | 微軟 Desktop Bridge 的調查：讓 AI 自己重新載入報表與截圖，要不要接進來 |

產品化計畫 `plan/productization-plan.md` 只放在維護者的電腦，不進這個公開的 repo。用完的開工指示與基準在階段結束後刪除，需要時從 git 歷史找。
