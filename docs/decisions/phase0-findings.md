# 階段 0 發現的疑似問題

拆檔時在保護邏輯裡看到、但這一階段不修的事。每一筆寫：在哪裡、看到什麼、影響。

## F-001 別名和量值同名時會放行，`CLAUDE.md` 寫的是 403

- 在哪裡：`DataGuard.CheckResultColumns`；`CLAUDE.md`「量值參考不算欄位」的第三個例子。
- 看到什麼：`ROW("Total Revenue", [Total Revenue])` 的別名剛好是量值的名字，程式對這種別名刻意放行，文件卻說會被擋下。
- 影響：看起來是文件過時，不是漏洞，因為量值的定義照樣會被展開檢查。判定表記的是程式實際的行為（案例 `doc-alias-same-as-measure`）。
