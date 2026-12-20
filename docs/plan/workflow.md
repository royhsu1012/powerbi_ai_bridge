# 開發流程

> 開發這個工具本身時照這一頁做。只有一頁。
> 規則由程式執行，不靠記得。程式在 `tools/guard/`，用哪一家 AI 代理都適用。

## 守門程式

| 檔案 | 作用 | 誰會經過 |
| --- | --- | --- |
| `tools/guard/policy.txt` | 規則的唯一出處：三個區與禁止的指令 | 下面三支程式都讀它 |
| `tools/guard/guard.sh`、`.githooks/pre-commit` | 提交時檢查 | 任何代理、任何人 |
| `.github/workflows/check.yml` | 合併前在 GitHub 上檢查 | 任何代理、任何人 |
| `tools/guard/hook.ps1` | 代理動手之前就擋下 | 讀得到設定檔的代理 |

守門的本體是 git 與 CI，因為不管用哪一家代理都會經過。代理的 hook 只是提早提醒。

設定只有兩種：

- **規則**全部在 `policy.txt`。調整規則只改這一份。
- **代理設定檔**只有 `.claude/settings.json` 一份，內容只是「呼叫 `hook.ps1`」。Claude Code 讀它，Cursor 與 Copilot CLI 依官方文件也會讀它。Codex 與 Gemini CLI 只讀自己的檔案，要用時執行 `git guard agent codex` 或 `git guard agent gemini` 產生。

讀不到設定檔的代理少了「動手之前」那一層，提交與合併的檢查照樣適用。

三個指令：

- `git guard check`：建置、離線測試、問題記錄、階段驗收。
- `git guard test`：守門程式的自我測試，故意做每一件被禁止的事，確認都被擋下。
- `git guard agent <名稱>`：替 Codex 或 Gemini CLI 產生設定檔。

第一次在一台電腦上使用時，先在 repo 根目錄執行 `git -c alias.guard="!sh tools/guard/guard.sh" guard setup`，再執行 `git guard test`。

換一家代理時先驗證它有沒有被守著：請它執行 `taskkill /?`，應該被擋下並看到 `BLOCKED by the PBI guard`。

| 代理 | 要注意的事 |
| --- | --- |
| Cursor、Copilot CLI | 讀 `.claude/settings.json`，指令裡的 `$CLAUDE_PROJECT_DIR` 在 Windows 上能不能解析要實測。Cursor 的「Third-Party Imports」要開著 |
| Codex | 新的或改過的 hook 要先在 `/hooks` 裡信任才會執行。從 repo 根目錄啟動 |
| Gemini CLI | 從 repo 根目錄啟動。預設不讀 `AGENTS.md`，要設定 `context.fileName`。已經有設定檔時不會覆蓋，會印出要手動合併的內容 |

只有使用者能做的事：在 GitHub 把 `main` 設成受保護的分支（必須經由 PR，`check` 要通過），以及在 PR 上加 `consent-approved` 標籤。標籤代表使用者看過同意區的變更，不要請 AI 代加。第一次合併（PR #1，2026-12-19）確認過三件事：沒有標籤時 CI 失敗、加上標籤後通過、再推一個提交標籤會自動撤掉。`main` 在 2026-12-19 到 12-20 設好保護（使用者要求 AI 用 `gh` 設定）：必須經由 PR、`check` 要通過、不能強制推送或刪除，對管理員也適用；要改在 GitHub 的 Settings → Branches。第四件「直接推送到 `main` 被拒絕」只讀回設定確認，沒有實際推送去試。那一次的標籤是使用者在對話中明確授權 AI 代加的，是單次的例外，不延續到其他 PR。每次推送，CI 的第一步會把標籤拿掉，所以推送後等那一次檢查跑完再加標籤。

## 誰能改什麼：三個區

