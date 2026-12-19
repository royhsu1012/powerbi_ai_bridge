using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

        // ── M 腳本 ────────────────────────────────────────────────────────────
        //
        // 歷程：OpUpdateM（透過 TOM 覆寫 MPartitionSource.Expression）在 2026-08-06 移除 ——
        // 當時誤以為寫入後 Desktop 會卡在待套用、解不開 —— 2026-09-16 恢復。
        //
        // Power BI Desktop 的 Power Query 文件與 TOM 模型是**兩份獨立的東西**，用 TOM 改
        // MPartitionSource 只動到模型那份。寫入之後 Desktop 的反應有兩種，兩種都實際遇過：
        //   · 顯示「查詢中有暫止的變更尚未套用」→ 使用者按「套用」就會更新（2026-09-16）
        //   · 完全沒有提示 → 資料不會自己重抓，要對那張表跑一次 full refresh，
        //     新的 M 才會套用到資料上（2026-10-01，PBIP 專案）
        // 兩份內容不同時，Desktop 那份有可能把 API 寫進去的 M 蓋掉 —— 所以呼叫端的責任是：
        // 寫完要讓 M 生效（套用或 refresh），再確認留下的是這次寫入的版本。
        //
        // M 多輸出一個欄位時，模型不會自己長出資料行 —— 見 OpAddColumn 的 SourceColumn。
        // PBIP 還有另一條路：M 以 TMDL 檔案存在專案資料夾，可以改檔案再讓 Desktop 重載。
        // 本服務尚未實作也未驗證，要做請先在測試檔上驗證再說。
        // 讀取請用 /api/schema 的 MQuery 欄位（Get-PbiMQuery）。

        /// <summary>
        /// 覆寫資料表的 M 腳本（MPartitionSource.Expression）。
        ///
        /// ⚠️ 這只改「模型」那一份，而且寫入本身不會重抓資料。讓它生效的方式見上方說明；
        /// 生效之後呼叫端要確認留下的 M 是這次寫入的版本。
        /// </summary>
        public static string OpUpdateM(Model model, UpdateMRequest req) {
            if (string.IsNullOrWhiteSpace(req.TableName)) throw new OpException("❌ 缺少 TableName");
            if (string.IsNullOrWhiteSpace(req.Expression))
                throw new OpException("❌ 缺少 Expression —— 請給完整的 let...in，不要給片段");

            var t = model.Tables.Find(req.TableName)
                    ?? throw new OpException($"找不到表格: {req.TableName}", 404);
            var part = t.Partitions.FirstOrDefault(x => x.Source is MPartitionSource)
                    ?? throw new OpException($"❌ 資料表 '{req.TableName}' 沒有 M 分割區（計算表／計算群組沒有 M）");

            var src    = (MPartitionSource)part.Source;
            var before = src.Expression ?? "";
            if (before == req.Expression) return $"'{req.TableName}' 的 M 與現有內容相同，未變更";
            src.Expression = req.Expression;
            return $"已寫入 '{req.TableName}' 的 M（{before.Length} → {req.Expression.Length} 字元）";
        }

        // ── Power Query 共用運算式（參數 / 函式）──────────────────────────────

        public static string OpUpsertExpression(Model model, ExpressionRequest req) {
            if (string.IsNullOrWhiteSpace(req.Name)) throw new OpException("❌ Name 不可為空");
            var expr = model.Expressions.Find(req.Name);
            string verb;
            if (expr == null) {
                if (string.IsNullOrWhiteSpace(req.Expression)) throw new OpException("❌ 新增運算式時 Expression 不可為空");
                expr = new NamedExpression { Name = req.Name, Kind = ExpressionKind.M, Expression = req.Expression };
                model.Expressions.Add(expr);
                verb = "已建立";
            } else {
                if (!string.IsNullOrWhiteSpace(req.Expression)) expr.Expression = req.Expression;
                verb = "已更新";
            }
            if (req.Description != null) expr.Description = req.Description;
            return $"共用運算式 [{req.Name}] {verb}";
        }

        public static string OpDeleteExpression(Model model, ExpressionRefRequest req) {
            if (string.IsNullOrWhiteSpace(req.Name)) throw new OpException("❌ Name 不可為空");
            var expr = model.Expressions.Find(req.Name) ?? throw new OpException($"找不到共用運算式: {req.Name}", 404);
            model.Expressions.Remove(expr);
            return $"共用運算式 [{req.Name}] 已刪除";
        }
        }
}
