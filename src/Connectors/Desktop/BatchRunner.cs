using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 批次的執行順序與失敗時的處理。存檔與丟棄變更由呼叫端給，離線測試才能換成假的引擎。
    /// </summary>
    public static class BatchRunner {

        /// <summary>動到模型之前先看清單本身：夾著空的項目就說是第幾個。沒問題回 null。</summary>
        public static string? Problem(BatchOp[]? ops) {
            for (int i = 0; i < (ops?.Length ?? 0); i++)
                if (ops![i] == null) return $"❌ 第 {i} 個操作是空的（null）";
            return null;
        }

        /// <param name="save">把目前的變更送給引擎。只有逐步存檔時這裡會呼叫，最後一次存檔由呼叫端做。</param>
        /// <param name="undo">丟掉還沒送給引擎的變更。</param>
        /// <param name="applied">每個成功的操作之後呼叫；逐步存檔時在存檔成功之後。</param>
        public static object Run(Model model, BatchOp[] ops, bool stopOnError, bool savePerOp, bool dryRun,
                                 Action save, Action undo, Action<BatchOp> applied) {
            var results = new List<object>();
            int ok = 0, failed = 0;

            for (int i = 0; i < ops.Length; i++) {
                var op = ops[i];
                object r;
                try {
                    r = ModelOperations.DispatchOp(model, op.Op, op.Args);
                    if (savePerOp && !dryRun) save();
                } catch (Exception ex) {
                    string why = EngineErrors.Shown(ex, model);
                    if (why != ex.Message) Console.WriteLine($"❌ 第 {i} 個操作 [{op.Op}] 失敗（原文）: {ex.Message}");
                    // 被拒絕的變更還留在模型物件裡，下一次存檔會連它一起送出去，後面每一步都跟著失敗。
                    // 逐步存檔時前面的都已經存進去了，丟掉的只有這一步。最後才存檔時不能丟：會連前面成功的一起丟掉。
                    if (savePerOp && !dryRun) {
                        try { undo(); }
                        catch (Exception undoError) {
                            Console.WriteLine($"⚠️ 第 {i} 個操作的變更丟不掉: {undoError.Message}");
                            why += "\n⚠️ 這一步的變更沒有清乾淨，後面的操作可能跟著失敗。";
                        }
                    }
                    results.Add(new { Index = i, Op = op.Op, Status = "error", Result = (object)why });
                    failed++;
                    if (stopOnError) {
                        // 尚未存檔的變更會隨連線釋放而丟棄；已存檔的（savePerOp）則會留下
                        throw new OpException(
                            $"❌ 第 {i} 個操作 [{op.Op}] 失敗：{why}\n" +
                            (savePerOp
                                ? $"⚠️ SavePerOp=true，前 {ok} 個操作已寫入模型，不會回滾。"
                                : "✅ 本批次未存檔，所有變更已丟棄，模型維持原狀。"));
                    }
                    continue;
                }

                // 到這裡這一步已經成立，逐步存檔時已經存進去了。之後的處理（把保護等級釘回改名後的欄位）失敗時，
                // 不能說成這一步失敗，也不能去丟棄變更：沒有東西可以丟，而使用者會以為沒改，其實改了。
                try {
                    applied(op);
                } catch (Exception ex) {
                    bool written = savePerOp && !dryRun;
                    string what = written ? "已經寫入模型" : "已經套用、還沒存檔";
                    string why = EngineErrors.Shown(ex, model);
                    results.Add(new { Index = i, Op = op.Op, Status = "error", Result = (object)$"⚠️ 這一步{what}，但寫入之後的處理失敗：{why}" });
                    failed++;
                    if (stopOnError)
                        throw new OpException(
                            $"❌ 第 {i} 個操作 [{op.Op}] {what}，但寫入之後的處理失敗：{why}\n" +
                            (written
                                ? $"⚠️ SavePerOp=true，連同這一步共 {ok + 1} 個操作已寫入模型，不會回滾。"
                                : "✅ 本批次未存檔，所有變更已丟棄，模型維持原狀。"));
                    continue;
                }
                results.Add(new { Index = i, Op = op.Op, Status = "ok", Result = r });
                ok++;
            }
            return new {
                message = $"批次完成：{ok} 成功 / {failed} 失敗",
                Total = ops.Length, Succeeded = ok, Failed = failed,
                DryRun = dryRun, Results = results
            };
        }
    }
}
