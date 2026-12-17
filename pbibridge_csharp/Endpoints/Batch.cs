using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelOperations;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapBatch(WebApplication app) {

            // =====================================================================
            // 批次：一次連線、一次 SaveChanges，避免 N 次模型重算
            // =====================================================================
            app.MapPost("/api/batch", async (BatchRequest req, HttpContext ctx) => {
                if (req.Operations == null || req.Operations.Length == 0)
                    return Results.BadRequest("❌ Operations 不可為空");
                if (req.Operations.Length > 200)
                    return Results.BadRequest("❌ 單次批次上限 200 個操作");

                bool stopOnError = req.StopOnError ?? true;
                bool savePerOp   = req.SavePerOp   ?? false;
                bool dryRun      = req.DryRun      ?? false;

                // 批次裡夾著 Power Query 的寫入：一樣要使用者確認，不能因為包在批次裡就免了
                if (!dryRun) {
                    List<string> notes;
                    try { notes = req.Operations.Select(o => DataShapeNote(o.Op, o.Args)).Where(n => n != null).Select(n => n!).ToList(); }
                    catch (OpException ex) { return Results.BadRequest(ex.Message); }       // Args 格式不對：反正執行時也會失敗
                    var refused = await GateDataShape(ctx, notes);
                    if (refused != null) return refused;
                }

                PbiInstance? target = null;
                Model? live = null;
                ProtectionStore.LevelSnapshot? beforeRename = null;
                var renames = new List<RenameRequest>();       // 成功存檔之後，保護等級要跟著欄位走（見 ProtectionStore.Pin）
                void ApplyRenames() {
                    if (target == null || live == null || beforeRename == null || renames.Count == 0) return;
                    int pinned = ProtectionStore.Pin(target, DerivationLoader.FromModel(live), beforeRename, renames.ToList());
                    if (pinned > 0) Console.WriteLine($"🛡️ 改名之後有 {pinned} 個欄位的等級會變寬鬆，已補上逐欄設定維持原本的等級");
                    renames.Clear();
                }

                return RunModel(ctx, $"批次執行 {req.Operations.Length} 個操作" +
                                (savePerOp ? "（逐步存檔）" : "（最後一次存檔）"), (model, inst) => {
                    target = inst; live = model;
                    if (!dryRun && req.Operations.Any(o => (o.Op ?? "").Equals("rename", StringComparison.OrdinalIgnoreCase)))
                        beforeRename = ProtectionStore.Capture(inst, DerivationLoader.FromModel(model));
                    var results = new List<object>();
                    int ok = 0, failed = 0;

                    for (int i = 0; i < req.Operations.Length; i++) {
                        var opDef = req.Operations[i];
                        try {
                            var r = DispatchOp(model, opDef.Op, opDef.Args);
                            if (!dryRun && (opDef.Op ?? "").Equals("rename", StringComparison.OrdinalIgnoreCase))
                                renames.Add(Args<RenameRequest>(opDef.Args));
                            if (savePerOp && !dryRun) { model.SaveChanges(); ApplyRenames(); }
                            results.Add(new { Index = i, Op = opDef.Op, Status = "ok", Result = r });
                            ok++;
                        } catch (Exception ex) {
                            string why = EngineErrors.Shown(ex, model);
                            if (why != ex.Message) Console.WriteLine($"❌ 第 {i} 個操作 [{opDef.Op}] 失敗（原文）: {ex.Message}");
                            results.Add(new { Index = i, Op = opDef.Op, Status = "error", Result = (object)why });
                            failed++;
                            if (stopOnError) {
                                // 尚未存檔的變更會隨連線釋放而丟棄；已存檔的（savePerOp）則會留下
                                throw new OpException(
                                    $"❌ 第 {i} 個操作 [{opDef.Op}] 失敗：{why}\n" +
                                    (savePerOp
                                        ? $"⚠️ SavePerOp=true，前 {ok} 個操作已寫入模型，不會回滾。"
                                        : "✅ 本批次未存檔，所有變更已丟棄，模型維持原狀。"));
                            }
                        }
                    }
                    return new {
                        message = $"批次完成：{ok} 成功 / {failed} 失敗",
                        Total = req.Operations.Length, Succeeded = ok, Failed = failed,
                        DryRun = dryRun, Results = results
                    };
                }, save: !dryRun && !savePerOp, afterSave: (r, _) => { ApplyRenames(); return r; }, exclusive: !dryRun);
            });

        }
    }
}