| 區 | 包含 | 怎麼把關 |
| --- | --- | --- |
| 禁止區 | `docs/plan/productization-plan.md`（匯出檔，只放在維護者的電腦、不進 repo，可以讀）；`%LOCALAPPDATA%\PBI_AI_Bridge\`（金鑰與保護設定，連讀都不行） | 代理動手時被 hook 擋下 |
| 同意區 | 守門檔案（`tools/guard/`、`.githooks/`、`.github/`、各家代理的設定資料夾）；`docs/decisions/loosening-approvals.md`；在 `.csproj` 新增套件；階段 0 之後加上保護引擎 `src/Core/Guard/` | PR 要有使用者加上的 `consent-approved` 標籤才能合併。有新的提交時標籤會自動撤掉 |
| 自由區 | 其他全部：連接器、介面、內容包、測試、文件 | 直接修改 |

迭代的速度也照這三個區：自由區可以快，同意區由使用者決定，禁止區不碰。使用者自己更新匯出的計畫檔時，同樣在 PR 上加標籤。

## 什麼時候檢查：兩道

| 時間點 | 檢查什麼 | 能不能繞過 |
| --- | --- | --- |
| 動手與提交（本機） | hook 擋下禁止的指令與禁止區的修改；提交時不能在 `main` 上、建置要通過 | 繞得過，所以只當成提早提醒 |
| 合併前（GitHub） | 同意區要有標籤；保護只能變嚴；建置與測試；離線腳本測試；問題記錄；階段驗收；守門程式的自我測試 | 繞不過，是真正的保證 |

- **禁止的指令**：終止行程、執行剛編譯的程式、編碼過的指令、下載檔案、跳過 git hook、碰金鑰資料夾，以及原本 `guard-data-access.ps1` 擋的那幾種繞過橋接服務的寫法。完整清單在 `policy.txt`。
- **保護只能變嚴**：CI 比對 `tests/Core.Tests/verdicts.txt`。原本被擋的案例變成放行，或案例被刪除，就失敗；除非使用者在 `docs/decisions/loosening-approvals.md` 寫下核准。
- **本機要不要跑測試**：預設只在 CI 跑。`dotnet test` 會執行剛編譯的測試組件，使用者手動跑過、確認公司防毒沒有反應之後，執行 `git config pbi.localTests true` 才會在本機跑。
- **規則不會被自己放寬**：CI 用 `main` 上的規則加上 PR 裡的規則一起判定，PR 改掉規則也沒有用。

## 每個階段的形狀相同

1. **先寫驗收。** 把開工指示的驗收條件寫成 `tools/guard/accept.sh`，全部通過時結束代碼是 0。這時應該是失敗的。這個檔案在同意區，所以驗收條件的任何變更使用者都看得到。
2. **實作。** 照開工指示的步驟，一步一個 commit。
3. **`git guard check` 全部通過**，使用者跑完需要實機的項目。
4. **寫回顧** `docs/decisions/phase-N-retro.md`，開 PR，使用者合併。下一階段的開工指示依回顧撰寫。用完的開工指示與基準隨後刪除，git 歷史裡找得到。

每一步結束回報四件事：改了哪些檔案、`git guard check` 的結果、新增的問題記錄、疑問。

## 問題只處理一次

錯誤、踩到的坑、意料之外的行為，每一個都走這三步。

1. **記錄。** 在 `docs/decisions/problem-log.md` 加一筆：症狀、根本原因。
2. **先加一個會失敗的檢查。** 依序選最前面做得到的一種：自動測試；產品在執行時直接擋下；`policy.txt` 的一條規則或 `accept.sh` 的一項。都做不到才寫進 `docs/pbi-pitfalls.md`，並寫明為什麼無法自動化。
3. **修到檢查通過**，在那一筆補上「檢查：」與檢查所在的檔案路徑。

CI 會確認每一筆都指向一個存在的檔案。同一類問題出現第二次，代表第一次加的檢查不夠，回去加強那個檢查。

## 留給判斷的四件事

程式管不到的只有這四件。

1. **不確定就停下來問。** 包括：測試失敗而且不是這一步預期會改變的；這一步會改變既有行為；需要動到這一步範圍以外的檔案。
2. **一步只做一件事**，一步一個 commit。
3. **被守門程式擋下時回報，不繞過。** 不換一種寫法重試，不使用 `--no-verify`。擋錯了，由使用者決定怎麼調整規則。
4. **計畫與實際不一致時記成變更請求。** 記在 `docs/decisions/plan-change-requests.md` 後回報。微軟的實際行為與 `upstream-sources.md` 不符時也一樣。
