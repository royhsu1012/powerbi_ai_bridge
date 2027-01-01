# 資料表說明的格式（data_catalog）

公司的資料表說明怎麼放、每一頁怎麼寫、之後怎麼更新。儀表板的「資料表說明」分頁和 AI 代理讀的是同一份。

**內容是公司內部的資料，不進這個公開的 repo，也不進分享包。** 這份文件只寫格式，例子都是編的。

## 放在哪裡

放在工具資料夾裡，或工具資料夾的上一層。兩邊都有時用工具資料夾裡的。裡面要有 `tables\` 才算。

```
data_catalog/
├── INDEX.md              ← 給 AI 搜尋的清單。分頁不讀它
├── terminology.md        ← 名詞與代碼
├── classification.md     ← 依業務領域找表
├── notes.md              ← 人工補充，重建時不會被蓋掉
├── build_catalog.py      ← 產生其他檔案的腳本
└── tables/
    └── <分區>/
        ├── _about.md     ← 這個分區的說明，有需要才寫
        └── <表名>.md     ← 一張表一個檔案
```

只有 `tables\<分區>\<表名>.md` 是必要的。最上層的 `.md`（`data_catalog\INDEX.md` 除外）會列在「名詞與分類」。`tables\` 只讀一層分區，更深的資料夾不讀。

## 一張表怎麼寫

```markdown
# v_sample_order_items

- 名稱：v_sample_order_items, v_sample_order_items_east
- 分區：sales
- 來源：https://wiki.example.com/pages/123（第 3 版，2026-01-16 修改；2026-12-24 讀取）

## 資料表資訊

- 資料表描述：訂單明細，一列是一個品項
- 更新頻率：每天 04:00

## 欄位說明

| 欄位 | 中文說明 | 英文說明 | 建議關聯 | 備註 |
|---|---|---|---|---|
| order_id | 訂單編號 | Order number | link to: v_sample_orders |  |
| status | 狀態。包含: / Open / Closed | Order status |  | 空白代表還沒確認 |
```

分頁會用到這幾個地方，寫法要一致：

| 寫法 | 用在哪裡 |
|---|---|
| `# 標題` | 卡片的標題 |
| `- 名稱：` | 搜尋，以及「這份模型用到的」。同一頁講好幾張表時用逗號隔開。沒有這一行就用標題 |
| `- 資料表描述：` | 卡片上的摘要。沒有這一行就用第一段文字 |
| 表格的第一欄 | 欄名。搜尋時欄名符合的排在說明符合的前面 |
| 標題裡的「(已停用)」，或內文的「該表即將下架」「不建議使用」 | 標成「不建議使用」 |

- 看得懂的 Markdown 只有標題、清單、表格、粗體、行內程式碼和網址，其他照原文顯示。
- 表格的一格只能有一行：換行寫成 ` / `，直線寫成 `\|`。
- 模型裡的表名和 `名稱` 相同，或後面多接了 `_` 或空白加其他字（例如 `v_sample_order_items (2)`），就算用到這張表。

## 內容的規矩

- 欄名照來源的原文，拼錯也不改。
- 來源沒寫的意思、單位、關聯鍵就留空白，不要猜。
- 每一頁寫來源網址、修改日期和讀取日期。
- 不要放範例資料，裡面常有真的客戶與訂單。

## 怎麼更新

1. 從公司 wiki 匯出成一個 JSON，再執行 `python -I build_catalog.py <JSON 的路徑>`。`data_catalog\INDEX.md`、`data_catalog\terminology.md`、`data_catalog\classification.md` 和 `tables\` 會重寫，所以不要手改。
2. 人工補充寫在 `data_catalog\notes.md`。重建時會併進 `data_catalog\INDEX.md`。
3. 到儀表板按「重新掃描」。內容每次現讀，不用重啟服務。

腳本裡有公司 wiki 的位址，所以留在 `data_catalog\`，不進 repo。它讀的 JSON 長這樣：

| 欄位 | 內容 |
|---|---|
| `read` | 讀取日期 |
| `pages[]` | 一頁一筆 |
| `pages[].id`、`title`、`ver`、`when` | 頁面編號、標題、版本、修改日期 |
| `pages[].root`、`path` | 分區，以及從分區到這一頁的路徑 |
| `pages[].lines` | 表格以外的文字，一行一筆 |
| `pages[].tables[]` | `heading` 是表格上方的標題，`rows` 是每一列的每一格 |

## 改格式時要一起改

| 改什麼 | 在哪裡 |
|---|---|
| 資料夾位置、讀哪些檔案 | `src/Core/Packs/DataCatalog.cs` 與 `tests/Core.Tests/Packs/DataCatalogTests.cs` |
| 標題、摘要、表格與停用標記的解析 | `src/Console/PowerBI_Visualizer.html` 的 `parsePage` |
| 「這份模型用到的」怎麼比對 | `src/Console/PowerBI_Visualizer.html` 的 `catalogOfModel` |
| 從 wiki 產生檔案 | 自己的 `data_catalog\build_catalog.py` |
