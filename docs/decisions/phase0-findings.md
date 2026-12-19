# 階段 0 發現的疑似問題

拆檔時在保護邏輯裡看到、但這一階段不修的事。每一筆寫：在哪裡、看到什麼、影響。

## F-001 別名和量值同名時會放行，`CLAUDE.md` 寫的是 403

- 在哪裡：`DataGuard.CheckResultColumns`；`CLAUDE.md`「量值參考不算欄位」的第三個例子。
- 看到什麼：`ROW("Total Revenue", [Total Revenue])` 的別名剛好是量值的名字，程式對這種別名刻意放行，文件卻說會被擋下。
- 處理：2026-12-17 已改正文件，現在在 `docs/data-protection.md`。例子換成判定表裡會被擋下的 `doc-alias-matches-pattern`。
- 影響：看起來是文件過時，不是漏洞，因為量值的定義照樣會被展開檢查。判定表記的是程式實際的行為（案例 `doc-alias-same-as-measure`）。

## F-002 註解會讓掃描器認錯函式（已修）

經使用者同意，在階段 0 的分支上修好。內容與檢查見 `problem-log.md` 的 P-007。

## F-003 改名與還原不處理使用者定義函式

- 在哪裡：`ModelOperations.RewriteAllDax` 與 `/api/restore`。
- 看到什麼：資料表、資料行、量值改名時，函式內容裡的引用不會跟著改；快照還原也不包含函式。
- 影響：相容性層級 1702 以上、而且用了函式的模型，改名之後函式可能失效。不影響資料保護。

- 2026-12-18 更新：改名已經會改寫函式（`problem-log.md` 的 P-012）。快照還原仍然不包含函式。

## F-004 列數上限可能看錯位置

- 在哪裡：`DataGuard.OuterFunction`。
- 看到什麼：它用查詢裡第一個出現的 `EVALUATE` 字樣判斷最外層函式，名稱或文字裡剛好有這個字時會看錯。讀程式看到的，沒有測過。
- 影響：只影響列數上限（明細的 50 列可能變成彙總的 300 列），不影響欄位等級。

## F-005 健檢回應裡的引擎錯誤訊息沒有遮蔽

- 在哪裡：`/api/validate` 的 `brokenObjects`（`ModelValidation.ValidateModel`）。
- 看到什麼：查詢的錯誤訊息會先經過 `DataGuard.RedactError`，健檢直接回傳引擎的 `ErrorMessage`。型別轉換失敗這類訊息，引號裡可能就是欄位的內容。讀程式看到的，沒有實測。
- 影響：受限欄位的個別內容可能出現在健檢結果裡。`Test-PbiModel -Text` 已經不印引號裡的內容，但伺服器的回應本身沒有改。
- 處理：使用者 2026-12-18 同意照建議做。健檢的錯誤訊息改用 `DataGuard.RedactError`，引號裡只留公式自己寫的與模型裡的名稱。檢查在 `tests/Core.Tests/Desktop/ValidationTests.cs`。

## F-006 寫入與重新整理的引擎錯誤訊息也沒有遮蔽

- 在哪裡：`ModelSession.RunModel` 最後的 `catch`，以及 `/api/batch` 每個操作的錯誤。
- 看到什麼：和 F-005 同一類。重新整理時型別轉換失敗，或計算資料行算不出來，引擎的訊息會直接回傳，引號裡可能是欄位內容。讀程式看到的，沒有實測。
- 影響：受限欄位的個別內容可能出現在寫入或重新整理的錯誤裡。
- 處理：使用者 2026-12-18 同意遮蔽。寫入、重新整理、還原與批次的引擎錯誤都經過 `EngineErrors`，原文只印在服務主控台。Power Query 放在「Details:」後面的值沒有引號，整段拿掉。檢查在 `tests/Core.Tests/Desktop/ValidationTests.cs`。

## F-007 逐步存檔的批次，一步失敗會連累後面每一步

- 在哪裡：`/api/batch`，`SavePerOp = true` 而且 `StopOnError = false`。
- 看到什麼：某一步在 `SaveChanges` 失敗時，那個變更還留在模型物件裡，後面每一步存檔都會再送一次而跟著失敗。讀程式看到的，要連真的引擎才能確認。
- 影響：不影響資料保護。只有同時用這兩個設定才會遇到，兩個都不是預設值。
- 建議：失敗之後呼叫 `model.UndoLocalChanges()`。下次實機測試時一起驗證。
- 處理：2026-12-18 實機證實（三個操作，中間那個被引擎拒絕，最後一個正常的也跟著失敗）。逐步存檔時，失敗的那一步現在會丟掉自己的變更。順序與失敗處理搬到 `BatchRunner`，檢查在 `tests/Core.Tests/Desktop/BatchTests.cs`。修正後的版本同一天實機重跑通過：被拒絕的那一步回報錯誤，前後兩步都成功。
