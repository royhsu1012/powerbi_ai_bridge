using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 批次的執行順序與失敗時的處理。存檔與丟棄變更由呼叫端給，離線測試才能換成假的引擎。
    /// </summary>
    public static class BatchRunner {

        /// <param name="save">把目前的變更送給引擎。只有逐步存檔時這裡會呼叫，最後一次存檔由呼叫端做。</param>
        /// <param name="undo">丟掉還沒送給引擎的變更。</param>
        /// <param name="applied">每個成功的操作之後呼叫；逐步存檔時在存檔成功之後。</param>
        public static object Run(Model model, BatchOp[] ops, bool stopOnError, bool savePerOp, bool dryRun,
                                 Action save, Action undo, Action<BatchOp> applied) {
            var results = new List<object>();
            int ok = 0, failed = 0;

            for (int i = 0; i < ops.Length; i++) {
                var op = ops[i];
                try {
                    var r = ModelOperations.DispatchOp(model, op.Op, op.Args);
                    if (savePerOp && !dryRun) save();
                    applied(op);
                    results.Add(new { Index = i, Op = op.Op, Status = "ok", Result = r });
                    ok++;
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
                }
            }
            return new {
                message = $"批次完成：{ok} 成功 / {failed} 失敗",
                Total = ops.Length, Succeeded = ok, Failed = failed,
                DryRun = dryRun, Results = results
            };
        }
    }
}
