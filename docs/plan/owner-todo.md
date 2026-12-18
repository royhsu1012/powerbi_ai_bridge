# 等使用者處理的事

需要實際開 Power BI、安裝軟體、操作 GitHub 或做決定的事都列在這裡。做完就刪掉那一項，全部做完就刪掉這份文件。

## 一、實機測試（建議一次做完）

- [ ] **實際儲存一次保護設定。** 重新啟動後，這一輪的服務修正都在執行中的服務上確認過了（錯誤的快照檔名、沒寫參數的批次、打錯的重新整理種類都被擋下並說明原因，沒有改到模型），頁面也重新看過。只剩這一項我不能替你按：在「資料保護」改一欄再按「儲存」，等確認視窗的時候，後面的頁面應該點不動、用鍵盤也換不了檔案。
- [ ] **測試用的那份報表現在選的是「中性範例」。** 切換已經確認會生效：服務記得住，AI 讀現況時也會被告知要先讀那一份 `guide.md`。不需要的話，到「客製」分頁點回「照原報表」。
- [ ] **在 Power BI 匯入一次 `packs\style.neutral\theme.json`。**「檢視」→「佈景主題」→「瀏覽佈景主題」。這份主題檔沒有實際匯入過，匯入失敗或顏色不對請告訴我。
- [ ] **看一遍轉好的公司風格。** 已經由 2026-10-21 分享版裡的那份 skill 轉成 `packs\style.moxa\`，只在這台電腦，不會被提交。請看 `guide.md` 的規格有沒有轉錯，再拿一份測試用的報表請 AI 照它做一頁。產生器腳本放回 `.claude\skills\moxa-pbi-style\scripts\`，我只讀過，沒有執行過。給同事時用 `-IncludeStyle style.moxa -IncludeSkill moxa-pbi-style`。

已完成（2026-12-18）：安裝 .NET 10 SDK；新套件與 .NET 10 的唯讀實機測試；寫入實機測試（建量值、存檔、搬移量值、資料表改名、還原快照、逐步存檔的批次）。寫入測試找到的兩個問題已經修正，並在實機重跑確認。結果記在 `docs/decisions/plan-change-requests.md`。

## 二、GitHub

每個分支都疊在前一個上面，要照順序開 PR 與合併。

- [ ] **1. `chore/guardrails`。** 先看到 CI 因為沒有標籤而失敗，再加上 `consent-approved`，通過後合併，並保護 `main`。
- [ ] **2. `refactor/phase-0`。** 需要 `consent-approved`。
- [ ] **3. `chore/naming`。** 名稱與文件，不需要標籤。
- [ ] **4. `chore/dotnet10`。** 第一節已經測完，可以開。需要 `consent-approved`，因為它換了套件、拆了資料保護的檔案。
- [ ] **5. `feat/console`。** 儀表板改版與一個唯讀端點，不需要標籤。

## 三、要你決定

- [ ] **授權方式。** repo 是公開的，但沒有授權檔，別人在法律上不能使用。
- [ ] **移除重複的安全檢查 `.claude/hooks/guard-data-access.ps1`。** 建議移除：5 條規則和 `tools/guard/policy.txt` 一字不差，留著只是每個指令多啟動一次 PowerShell（單獨執行約 0.65 秒；兩個檢查可能同時跑，實際省下的時間會比較少）。這是約束 AI 的程式，所以要由你動手：
  1. 打開 `.claude/settings.json`，在 `PreToolUse` 底下刪掉提到 `guard-data-access.ps1` 的那一整組（從 `"matcher": "Bash|PowerShell",` 的前一個 `{` 到對應的 `},`）。留下提到 `hook.ps1` 的那一組。
  2. 刪掉 `.claude/hooks/guard-data-access.ps1`。
  3. 告訴 AI，它會更新打包清單與文件，並跑完整檢查。這個修改要 `consent-approved` 標籤。
- [ ] **Desktop Bridge 已經做進工具（分支 `feat/desktop-bridge`），要你實機測。** 重新啟動服務後告訴 AI「測試重新載入與截圖」。2026-12-18 測過一輪：查狀態與重新載入正常；截圖會裁錯位置，檢查已改成一律看整頁（P-031）。還要你做的：再重啟一次服務讓修正生效；告訴 AI 重新載入後 Power BI 有沒有還跳「接受變更」；截到受限欄位的頁面時確認視窗有沒有跳出來；從防毒的介面看有沒有記錄。
- [ ] **要不要保留微軟的 Desktop Bridge 這條路。** 它能讓 AI 自己重新載入報表與截圖，不用你按「接受變更」。調查與建議在 `docs/decisions/desktop-reload-and-screenshot.md`。四個方法都在你的電腦試過，可以用：改完報表檔後一秒內重新載入，不用按「接受變更」內容就更新了。還沒試的情況文件裡有列。
- [ ] **要不要讓 commit 時也檢查問題記錄。** 現在 commit 只跑建置與測試，問題記錄的格式錯誤要跑 `git guard check` 才看得到（P-027）。要改 `tools/guard/guard.sh`，這個修改要 `consent-approved` 標籤。
