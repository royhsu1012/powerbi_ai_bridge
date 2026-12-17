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

## F-004 列數上限可能看錯位置

- 在哪裡：`DataGuard.OuterFunction`。
- 看到什麼：它用查詢裡第一個出現的 `EVALUATE` 字樣判斷最外層函式，名稱或文字裡剛好有這個字時會看錯。讀程式看到的，沒有測過。
- 影響：只影響列數上限（明細的 50 列可能變成彙總的 300 列），不影響欄位等級。

## F-005 健檢回應裡的引擎錯誤訊息沒有遮蔽

- 在哪裡：`/api/validate` 的 `brokenObjects`（`ModelValidation.ValidateModel`）。
- 看到什麼：查詢的錯誤訊息會先經過 `DataGuard.RedactError`，健檢直接回傳引擎的 `ErrorMessage`。型別轉換失敗這類訊息，引號裡可能就是欄位的內容。讀程式看到的，沒有實測。
- 影響：受限欄位的個別內容可能出現在健檢結果裡。`Test-PbiModel -Text` 已經不印引號裡的內容，但伺服器的回應本身沒有改。
- 建議：伺服器端也用 `RedactError` 處理。這會改變保護的行為，由使用者決定。
