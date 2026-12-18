using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;
// Tabular 的 JsonSerializer 會和 System.Text.Json.JsonSerializer 撞名，取別名區分
using TabularSerializer = Microsoft.AnalysisServices.Tabular.JsonSerializer;

namespace PBIBridgeCSharp {

    partial class Program {

        static void MapSnapshots(WebApplication app, string snapshotPath) {

            // =====================================================================
            // 快照 / 還原
            // =====================================================================

            static string SanitizeLabel(string? label) {
                if (string.IsNullOrWhiteSpace(label)) return "";
                var cleaned = Regex.Replace(label, @"[^\w\-]", "_");
                return "__" + (cleaned.Length > 40 ? cleaned.Substring(0, 40) : cleaned);
            }

            // 每個模型有自己的快照資料夾。名稱含完整路徑的雜湊 —— 不同資料夾下的同名
            // 檔案（例如桌面的 X.pbix 與專案裡的 X.pbip）必須分開，否則會互相污染。
            // create=false 用於「只是查看」的情境 —— 光是列出快照就建資料夾的話，
            // 每看過一個模型就會留下一個空資料夾。
            string SnapshotDirFor(PbiInstance inst, bool create = true) {
                string key = ModelKey(inst) ?? $"unsaved_port{inst.Port}";
                var dir = Path.Combine(snapshotPath, key);
                if (create) Directory.CreateDirectory(dir);
                return dir;
            }

            // 把整個模型定義序列化成 TMSL 存檔，作為所有破壞性操作前的安全網
            app.MapPost("/api/snapshot", (SnapshotRequest? req, HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 📸 建立快照：{inst.FileName}");
                    using (var server = new Server()) {
                        server.Connect($"Data Source=localhost:{inst.Port};");
                        var db = server.Databases[0];
                        var tmsl = TabularSerializer.SerializeDatabase(db, new SerializeOptions {
                            IgnoreInferredProperties = true,
                            IgnoreInferredObjects    = true,
                            IgnoreTimestamps         = true
                        });
                        string dir      = SnapshotDirFor(inst);
                        string fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}{SanitizeLabel(req?.Label)}.json";
                        string full     = Path.Combine(dir, fileName);
                        File.WriteAllText(full, tmsl, new System.Text.UTF8Encoding(false));
                        var info = new FileInfo(full);
                        Console.WriteLine($"✅ 快照已建立：{fileName}（{info.Length / 1024} KB）");
                        return Results.Ok(new {
                            message  = "快照已建立",
                            File     = fileName,
                            Path     = full,
                            SourceFile = inst.FilePath,
                            SizeKB   = info.Length / 1024,
                            Tables   = db.Model.Tables.Count,
                            Measures = db.Model.Tables.Sum(t => t.Measures.Count)
                        });
                    }
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 快照失敗: {ex.Message}");
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 只列出「目標實例自己的」快照
            app.MapGet("/api/snapshots", (HttpContext ctx) => {
                try {
                    var inst = ResolveInstance(ctx);
                    var dir  = SnapshotDirFor(inst, create: false);
                    var files = (Directory.Exists(dir)
                            ? new DirectoryInfo(dir).GetFiles("*.json")
                            : Array.Empty<FileInfo>())
                        .OrderByDescending(f => f.LastWriteTime)
                        .Select(f => new { f.Name, SizeKB = f.Length / 1024, Created = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") })
                        .ToList();
                    return Results.Ok(new {
                        SourceFile = inst.FilePath, SnapshotPath = dir,
                        Count = files.Count, Snapshots = files
                    });
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message);
                } catch (Exception ex) {
                    return Results.Problem(detail: ex.Message, statusCode: 500);
                }
            });

            // 從快照還原。只處理本橋接服務寫得到的物件類型，不做整庫覆蓋（那對執行中的
            // PBI Desktop 太危險）。預設 DryRun=false，但強烈建議先跑一次 DryRun 看差異。
            app.MapPost("/api/restore", async (RestoreRequest req, HttpContext ctx) => {
                if (string.IsNullOrWhiteSpace(req.File)) return Results.BadRequest("❌ File 不可為空");
                if (!SnapshotRestore.IsPlainFileName(req.File))
                    return Results.BadRequest("❌ File 只接受快照資料夾內的檔名，不可含路徑");
                if (req.Scope != null && req.Scope.Any(string.IsNullOrWhiteSpace))
                    return Results.BadRequest("❌ Scope 裡有空的項目");

                PbiInstance inst;
                try { inst = ResolveInstance(ctx); }
                catch (OpException ex) { return ex.StatusCode == 404 ? Results.NotFound(ex.Message) : Results.BadRequest(ex.Message); }

                // 快照只在目標模型自己的資料夾裡找 —— 結構上就不可能還原到別的模型
                string full = Path.Combine(SnapshotDirFor(inst, create: false), req.File);
                if (!File.Exists(full))
                    return Results.NotFound($"在 {inst.FileName} 的快照資料夾中找不到 {req.File}（快照依模型分開存放，不能跨模型還原）");

                bool dryRun = req.DryRun ?? false;
                var scope = new HashSet<string>(
                    (req.Scope != null && req.Scope.Length > 0
                        ? req.Scope
                        : new[] { "measures", "columns", "relationships", "expressions", "mquery" })
                    .Select(s => s.ToLower()));

                Database snapDb;
                try {
                    snapDb = TabularSerializer.DeserializeDatabase(File.ReadAllText(full));
                } catch (Exception ex) {
                    return Results.BadRequest($"❌ 快照檔無法解析: {ex.Message}");
                }
                var snap = snapDb.Model;

                // 快照檔放在專案資料夾裡，是任何程式都改得到的文字檔 —— 還原 M 等於照著那個檔案改寫資料的載入方式
                if (!dryRun && (scope.Contains("mquery") || scope.Contains("expressions"))) {
                    var refused = await ConfirmDataShapeChange(inst, new[] {
                        $"從快照 {req.File} 還原 Power Query（{string.Join("、", scope.Where(s => s == "mquery" || s == "expressions").Select(s => s == "mquery" ? "各資料表的 M 腳本" : "共用查詢"))}）" });
                    if (refused != null) return refused;
                }

                PbiInstance? target = null;
                Model? after = null;
                ProtectionStore.LevelSnapshot? levels = null;
                var renames = new List<RenameRequest>();
                return RunModel(ctx, $"從快照還原 {req.File}（範圍：{string.Join(",", scope)}）", (live, i) => {
                    target = i; after = live;
                    if (!dryRun) levels = ProtectionStore.Capture(i, DerivationLoader.FromModel(live));
                    var outcome = SnapshotRestore.Apply(snap, live, scope, dryRun, req.File);
                    renames = outcome.Renames;
                    return outcome.Report;
                }, save: !dryRun, afterSave: (r, _) => {
                    // 和改名端點一樣：欄位改回原名之後，保護等級不能因此變寬鬆
                    if (target != null && after != null && levels != null && renames.Count > 0) {
                        int pinned = ProtectionStore.Pin(target, DerivationLoader.FromModel(after), levels, renames);
                        if (pinned > 0) Console.WriteLine($"🛡️ 還原名稱之後有 {pinned} 個欄位的等級會變寬鬆，已補上逐欄設定維持原本的等級");
                    }
                    return r;
                });
            });

        }
    }
}
