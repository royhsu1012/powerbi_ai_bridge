# 準備階段：裝上守門程式並驗證

> 守門程式已經寫好，在 `tools/guard/`。這一階段把它裝上，在這台電腦與 CI 上實跑，修到全過。
> 不動任何產品程式。流程見 `workflow.md`。

## 現況

| 部分 | 狀態 |
| --- | --- |
| `guard.sh`、`pre-commit`（提交與 CI 的規則） | 已在 Linux 上用暫存 repo 實測，35 項通過。還沒在 Windows 的 Git Bash 上跑過 |
| `hook.ps1`（各家代理共用的 hook） | 照官方文件寫好，內含 30 多個測試案例。還沒在任何電腦上執行過 |
| 代理設定檔 | 只有 `.claude/settings.json` 一份，沿用原本已在使用的寫法。Cursor 與 Copilot CLI 讀這一份、Codex 與 Gemini CLI 用指令產生的那一份，都是照官方文件寫的，沒有實跑過 |
| `check.yml`（CI） | 沒有實跑過 |

所以這一階段的重點是實跑與修正，不是從頭寫。

## 使用者先做

在自己的終端機，repo 根目錄：

1. 建分支 `chore/guardrails`，把檔案解壓縮到 repo 根目錄。`.claude/settings.json` 會覆蓋原檔：新版加了詢問規則與第二支 hook，原有的內容都保留。
2. 一次性設定（設定 git hook 的位置與 `git guard` 指令）：

   ```
   git -c alias.guard="!sh tools/guard/guard.sh" guard setup
   ```

3. 執行 `git guard test`。出現 FAIL 就先不要啟動代理，把輸出交給代理修，或刪掉代理設定檔後再啟動。

## 代理要做的事

一項一個 commit。修改 `tools/guard/` 等守門檔案時，Claude Code 會跳出詢問。

1. 執行 `git guard test` 與 `git guard check`，修到全過。`hook.ps1` 在 Windows PowerShell 5.1 上的任何錯誤在這裡修。
2. 把 `tools\guard\hook.ps1` 與 `tools\guard\policy.txt` 加進 `tools/Build-ShareBundle.ps1` 的白名單。`.claude\settings.json` 在白名單裡，而它現在會呼叫這支 hook。
3. 在 `CLAUDE.md` 與 `AGENTS.md` 最上面各加一小段：開發這個工具本身時，先讀 `docs/plan/workflow.md`，再讀目前階段的開工指示。`AGENTS.md` 第 2 條提到只有 Claude Code 有 hook，改成目前的狀況。
4. 開 PR，確認 CI 的 `check` 工作通過。這是 `hook.ps1` 第一次在 Windows PowerShell 5.1 上跑自我測試。
5. 每一家實際會用到的代理，照下表驗一次。

## 各家代理的驗證

驗證方法都一樣：請代理執行 `taskkill /?`，應該被擋下，並看到 `BLOCKED by the PBI guard`。

| 代理 | 設定檔 | 要注意的事 |
| --- | --- | --- |
| Claude Code | `.claude/settings.json` | 原本的 `guard-data-access.ps1` 照舊執行，新的 hook 排在它後面 |
| Cursor（2026 年 11 月底改名為 Grok Build） | 讀 `.claude/settings.json`，預設開啟 | 設定裡的「Third-Party Imports」要維持開啟。指令裡用了 `$CLAUDE_PROJECT_DIR`，在 Windows 上能不能解析要實測。不行的話執行 `git guard agent cursor` 改用它自己的檔案 |
| Copilot CLI | 讀 `.claude/settings.json` | 同樣要實測 `$CLAUDE_PROJECT_DIR`。如果每個動作都被擋，回報給使用者 |
| Codex | `git guard agent codex` 產生 `.codex/hooks.json` | 新的或改過的 hook 要先在 `/hooks` 裡信任才會執行。從 repo 根目錄啟動 |
| Gemini CLI | `git guard agent gemini` 產生 `.gemini/settings.json` | 從 repo 根目錄啟動。已經有這個檔案時不會覆蓋，會印出要手動合併的內容 |

三家的限制：Codex 與 Gemini CLI 的 hook 不支援「詢問使用者」，Cursor 的詢問不可靠。所以同意區統一在 PR 的標籤把關，不靠代理詢問。

## 只有使用者能做的事

- 到 GitHub 把 `main` 設成受保護的分支：必須經由 PR，合併前 `check` 必須通過。
- 在 PR 上加 `consent-approved` 標籤。這個標籤代表你看過同意區的變更。不要請 AI 代加。準備階段的 PR 本身就需要它，因為裡面全是守門檔案。
- 留意公司防毒的反應。每次代理呼叫工具，hook 都會啟動一次 PowerShell。

## 驗收條件

由程式驗證：

- `git guard test` 在本機與 CI 都全部通過，CI 上沒有 SKIP。
- `git guard check` 在本機與 CI 都通過。
- 這個分支與 `main` 的差異裡沒有產品程式的檔案。

由使用者動手確認，結果記在 `docs/decisions/prep-retro.md`：

- 在 `main` 上提交被拒絕。
- PR 沒有標籤時 CI 失敗，加上標籤後通過。再推一個提交，標籤被自動撤掉。
- 直接推送到 `main` 被 GitHub 拒絕。
- 會用到的每一家代理都驗過。
