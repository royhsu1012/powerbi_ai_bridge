using System.Diagnostics;
using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelGate;

namespace PBIBridgeCSharp {

        public static class ModelSession {

        /// <summary>
        /// 連上執行中的模型，執行 action，視需要 SaveChanges，並統一處理錯誤回應。
        /// 所有會動到模型的端點都走這裡，確保連線與錯誤處理只有一份實作。
        /// </summary>
        public static ModelResult RunModel(string? target, string label, Func<Model, PbiInstance, object> action, bool save,
                                Func<object, long, object>? afterSave = null, bool? exclusive = null) {
            Model? live = null;      // 失敗時用來分辨訊息裡哪些是模型裡的名稱
            try {
                var inst = InstanceDiscovery.Resolve(target);
                Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] {label}  →  {inst.FileName ?? "(未命名)"} :{inst.Port}");
                // 會存檔的才拿寫鎖，擋開正在檢查中的查詢。唯讀與 DryRun 不拿：沒存檔的變更只在這條連線裡，別的查詢看不到。
                // exclusive 給「save 是 false、但 action 裡面自己會存檔」的呼叫端用（批次的逐步存檔）。
                using IDisposable? gate = (exclusive ?? save) ? EnterGate(inst.Port, write: true) : null;
                using (var server = new Server()) {
                    server.Connect($"Data Source=localhost:{inst.Port};");
                    var model = server.Databases[0].Model;
                    live = model;
                    var result = action(model, inst);
                    // ⚠️ 未呼叫 SaveChanges 時，暫存的變更會隨 server 釋放而丟棄 —— DryRun 靠的就是這點
                    if (save) {
                        var sw = Stopwatch.StartNew();
                        model.SaveChanges();
                        DesktopBridge.NoteWritten(DesktopBridge.LoadKey(inst));      // 存檔確認過之前不重新載入（P-042）
                        // 重新整理是在 SaveChanges 裡才真的執行。afterSave 讓端點能回報
                        // 「做完了、花了多久」，而不是在動手之前就先把回應寫好。
                        if (afterSave != null) result = afterSave(result, sw.ElapsedMilliseconds);
                    }
                    Console.WriteLine($"✅ {label} — 完成{(save ? "" : "（DryRun，未寫入）")}");
                    return ModelResult.Ok(result);
                }
            } catch (OpException ex) {
                Console.WriteLine($"⚠️ {label} — 已拒絕: {ex.Message}");
                return ex.StatusCode == 404 ? ModelResult.NotFound(ex.Message) : ModelResult.BadRequest(ex.Message);
            } catch (Exception ex) {
                Console.WriteLine($"❌ {label} — 失敗: {ex.Message}");
                return ModelResult.Problem(detail: EngineErrors.Shown(ex, live), statusCode: 500);
            }
        }
        }
}
