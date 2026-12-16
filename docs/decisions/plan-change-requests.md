# 計畫變更請求

開發中發現計畫有錯或做不到時記在這裡，然後回報給使用者。`docs/plan/productization-plan.md` 是匯出檔，AI 不直接修改。

每一筆寫三件事：計畫的哪一節、為什麼要改、建議怎麼改。

## 2026-12-16 準備階段還沒完成，工具包也缺兩個檔案

- 計畫的哪一節：`phase-0-kickoff.md` 開頭「開工前先完成準備階段」；`prep-guardrails.md` 的「現況」與「使用者先做」第 1 項。
- 為什麼要改：
  - `main` 停在 2026-10-23 的 `6c2c940`，遠端沒有其他分支或 PR。repo 裡沒有 `tools/guard/`、`.githooks/`、`docs/plan/`、`docs/decisions/`，所以 `git guard check` 還不存在，階段 0 無法照規則開工。
  - `prep-guardrails.md` 說工具包含有 `.github/workflows/check.yml` 與新版 `.claude/settings.json`，實際的工具包（14 個檔案）沒有這兩個。少了前者就沒有合併前的檢查，少了後者 `hook.ps1` 不會被呼叫。
- 建議怎麼改：先補齊這兩個檔案並完成準備階段，合併進 `main` 之後再開始階段 0。
- 處理結果（2026-12-16）：使用者同意後，在 `chore/guardrails` 補做準備階段，並依 `workflow.md` 與 `guard.sh` 重寫這兩個檔案。
