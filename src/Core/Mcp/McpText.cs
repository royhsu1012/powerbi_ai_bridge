using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 把 /api 的 JSON 排成給 AI 讀的短文字。格式和 tools\PBI-Bridge.ps1 的 Get-PbiMap、-Text 相同：
    /// 表名一次、欄名一行、每列一行，比原始 JSON 省掉大部分的重複。
    /// </summary>
    static class McpText {
        const int MaxMapChars = 12_000, MaxFormulas = 30, MaxTables = 30;

        /// <summary>可以直接貼進 DAX 的名稱寫法：'表''名'、[欄]]名]</summary>
        static string Table(string? name) => "'" + name?.Replace("'", "''") + "'";
        static string Column(string? name) => "[" + name?.Replace("]", "]]") + "]";

        static bool Like(string? text, string? pattern) =>
            string.IsNullOrWhiteSpace(pattern)
            || Regex.IsMatch(text ?? "", "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public static string Formula(string? dax) => Regex.Replace(dax ?? "", @"\r\n?", "\n").Trim('\n').TrimEnd();

        public static string Instances(IEnumerable<JsonElement> list) =>
            string.Join("\n", list.Select(i => $"   Port {i.Int("port")}  {i.Text("filePath") ?? i.Text("fileName") ?? "(未命名)"}  [{i.Text("kind")}]"));

        // ── 查詢結果 ────────────────────────────────────────────────────────────

        public static string Rows(JsonElement result) {
            var cols = result.Items("columns").Select(c => c.GetString()!).ToList();
            var rows = result.Items("rows");
            var text = new StringBuilder();
            text.Append(result.True("truncated") ? $"⚠️ 只帶回前 {rows.Count} 列，後面還有，不要當成全部（總數用 COUNTROWS）" : $"{rows.Count} 列");
            var codes = result.Items("pseudonymized").Select(c => c.GetString()).ToList();
            if (codes.Count > 0) text.Append($"\n這些欄位的值是代號，不是真名：{string.Join("、", codes)}");
            if (result.True("approvedByUser")) text.Append("\n⚠️ 這次是使用者放行的，裡面是真實內容");
            text.Append('\n').Append(string.Join('\t', cols));
            foreach (var row in rows) text.Append('\n').Append(string.Join('\t', cols.Select(c => Cell(row.Get(c)))));
            return text.ToString();
        }

        // 空白（BLANK）留空，空字串是 ""，換行與定位字元跳脫，日期沒有時間就不寫 T00:00:00
        static string Cell(JsonElement v) {
            if (v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return "";
            if (v.ValueKind != JsonValueKind.String) return v.GetRawText();
            string s = v.GetString()!;
            if (s.Length == 0) return "\"\"";
            s = Regex.Replace(s, @"\r\n|\r|\n", @"\n").Replace("\t", @"\t");
            return Regex.Replace(s, @"^(\d{4}-\d\d-\d\d)T00:00:00$", "$1");
        }

        // ── 量值的公式 ──────────────────────────────────────────────────────────

        public static string Measures(JsonElement schema, string? name, string? table) {
            var found = schema.Items("tables").Where(t => Like(t.Text("name"), table))
                .Select(t => (Table: t.Text("name"), Items: t.Items("measures").Where(m => Like(m.Text("name"), name)).ToList()))
                .Where(g => g.Items.Count > 0).ToList();
            int count = found.Sum(g => g.Items.Count);
            if (count == 0) return "沒有符合的量值";
            var lines = new List<string>();
            if (count > MaxFormulas) {
                lines.Add($"符合的有 {count} 個，這裡只列名稱。把 measure 或 table 寫得更明確再讀公式。");
                lines.AddRange(found.Select(g => $"{Table(g.Table)}：{string.Join(' ', g.Items.Select(m => Column(m.Text("name"))))}"));
                return string.Join('\n', lines);
            }
            foreach (var g in found) {
                lines.Add(Table(g.Table));
                foreach (var m in g.Items) {
                    string head = "── " + Column(m.Text("name"));
                    if (!string.IsNullOrEmpty(m.Text("formatString"))) head += "　格式 " + m.Text("formatString");
                    if (!string.IsNullOrEmpty(m.Text("description")))  head += "　說明 " + Regex.Replace(m.Text("description")!, @"\s*[\r\n]+\s*", " ");
                    lines.Add(head);
                    lines.Add(Formula(m.Text("expression")));
                }
            }
            return string.Join('\n', lines);
        }

        // ── 模型地圖 ────────────────────────────────────────────────────────────

        static readonly Dictionary<string, string> Marks = new() { ["open"] = "", ["pseudonym"] = "~", ["countOnly"] = "#", ["aggregateOnly"] = "+" };
        static readonly Dictionary<string, string> Types = new() {
            ["String"] = "文字", ["Int64"] = "整數", ["Double"] = "小數", ["Decimal"] = "定點小數", ["DateTime"] = "日期", ["Boolean"] = "是否" };

        public static string Map(JsonElement schema, JsonElement relationships, JsonElement protection, string? table) {
            var tables = schema.Items("tables").Where(t => Like(t.Text("name"), table)).ToList();
            if (tables.Count == 0) return $"沒有符合「{table}」的資料表（一共有 {schema.Items("tables").Count} 張）";

            var levels = new Dictionary<(string?, string?), string?>();
            foreach (var t in protection.Items("tables"))
                foreach (var c in t.Items("columns")) levels[(t.Text("name"), c.Text("name"))] = c.Text("level");

            var head = new List<string>();
            if (protection.ValueKind != JsonValueKind.Object) head.Add("⚠️ 讀不到保護等級。標 ? 的欄位不要當成開放");
            else if (protection.Text("problem") is string p)  head.Add($"⚠️ 保護設定讀不出來，查詢會被擋下：{p}");
            else if (!protection.True("enabled"))             head.Add("⚠️ 資料保護關閉中（appsettings.json），下面的等級不會強制執行");
            else if (protection.True("allOpen"))              head.Add("🔓 全開放：使用者在儀表板關閉了保護，每一欄的內容都讀得到");
            head.Add("記號：~ 換成代號　# 只能計數　+ 只能彙總　? 查不到等級　沒有記號就是開放");

            List<string> full = new(), brief = new();
            foreach (var t in tables) {
                string name = Table(t.Text("name")) + (t.True("isHidden") ? " [隱藏]" : "") + (string.IsNullOrEmpty(t.Text("expression")) ? "" : " [計算表]");
                var columns = t.Items("columns").Select(c => (
                    Type: Types.GetValueOrDefault(c.Text("dataType") ?? "", c.Text("dataType") ?? "?"),
                    Name: Column(c.Text("name")),
                    Mark: levels.TryGetValue((t.Text("name"), c.Text("name")), out var lv) && lv != null && Marks.TryGetValue(lv, out var m) ? m : "?")).ToList();
                var items    = t.Items("calculationItems").Select(i => Column(i.Text("name"))).ToList();
                var measures = t.Items("measures").Select(m => Column(m.Text("name"))).ToList();
                full.Add(name + string.Concat(columns.GroupBy(c => c.Type).Select(g => $" | {g.Key} {string.Join(' ', g.Select(c => c.Name + c.Mark))}"))
                              + (items.Count > 0 ? $" | 計算項目 {string.Join(' ', items)}" : "")
                              + (measures.Count > 0 ? $" | 量值 {string.Join(' ', measures)}" : ""));
                int guarded = columns.Count(c => c.Mark != "");
                brief.Add($"{name}　欄位 {columns.Count}{(guarded > 0 ? $"（受限 {guarded}）" : "")}　量值 {measures.Count}");
            }
            // 大模型的完整地圖動輒幾萬字元：沒指定表時先給目錄，要哪張再讀哪張
            int size = full.Sum(l => l.Length);
            bool tooBig = string.IsNullOrWhiteSpace(table) && size > MaxMapChars;
            if (tooBig) head.Add($"模型很大（{tables.Count} 張表），這裡只列每張表有幾欄、幾個量值。要看欄位就給 table，可用 *。");
            var lines = head.Concat(tooBig ? brief : full).ToList();

            var links = relationships.Items("relationships").Where(r => Like(r.Text("fromTable"), table) || Like(r.Text("toTable"), table)).ToList();
            // Power BI 替每個日期欄位自動建一張表，名稱是一長串代碼。寫 DAX 用不到，只留下是哪些欄位
            static bool Auto(JsonElement r) => r.Text("toTable") is string to && (to.StartsWith("LocalDateTable_") || to.StartsWith("DateTableTemplate_"));
            var own = links.Where(r => !Auto(r)).ToList();
            if (own.Count > 0) lines.Add("關聯（多 → 一，單向；例外寫在括號裡）：");
            foreach (var r in own) {
                var odd = new List<string>();
                if (!r.True("isActive")) odd.Add("停用");
                if (r.Text("crossFilterDirection") == "BothDirections") odd.Add("雙向");
                else if (r.Text("crossFilterDirection") != "OneDirection") odd.Add("篩選 " + r.Text("crossFilterDirection"));
                if (r.Text("cardinality") != "Many -> One") odd.Add(r.Text("cardinality") ?? "?");
                lines.Add($"{Table(r.Text("fromTable"))}{Column(r.Text("fromColumn"))} → {Table(r.Text("toTable"))}{Column(r.Text("toColumn"))}"
                        + (odd.Count > 0 ? $"（{string.Join("、", odd)}）" : ""));
            }
            var dated = links.Where(Auto).GroupBy(r => r.Text("fromTable"))
                .Select(g => $"{Table(g.Key)} {string.Join(' ', g.Select(r => Column(r.Text("fromColumn"))))}").ToList();
            if (dated.Count > 0) lines.Add($"接到自動日期表的日期欄位（Power BI 自動建立，表名不用寫進 DAX）：{string.Join("、", dated)}");
            return string.Join('\n', lines);
        }

        // ── 現況 ────────────────────────────────────────────────────────────────

        public static string Overview(JsonElement file, JsonElement schema, JsonElement health, JsonElement protection, JsonElement style) {
            var tables = schema.Items("tables");
            var lines  = new List<string> {
                $"📂 {file.Text("fileName") ?? "(未命名)"}  (Port {file.Int("port")}, {file.Text("kind")})",
                file.Text("filePath") is string path ? $"   路徑：{path}"
                    : "   ⚠️ 路徑不明（從 Power BI 裡面開啟的）：讀寫照常，但快照重開之後找不回來",
                $"模型：{tables.Count} 張表／{tables.Sum(t => t.Items("columns").Count)} 個資料行／{tables.Sum(t => t.Items("measures").Count)} 個量值／{health.Int("totalRelationships")} 條關聯"
            };

            var f = health.Get("findings");
            var broken = f.Items("brokenObjects").Select(b => b.Text("object")).ToList();
            lines.Add(broken.Count == 0 ? "健檢：沒有壞掉的公式"
                : $"健檢：⛔ 有 {broken.Count} 個壞掉的公式：{string.Join("、", broken.Take(8))}{(broken.Count > 8 ? " …" : "")}（既有的問題，先告訴使用者）");
            var hints = new[] {
                ("雙向關聯", f.Items("biDirectionalRelationships").Count), ("多對多關聯", f.Items("manyToManyRelationships").Count),
                ("停用的關聯", f.Items("inactiveRelationships").Count),     ("同名量值", f.Items("duplicateMeasureNames").Count),
                ("沒設格式的量值", f.Items("measuresWithoutFormat").Count), ("孤島表", f.Items("islandTables").Count),
                ("可能沒用到的資料行", f.Items("possiblyUnusedColumns").Count), ("該改成量值的計算資料行", f.Items("calcColumnsUsingAggregation").Count),
                ("自動日期表", f.Int("autoDateTableCount")) }.Where(h => h.Item2 > 0).Select(h => $"{h.Item1} {h.Item2}").ToList();
            if (hints.Count > 0) lines.Add("   其他建議：" + string.Join("、", hints));

            lines.AddRange(Protection(protection));

            if (style.Text("mode") is string mode && mode != "default") {
                var pack = style.Get("style");
                lines.Add(pack.True("found") ? $"報表風格：照風格文件「{pack.Text("name")}」，做頁面與視覺之前先讀 {pack.Text("guide")}"
                                             : $"報表風格：選了風格文件「{mode}」，但這台電腦找不到，先告訴使用者");
            }

            var restricted = protection.Items("tables").ToDictionary(t => t.Text("name")!, t => t.Items("columns").Count(c => c.Text("level") is string l && l != "open"));
            lines.Add("資料表（資料行／量值／受限的資料行）：");
            lines.AddRange(tables.Take(MaxTables).Select(t =>
                $"   {t.Text("name")}：{t.Items("columns").Count}／{t.Items("measures").Count}／{restricted.GetValueOrDefault(t.Text("name")!)}{(t.True("isHidden") ? "  [隱藏]" : "")}"));
            if (tables.Count > MaxTables) lines.Add($"   …還有 {tables.Count - MaxTables} 張，用 pbi_map 看");
            return string.Join('\n', lines);
        }

        static IEnumerable<string> Protection(JsonElement p) {
            if (!p.True("enabled")) { yield return "資料保護：⚠️ 關閉中（appsettings.json），查詢可以取出任何欄位的內容"; yield break; }
            if (p.Text("problem") != null) { yield return "資料保護：⛔ 設定檔讀不出來，查詢全部會被擋下。請使用者到儀表板的「資料保護」分頁按「重設」"; yield break; }
            if (p.True("allOpen")) {
                var u = p.Get("underlyingSummary");
                yield return $"資料保護：🔓 全開放。使用者自己在儀表板關閉的（自 {p.Text("allOpenSince")}），不要替他恢復。恢復後有 {u.Int("pseudonym") + u.Int("countOnly") + u.Int("aggregateOnly")} 欄受限";
            } else {
                var by = p.Items("tables").SelectMany(t => t.Items("columns")).GroupBy(c => c.Text("level") ?? "").ToDictionary(g => g.Key, g => g.Count());
                yield return $"資料保護：開放 {by.GetValueOrDefault("open")}／換成代號 {by.GetValueOrDefault("pseudonym")}／只能計數 {by.GetValueOrDefault("countOnly")}／只能彙總 {by.GetValueOrDefault("aggregateOnly")}";
                if (!p.True("configured"))
                    yield return "   ⚠️ 這份模型還沒設定過，中文欄名幾乎都是開放的。查資料之前先提醒使用者到儀表板設定";
            }
            if (p.Text("inheritedFrom") is string from) yield return $"   設定是靠內容認回來的（當時的檔案：{from}），請使用者到儀表板掃一眼";
            if (p.Items("stale").Count > 0) yield return $"   有 {p.Items("stale").Count} 筆設定對不到現在的欄位（改名或刪除了）";
        }
    }
}
