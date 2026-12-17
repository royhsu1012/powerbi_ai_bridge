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
                if (req.File.Contains("..") || req.File.Contains('/') || req.File.Contains('\\'))
                    return Results.BadRequest("❌ File 只接受快照資料夾內的檔名，不可含路徑");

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

                return RunModel(ctx, $"從快照還原 {req.File}（範圍：{string.Join(",", scope)}）", (live, _) => {
                    var actions = new List<object>();
                    void Log(string action, string obj, string detail = "") =>
                        actions.Add(new { Action = action, Object = obj, Detail = detail });

                    foreach (var snapTable in snap.Tables) {
                        var liveTable = live.Tables.Find(snapTable.Name);
                        if (liveTable == null) { Log("跳過(表格不存在)", $"'{snapTable.Name}'", "還原不會重建整張表格"); continue; }

                        if (scope.Contains("measures")) {
                            foreach (var sm in snapTable.Measures) {
                                var lm = liveTable.Measures.Find(sm.Name);
                                if (lm == null) {
                                    if (!dryRun) liveTable.Measures.Add(new Measure {
                                        Name = sm.Name, Expression = sm.Expression, FormatString = sm.FormatString,
                                        Description = sm.Description, DisplayFolder = sm.DisplayFolder, IsHidden = sm.IsHidden });
                                    Log("新增量值", $"'{snapTable.Name}'[{sm.Name}]");
                                } else if (lm.Expression != sm.Expression || lm.FormatString != sm.FormatString) {
                                    if (!dryRun) { lm.Expression = sm.Expression; lm.FormatString = sm.FormatString;
                                                   lm.Description = sm.Description; lm.DisplayFolder = sm.DisplayFolder; }
                                    Log("還原量值公式", $"'{snapTable.Name}'[{sm.Name}]");
                                }
                            }
                            foreach (var lm in liveTable.Measures.ToList()) {
                                if (snapTable.Measures.Find(lm.Name) == null) {
                                    if (!dryRun) liveTable.Measures.Remove(lm);
                                    Log("刪除量值(快照中不存在)", $"'{snapTable.Name}'[{lm.Name}]");
                                }
                            }
                        }

                        if (scope.Contains("columns")) {
                            foreach (var sc in snapTable.Columns.OfType<CalculatedColumn>()) {
                                var lc = liveTable.Columns.Find(sc.Name);
                                if (lc == null) {
                                    if (!dryRun) liveTable.Columns.Add(new CalculatedColumn {
                                        Name = sc.Name, Expression = sc.Expression, DataType = sc.DataType });
                                    Log("新增計算資料行", $"'{snapTable.Name}'[{sc.Name}]");
                                } else if (lc is CalculatedColumn lcc && lcc.Expression != sc.Expression) {
                                    if (!dryRun) lcc.Expression = sc.Expression;
                                    Log("還原計算資料行公式", $"'{snapTable.Name}'[{sc.Name}]");
                                }
                            }
                        }

                        if (scope.Contains("mquery")) {
                            var sp = snapTable.Partitions.FirstOrDefault(p => p.Source is MPartitionSource);
                            var lp = liveTable.Partitions.FirstOrDefault(p => p.Source is MPartitionSource);
                            if (sp != null && lp != null) {
                                var sSrc = (MPartitionSource)sp.Source;
                                var lSrc = (MPartitionSource)lp.Source;
                                if (sSrc.Expression != lSrc.Expression) {
                                    if (!dryRun) lSrc.Expression = sSrc.Expression;
                                    Log("還原 M 腳本", $"'{snapTable.Name}'", "還原後需要 /api/refresh 才會生效");
                                }
                            }
                        }
                    }

                    if (scope.Contains("relationships")) {
                        string Key(SingleColumnRelationship r) =>
                            $"{r.FromTable.Name}|{r.FromColumn.Name}|{r.ToTable.Name}|{r.ToColumn.Name}";
                        var snapRels = snap.Relationships.OfType<SingleColumnRelationship>().ToList();
                        var liveRels = live.Relationships.OfType<SingleColumnRelationship>().ToList();
                        var snapKeys = new HashSet<string>(snapRels.Select(Key));
                        var liveKeys = new HashSet<string>(liveRels.Select(Key));

                        foreach (var sr in snapRels.Where(r => !liveKeys.Contains(Key(r)))) {
                            var ft = live.Tables.Find(sr.FromTable.Name);
                            var tt = live.Tables.Find(sr.ToTable.Name);
                            var fc = ft?.Columns.Find(sr.FromColumn.Name);
                            var tc = tt?.Columns.Find(sr.ToColumn.Name);
                            if (fc == null || tc == null) { Log("跳過關聯(欄位不存在)", Key(sr)); continue; }
                            if (!dryRun) live.Relationships.Add(new SingleColumnRelationship {
                                Name = Guid.NewGuid().ToString(), FromColumn = fc, ToColumn = tc,
                                FromCardinality = sr.FromCardinality, ToCardinality = sr.ToCardinality,
                                CrossFilteringBehavior = sr.CrossFilteringBehavior, IsActive = sr.IsActive });
                            Log("新增關聯", Key(sr));
                        }
                        foreach (var lr in liveRels.Where(r => !snapKeys.Contains(Key(r)))) {
                            if (!dryRun) live.Relationships.Remove(lr);
                            Log("刪除關聯(快照中不存在)", Key(lr));
                        }
                    }

                    if (scope.Contains("expressions")) {
                        foreach (var se in snap.Expressions) {
                            var le = live.Expressions.Find(se.Name);
                            if (le == null) {
                                if (!dryRun) live.Expressions.Add(new NamedExpression {
                                    Name = se.Name, Kind = se.Kind, Expression = se.Expression, Description = se.Description });
                                Log("新增共用運算式", se.Name);
                            } else if (le.Expression != se.Expression) {
                                if (!dryRun) le.Expression = se.Expression;
                                Log("還原共用運算式", se.Name);
                            }
                        }
                        foreach (var le in live.Expressions.ToList()) {
                            if (snap.Expressions.Find(le.Name) == null) {
                                if (!dryRun) live.Expressions.Remove(le);
                                Log("刪除共用運算式(快照中不存在)", le.Name);
                            }
                        }
                    }

                    // ⚠️ 還原刻意不刪除表格與角色。這裡把「沒被涵蓋到的東西」明確列出來，
                    //    否則呼叫端會誤以為模型已完全回到快照當時的狀態。
                    var uncoveredTables = live.Tables
                        .Where(lt => snap.Tables.Find(lt.Name) == null
                                     && !lt.Name.StartsWith("LocalDateTable_")
                                     && !lt.Name.StartsWith("DateTableTemplate_"))
                        .Select(lt => new {
                            Table = lt.Name,
                            Measures = lt.Measures.Count,
                            IsCalculationGroup = lt.CalculationGroup != null
                        }).ToList();

                    var uncoveredRoles = live.Roles
                        .Where(r => snap.Roles.Find(r.Name) == null)
                        .Select(r => r.Name).ToList();

                    bool implicitChanged = live.DiscourageImplicitMeasures != snap.DiscourageImplicitMeasures;

                    int uncovered = uncoveredTables.Count + uncoveredRoles.Count + (implicitChanged ? 1 : 0);

                    return new {
                        message     = (dryRun ? "DryRun 完成，未寫入任何變更" : $"還原完成，共套用 {actions.Count} 項變更")
                                      + (uncovered > 0 ? $"；⚠️ 另有 {uncovered} 項不在還原範圍內，請見 Uncovered" : ""),
                        Snapshot    = req.File,
                        DryRun      = dryRun,
                        Scope       = scope.ToList(),
                        ChangeCount = actions.Count,
                        Changes     = actions,
                        Uncovered   = new {
                            NewTablesNotRemoved = uncoveredTables,
                            NewRolesNotRemoved  = uncoveredRoles,
                            DiscourageImplicitMeasuresDiffers = implicitChanged
                                ? $"目前={live.DiscourageImplicitMeasures}，快照={snap.DiscourageImplicitMeasures}"
                                : null,
                            Note = "還原不會刪除表格、角色，也不會改模型層級屬性 —— 請用 Remove-PbiTable / Remove-PbiRole / Set-PbiModelProps 自行處理。"
                        }
                    };
                }, save: !dryRun);
            });

        }
    }
}
