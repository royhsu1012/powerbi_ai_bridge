# 等使用者處理的事

需要實際開 Power BI、安裝軟體、操作 GitHub 或做決定的事都列在這裡。做完就刪掉那一項，全部做完就刪掉這份文件。

## 一、實機測試（建議一次做完）

- [ ] **重新啟動服務，打開儀表板看一遍。** 這一輪改了服務程式（風格設定檔的讀寫、還原快照的檔名檢查、重新整理的種類、批次的錯誤回報），重新啟動才會生效。頁面的修改重新整理就看得到，已經在瀏覽器裡確認過。請看三件事：把視窗縮窄，「模型」分頁仍然選得到資料表；在「資料保護」用 Tab 與方向鍵在等級之間移動，按 Enter 才會改；實際儲存一次保護設定，等確認視窗的時候後面的頁面點不動。
- [ ] **到「客製」分頁切換一次報表風格。** 清單已經在執行中的服務上確認過，列得出隨附的範例與自己加的那一份。還沒試的是切換：點「中性範例」再點回「照原報表」，確認正常。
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
