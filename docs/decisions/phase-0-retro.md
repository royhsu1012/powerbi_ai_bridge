# 階段 0 回顧

日期：2026-12-17。分支：`refactor/phase-0`，疊在 `chore/guardrails` 上面。

## 結果

| 步驟 | 結果 |
| --- | --- |
| 1 建立基準 | 實機 29 通過、0 失敗。驗收腳本 `tools/guard/accept.sh` 用故意弄壞的副本試過，20 種弄壞的方式都抓得到 |
| 2 離線測試 | 79 個案例。只改存取修飾詞與 `InternalsVisibleTo`。使用者第一次執行時防毒沒有反應 |
| 3 方案與空專案 | 四個專案。啟動檔改成比對所有原始檔（P-005） |
| 4 搬到 Core | 保護引擎與請求型別。DMV 的判定抽成函式，多 5 個案例 |
| 5 搬到 Connectors/Desktop | 實例探索、寫入操作、模型健檢、查詢執行。切點照拆檔計畫（已刪除，用 `git log -- docs/decisions/phase-0-plan.md` 找得到） |
| 6 拆主機 | `Program.cs` 從 5,447 行變成 231 行，47 個端點的路徑不變。重啟後實機 29 通過，30 個回應與拆檔前逐字相同 |
| 7 使用者定義函式 | 多 11 個案例（9 擋下、2 放行）。原有 84 個判定沒有變（P-006） |
| 7 之後：註解造成的缺口 | 經使用者同意加修，獨立 commit。多 8 個案例（7 擋下、1 放行）。原有 95 個判定沒有變（P-007） |
| 8 收尾 | 更新專案結構、索引、`CLAUDE.md` 與 `README.md` 裡指到舊位置的地方 |

## 行為變更

步驟 7 與 P-007。

步驟 7 只會多擋：

- 查詢呼叫的函式既不是內建 DAX 函式、也沒有定義時回 403。打錯函式名稱以前是引擎回 400，現在也是 403，訊息會提醒先檢查有沒有打錯。
- Power BI 出了新的內建函式時，要補進 `src/Core/Guard/KnownFunctions.cs`，補之前會誤擋。

P-007 讓掃描器看到的查詢和引擎執行的一樣。受限欄位不會因此多放行，但有一種合法寫法以前會誤擋、現在會通過：計數函式的名稱和括號之間夾了註解。

## 基準

2026-12-17 量到的結果，之後的階段拿來比對。逐項的表已刪除，用 `git log -- docs/decisions/phase0-baseline.md` 找得到。

| 項目 | 結果 |
| --- | --- |
| `tools/Test-BridgeClient.ps1`，拆檔前 | 138 通過、0 失敗 |
| `tools/Test-DataGuard.ps1`，拆檔前、步驟 6 後、P-007 後 | 三次都是 29 通過、0 失敗 |
| 不寫入模型的回應，和拆檔前比對 | 步驟 6 後 30 個全部相同。P-007 後 29 個裡有 2 個不同，都是預期的：查詢寫了不存在的函式 |
| 公司防毒對 `dotnet test` | 沒有反應 |

## 還沒驗證

- 測試用的模型相容性層級是 1606，不可能有使用者定義函式。「從模型讀出函式定義」只有假模型的離線測試。步驟 7 的其餘部分與 P-007 都實機驗證過，結果在下面的「基準」。
- `.github/workflows/check.yml` 還沒有在 GitHub 上跑過。（2026-12-19 補：PR #1 第一次在 GitHub 上跑，抓到自我測試沒有隔離環境的問題（P-043），修正後通過並合併。）

## 和計畫不同的地方

- 七個只能在實機執行的案例沒有進步驟 2，其中 5 個 DMV 的在步驟 4 補上。經使用者同意，記在 `plan-change-requests.md`。
- 驗收條件改成按步驟生效，否則第一個 commit 就過不了。同樣經使用者同意。

## 給下一階段

- `tools/guard/accept.sh` 的兩行註解還提到已刪除的 `phase-0-kickoff.md` 與 `phase0-baseline.md`。它在同意區，等階段 1 重寫驗收時一起改。
- 搬程式之後逐行比對，抓到過一次多剪的行。之後的搬移也值得這樣做。
- 實機測試之前先確認模型已經載入完成，否則 `/api/schema` 會回 500。
- 掃描器自己解析 DAX，和引擎的規則只要有一點不同就可能是缺口。改動之前，先用只含常數的查詢確認引擎的行為。
- MOXA 模式改成中性的風格文件，排在階段 2，已記在 `plan-change-requests.md`。（2026-12-18 補：已提前完成，範例在 `packs/style.neutral`。）

## `git guard check` 的輸出

```
guard: ok    build (PbiBridge.sln, GuardCheck)
guard: ok    dotnet test (GuardCheck)
guard: ok    tools/Test-BridgeClient.ps1
guard: ok    tools/Build-ShareBundle.ps1 -SelfTest
guard: ok    problem log (every entry names an existing check)
guard: ok    phase acceptance (tools/guard/accept.sh)
guard: all checks passed
```
