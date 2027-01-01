using Microsoft.AnalysisServices.Tabular;
// 同樣的理由：只取要用的 JSON 型別，不整個 using System.Text.Json
using JsonDocument  = System.Text.Json.JsonDocument;
using JsonElement   = System.Text.Json.JsonElement;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace PBIBridgeCSharp {

    partial class Program {

        // =====================================================================
        // 報表健檢（PBIP 的報表資料夾）
        // =====================================================================

        /// <summary>
        /// 檢查 PBIP 報表資料夾裡的檔案：JSON 能不能解析、引用的欄位在模型裡存不存在、
        /// 互動設定有沒有指向不存在的視覺、視覺有沒有超出頁面或互相壓到。
        ///
        /// 用途：直接改 visual.json 之後、請使用者在 Power BI 按「接受變更」之前先跑一次。
        /// 改壞的檔案與打錯的欄位名 Power BI 不一定會報錯 —— 常常只是那個視覺變成空白，
        /// 要等人翻到那一頁才會發現。
        ///
        /// 回傳的只有結構資訊：頁面名稱、視覺類型與標題、欄位名稱、座標。
        /// 篩選條件裡的常值（可能是客戶名稱）不會被讀出來，錯誤訊息也只給行號、不引用檔案內容。
        /// </summary>
        static object ValidateReport(Model model, PbiInstance inst) {
            if (string.IsNullOrEmpty(inst.FilePath))
                throw new OpException("❌ 服務不知道這份報表的檔案路徑（先開 Power BI 再從裡面選檔案，或是還沒存過的新報表），找不到報表檔案可以檢查。"
                                    + "請使用者關掉 Power BI、改用雙擊 .pbip 的方式開啟。");
            if (inst.Kind != "PBIP")
                throw new OpException($"❌ 報表健檢只適用 PBIP（報表以文字檔存在專案資料夾裡）。目前開啟的是 {inst.Kind}。");

            var scope     = ResolveSaveScope(inst.FilePath);
            var reportDir = scope.Folders.FirstOrDefault(f =>
                                f.TrimEnd('\\', '/').EndsWith(".Report", StringComparison.OrdinalIgnoreCase))
                            ?? throw new OpException($"❌ 找不到這個 PBIP 的 .Report 資料夾（{scope.Problem ?? "預期在 .pbip 旁邊"}）", 404);
            var pagesDir  = Path.Combine(reportDir, "definition", "pages");
            if (!Directory.Exists(pagesDir))
                throw new OpException("❌ 這份報表不是分檔格式（沒有 definition\\pages 資料夾）。舊的單一 report.json 格式不在健檢範圍。");

            var errors   = new List<object>();
            var warnings = new List<object>();
            void Err(string page, string? visual, string kind, string detail) =>
                errors.Add(new { Page = page, Visual = visual, Kind = kind, Detail = detail });
            void Warn(string page, string? visual, string kind, string detail) =>
                warnings.Add(new { Page = page, Visual = visual, Kind = kind, Detail = detail });

            JsonDocument? Load(string file, string page, string? visual) {
                try {
                    return JsonDocument.Parse(File.ReadAllText(file));
                } catch (System.Text.Json.JsonException ex) {
                    // 只給位置，不帶 ex.Message —— 那裡面可能夾著檔案內容的片段
                    Err(page, visual, "JSON 無法解析",
                        $"{Path.GetFileName(file)} 第 {(ex.LineNumber ?? 0) + 1} 行附近格式錯誤（多了或少了逗號、括號、引號）");
                    return null;
                } catch (Exception ex) {
                    Err(page, visual, "檔案讀取失敗", $"{Path.GetFileName(file)}：{ex.GetType().Name}");
                    return null;
                }
            }

            string? CheckField(string kind, string entity, string prop) {
                var t = model.Tables.Find(entity);
                if (t == null) return $"資料表 '{entity}' 不存在（引用的是 [{prop}]）";
                bool isColumn = t.Columns.Find(prop) != null, isMeasure = t.Measures.Find(prop) != null;
                if (kind == "Column" && !isColumn)
                    return isMeasure ? $"'{entity}'[{prop}] 是量值，卻被當成資料行引用" : $"資料行 '{entity}'[{prop}] 不存在";
                if (kind == "Measure" && !isMeasure)
                    return isColumn ? $"'{entity}'[{prop}] 是資料行，卻被當成量值引用" : $"量值 '{entity}'[{prop}] 不存在";
                if (kind == "Hierarchy" && t.Hierarchies.Find(prop) == null)
                    return $"階層 '{entity}'[{prop}] 不存在";
                return null;
            }

            // 一個欄位引用長這樣：{ "Column": { "Expression": { "SourceRef": { "Entity": "表" } }, "Property": "欄" } }
            // 篩選條件裡 SourceRef 用的是別名（"Source": "d"），別名定義在同一層的 From 陣列。
            static (string Entity, string Prop)? ReadFieldRef(string kind, JsonElement obj, Dictionary<string, string>? aliases) {
                string key = kind == "Hierarchy" ? "Hierarchy" : "Property";
                if (obj.ValueKind != JsonValueKind.Object) return null;
                if (!obj.TryGetProperty("Expression", out var ex) || ex.ValueKind != JsonValueKind.Object) return null;
                if (!ex.TryGetProperty("SourceRef", out var sr) || sr.ValueKind != JsonValueKind.Object) return null;
                if (!obj.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.String) return null;
                string? entity = null;
                if (sr.TryGetProperty("Entity", out var en) && en.ValueKind == JsonValueKind.String) entity = en.GetString();
                else if (aliases != null && sr.TryGetProperty("Source", out var so) && so.ValueKind == JsonValueKind.String)
                    aliases.TryGetValue(so.GetString()!, out entity);
                return entity == null ? null : (entity, prop.GetString()!);
            }

            void Walk(JsonElement el, Dictionary<string, string>? aliases, Action<string, string, string> onRef, int depth = 0) {
                if (depth > 64) return;
                if (el.ValueKind == JsonValueKind.Array) {
                    foreach (var x in el.EnumerateArray()) Walk(x, aliases, onRef, depth + 1);
                    return;
                }
                if (el.ValueKind != JsonValueKind.Object) return;

                if (el.TryGetProperty("From", out var from) && from.ValueKind == JsonValueKind.Array) {
                    var map = aliases == null ? new Dictionary<string, string>() : new Dictionary<string, string>(aliases);
                    foreach (var f in from.EnumerateArray())
                        if (f.ValueKind == JsonValueKind.Object
                            && f.TryGetProperty("Name", out var n)   && n.ValueKind == JsonValueKind.String
                            && f.TryGetProperty("Entity", out var e) && e.ValueKind == JsonValueKind.String)
                            map[n.GetString()!] = e.GetString()!;
                    aliases = map;
                }
                foreach (var p in el.EnumerateObject()) {
                    if (p.Name == "Column" || p.Name == "Measure" || p.Name == "Hierarchy") {
                        var r = ReadFieldRef(p.Name, p.Value, aliases);
                        if (r != null) onRef(p.Name, r.Value.Entity, r.Value.Prop);
                    }
                    Walk(p.Value, aliases, onRef, depth + 1);
                }
            }

            static double Num(JsonElement obj, string name) =>
                obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

            static string? Str(JsonElement obj, string name) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() : null;

            // 視覺的標題文字（讓人認得出是哪一個視覺；沒有標題就用類型 + 代號）
            static string? ReadTitle(JsonElement visual) {
                try {
                    if (!visual.TryGetProperty("visualContainerObjects", out var vco) || vco.ValueKind != JsonValueKind.Object) return null;
                    if (!vco.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.Array) return null;
                    foreach (var item in title.EnumerateArray()) {
                        if (item.ValueKind == JsonValueKind.Object
                            && item.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object
                            && props.TryGetProperty("text", out var text)       && text.ValueKind == JsonValueKind.Object
                            && text.TryGetProperty("expr", out var expr)        && expr.ValueKind == JsonValueKind.Object
                            && expr.TryGetProperty("Literal", out var lit)      && lit.ValueKind == JsonValueKind.Object) {
                            string? v = Str(lit, "Value");
                            if (string.IsNullOrEmpty(v)) continue;
                            if (v!.Length >= 2 && v[0] == '\'' && v[^1] == '\'') v = v.Substring(1, v.Length - 2).Replace("''", "'");
                            return v.Length > 40 ? v.Substring(0, 40) + "…" : v;
                        }
                    }
                } catch { }
                return null;
            }

            // ── 頁面清單 ─────────────────────────────────────────────────────
            var pageDirs = Directory.GetDirectories(pagesDir)
                                    .ToDictionary(d => Path.GetFileName(d), d => d, StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var pagesJson = Path.Combine(pagesDir, "pages.json");
            if (!File.Exists(pagesJson)) {
                Err("(報表)", null, "缺少檔案", "pages\\pages.json 不存在");
            } else {
                using var doc = Load(pagesJson, "(報表)", null);
                if (doc != null) {
                    if (doc.RootElement.TryGetProperty("pageOrder", out var po) && po.ValueKind == JsonValueKind.Array)
                        order = po.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
                    foreach (var id in order.Where(id => !pageDirs.ContainsKey(id)))
                        Err("(報表)", null, "頁面不存在", $"pages.json 的 pageOrder 列了 {id}，但沒有這個頁面資料夾");
                    foreach (var id in pageDirs.Keys.Where(id => !order.Contains(id, StringComparer.OrdinalIgnoreCase)))
                        Warn("(報表)", null, "頁面未列入順序", $"頁面資料夾 {id} 不在 pages.json 的 pageOrder 裡");
                    string? active = Str(doc.RootElement, "activePageName");
                    if (active != null && !pageDirs.ContainsKey(active))
                        Err("(報表)", null, "頁面不存在", $"activePageName 指向不存在的頁面 {active}");
                }
            }

            // ── 報表層篩選 ───────────────────────────────────────────────────
            var reportJson = Path.Combine(reportDir, "definition", "report.json");
            if (File.Exists(reportJson)) {
                using var doc = Load(reportJson, "(報表)", null);
                if (doc != null) {
                    var seen = new HashSet<string>();
                    Walk(doc.RootElement, null, (kind, entity, prop) => {
                        var why = CheckField(kind, entity, prop);
                        if (why != null && seen.Add(why)) Err("(報表)", null, "報表層引用不存在的欄位", why);
                    });
                }
            }

            // 裝飾用的視覺：底板、線條、圖片。它們本來就是拿來疊在別人底下的，不列入重疊檢查
            var decorative = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "shape", "basicShape", "image" };
            var layout = new List<object>();
            int visualCount = 0;

            foreach (var kv in pageDirs.OrderBy(k => {
                         int i = order.FindIndex(o => string.Equals(o, k.Key, StringComparison.OrdinalIgnoreCase));
                         return i < 0 ? int.MaxValue : i; })) {
                string pageName = kv.Key;
                double pageW = 1280, pageH = 720;
                var interactions = new List<(string Source, string Target)>();

                var pageFile = Path.Combine(kv.Value, "page.json");
                if (!File.Exists(pageFile)) {
                    Err(pageName, null, "缺少檔案", "page.json 不存在");
                } else {
                    using var doc = Load(pageFile, pageName, null);
                    if (doc != null) {
                        var r = doc.RootElement;
                        pageName = Str(r, "displayName") ?? pageName;
                        if (r.TryGetProperty("width", out var w)  && w.ValueKind == JsonValueKind.Number) pageW = w.GetDouble();
                        if (r.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number) pageH = h.GetDouble();
                        if (r.TryGetProperty("visualInteractions", out var vi) && vi.ValueKind == JsonValueKind.Array)
                            foreach (var x in vi.EnumerateArray()) {
                                string? s = Str(x, "source"), t = Str(x, "target");
                                if (s != null && t != null) interactions.Add((s, t));
                            }
                        var seen = new HashSet<string>();
                        string pn = pageName;
                        Walk(r, null, (kind, entity, prop) => {
                            var why = CheckField(kind, entity, prop);
                            if (why != null && seen.Add(why)) Err(pn, null, "頁面層引用不存在的欄位", why);
                        });
                    }
                }

                var names = new HashSet<string>(StringComparer.Ordinal);
                var rects = new List<(string Label, double X, double Y, double W, double H)>();
                var visualsDir = Path.Combine(kv.Value, "visuals");
                if (!Directory.Exists(visualsDir)) continue;

                foreach (var vdir in Directory.GetDirectories(visualsDir)) {
                    string folder = Path.GetFileName(vdir);
                    var vf = Path.Combine(vdir, "visual.json");
                    if (!File.Exists(vf)) { Warn(pageName, folder, "缺少檔案", "視覺資料夾裡沒有 visual.json"); continue; }
                    using var doc = Load(vf, pageName, folder);
                    if (doc == null) continue;
                    visualCount++;

                    var r = doc.RootElement;
                    string name = Str(r, "name") ?? folder;
                    bool isGroup = r.TryGetProperty("visualGroup", out _);
                    string type = isGroup ? "群組" : "(未知類型)";
                    string? title = null;
                    bool hasVisual = r.TryGetProperty("visual", out var vis) && vis.ValueKind == JsonValueKind.Object;
                    if (hasVisual) {
                        type  = Str(vis, "visualType") ?? type;
                        title = ReadTitle(vis);
                    }
                    string label = title != null ? $"{type}「{title}」" : $"{type} {name}";
                    if (!names.Add(name)) Err(pageName, label, "視覺名稱重複", $"同一頁有兩個視覺的 name 都是 {name}");

                    // 欄位引用
                    var seen = new HashSet<string>();
                    Walk(r, null, (kind, entity, prop) => {
                        var why = CheckField(kind, entity, prop);
                        if (why != null && seen.Add(why)) Err(pageName, label, "引用不存在的欄位", why);
                    });

                    // queryRef：格式設定（條件式底色、欄寬…）是用 queryRef 對應欄位的。
                    // 換了欄位卻沒跟著改 queryRef，或格式設定還指著已經拿掉的欄位，格式就默默失效。
                    if (hasVisual) {
                        var queryRefs = new HashSet<string>(StringComparer.Ordinal);
                        if (vis.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.Object
                            && q.TryGetProperty("queryState", out var qs) && qs.ValueKind == JsonValueKind.Object) {
                            foreach (var role in qs.EnumerateObject()) {
                                if (role.Value.ValueKind != JsonValueKind.Object
                                    || !role.Value.TryGetProperty("projections", out var projs) || projs.ValueKind != JsonValueKind.Array) continue;
                                foreach (var proj in projs.EnumerateArray()) {
                                    string? qr = Str(proj, "queryRef");
                                    if (qr == null) continue;
                                    queryRefs.Add(qr);
                                    if (!proj.TryGetProperty("field", out var field) || field.ValueKind != JsonValueKind.Object) continue;
                                    foreach (var kind in new[] { "Column", "Measure" }) {
                                        if (!field.TryGetProperty(kind, out var fo)) continue;
                                        var fr = ReadFieldRef(kind, fo, null);
                                        if (fr != null && qr != $"{fr.Value.Entity}.{fr.Value.Prop}")
                                            Warn(pageName, label, "queryRef 與欄位不一致",
                                                 $"欄位是 {fr.Value.Entity}.{fr.Value.Prop}，queryRef 卻是 {qr}");
                                    }
                                }
                            }
                        }
                        if (queryRefs.Count > 0 && vis.TryGetProperty("objects", out var objs)) {
                            var orphan = new HashSet<string>();
                            void FindSelectors(JsonElement el, int depth = 0) {
                                if (depth > 32) return;
                                if (el.ValueKind == JsonValueKind.Array) { foreach (var x in el.EnumerateArray()) FindSelectors(x, depth + 1); return; }
                                if (el.ValueKind != JsonValueKind.Object) return;
                                if (el.TryGetProperty("selector", out var sel) && sel.ValueKind == JsonValueKind.Object) {
                                    string? md = Str(sel, "metadata");
                                    if (md != null && !queryRefs.Contains(md)) orphan.Add(md);
                                }
                                foreach (var p in el.EnumerateObject()) FindSelectors(p.Value, depth + 1);
                            }
                            FindSelectors(objs);
                            foreach (var md in orphan)
                                Warn(pageName, label, "格式設定指向不在這個視覺裡的欄位", $"{md}（這個視覺的欄位裡沒有它，設定不會生效）");
                        }
                    }

                    // 布林欄位上的視覺層篩選：2026-09-24 遇過 Power BI 存檔時把它整個丟掉、而且沒有任何提示
                    if (r.TryGetProperty("filterConfig", out var fc) && fc.ValueKind == JsonValueKind.Object
                        && fc.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Array) {
                        foreach (var f in filters.EnumerateArray()) {
                            if (f.ValueKind != JsonValueKind.Object || !f.TryGetProperty("filter", out _)) continue;
                            if (!f.TryGetProperty("field", out var ff) || ff.ValueKind != JsonValueKind.Object
                                || !ff.TryGetProperty("Column", out var fcol)) continue;
                            var fr = ReadFieldRef("Column", fcol, null);
                            if (fr == null) continue;
                            var col = model.Tables.Find(fr.Value.Entity)?.Columns.Find(fr.Value.Prop);
                            if (col != null && col.DataType == DataType.Boolean)
                                Warn(pageName, label, "篩選條件用了布林欄位",
                                     $"'{fr.Value.Entity}'[{fr.Value.Prop}] 是 True/False 欄位。曾遇過 Power BI 存檔時把這種視覺層篩選丟掉 —— 改用文字欄位比較保險");
                        }
                    }

                    // 位置
                    bool hidden  = r.TryGetProperty("isHidden", out var ih) && ih.ValueKind == JsonValueKind.True;
                    bool grouped = r.TryGetProperty("parentGroupName", out _);
                    if (!r.TryGetProperty("position", out var pos) || pos.ValueKind != JsonValueKind.Object) {
                        if (!isGroup) Warn(pageName, label, "缺少位置", "visual.json 沒有 position");
                        continue;
                    }
                    // 版面：每個視覺在哪裡、多大。AI 靠這個確認排版，不用截圖
                    layout.Add(new { Page = pageName, Visual = name, Type = type, Title = title,
                                     X = Math.Round(Num(pos, "x")), Y = Math.Round(Num(pos, "y")),
                                     W = Math.Round(Num(pos, "width")), H = Math.Round(Num(pos, "height")),
                                     PageW = pageW, PageH = pageH, Hidden = hidden, Grouped = grouped || isGroup });
                    if (hidden || grouped || isGroup) continue;      // 群組內的座標是相對群組的，不在這裡判斷
                    double x = Num(pos, "x"), y = Num(pos, "y"), vw = Num(pos, "width"), vh = Num(pos, "height");
                    if (vw < 1 || vh < 1)
                        Warn(pageName, label, "大小為零", $"寬 {vw:0}、高 {vh:0}");
                    else if (x < -0.5 || y < -0.5 || x + vw > pageW + 0.5 || y + vh > pageH + 0.5)
                        Warn(pageName, label, "超出頁面", $"位置 ({x:0}, {y:0})、大小 {vw:0}×{vh:0}，頁面是 {pageW:0}×{pageH:0}");
                    if (!decorative.Contains(type) && vw >= 1 && vh >= 1) rects.Add((label, x, y, vw, vh));
                }

                foreach (var (s, t) in interactions) {
                    if (!names.Contains(s)) Warn(pageName, null, "互動設定指向不存在的視覺", $"source = {s}");
                    if (!names.Contains(t)) Warn(pageName, null, "互動設定指向不存在的視覺", $"target = {t}");
                }

                // 重疊：只抓「部分重疊」。一個完全落在另一個裡面，當成刻意的疊放（例如卡片裡再放一個小標籤）
                for (int i = 0; i < rects.Count; i++) {
                    for (int j = i + 1; j < rects.Count; j++) {
                        var a = rects[i]; var b = rects[j];
                        double ow = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
                        double oh = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
                        if (ow <= 1 || oh <= 1) continue;
                        bool aInB = a.X >= b.X - 1 && a.Y >= b.Y - 1 && a.X + a.W <= b.X + b.W + 1 && a.Y + a.H <= b.Y + b.H + 1;
                        bool bInA = b.X >= a.X - 1 && b.Y >= a.Y - 1 && b.X + b.W <= a.X + a.W + 1 && b.Y + b.H <= a.Y + a.H + 1;
                        if (aInB || bInA) continue;
                        Warn(pageName, a.Label, "視覺互相重疊", $"與 {b.Label} 重疊 {ow:0}×{oh:0}");
                    }
                }
            }

            return new {
                CheckedAt    = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Report       = Path.GetFileName(reportDir.TrimEnd('\\', '/')),
                Pages        = pageDirs.Count,
                Visuals      = visualCount,
                ErrorCount   = errors.Count,
                WarningCount = warnings.Count,
                Errors       = errors.Take(200).ToList(),
                Warnings     = warnings.Take(200).ToList(),
                Layout       = layout,
                Notes = new[] {
                    "Errors 會讓視覺壞掉或變成空白；Warnings 是值得看一眼的版面與設定問題，不一定是錯。",
                    "檢查的是「磁碟上的報表檔案」對「Power BI 記憶體中的模型」。改完檔案、使用者還沒按接受變更之前，畫面上看到的仍是舊版。",
                    "查不到的：文字有沒有被擠壓、配色、圖表好不好讀 —— 那些要看畫面。書籤與行動版配置不在檢查範圍。"
                }
            };
        }

    }
}
