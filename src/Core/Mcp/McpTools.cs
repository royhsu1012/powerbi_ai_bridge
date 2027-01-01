using System.Text.Json;
using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

    public sealed record ToolReply(string Text, bool IsError = false);

    /// <summary>服務自己的 /api 回了什麼。</summary>
    public sealed record ApiReply(int Status, string Body) {
        public bool Ok => Status is >= 200 and < 300;
        public JsonElement Json {
            get {
                try { return JsonSerializer.Deserialize<JsonElement>(Body); }
                catch (JsonException) { return default; }
            }
        }
    }

    /// <summary>body 是 null 就用 GET，否則 POST。target 是 Port。</summary>
    public delegate Task<ApiReply> ApiCall(string path, string? target, object? body);

    /// <summary>
    /// 給 AI 的 MCP 工具。只做翻譯：每個工具都轉成對 /api 的呼叫，再把結果排成短的文字。
    /// 資料保護、確認視窗、自動快照、稽核都在 /api 後面，從哪個入口進來都一樣 —— 這裡不做任何判斷，也沒有例外。
    /// </summary>
    public sealed class McpTools {
        readonly ApiCall _api;
        public McpTools(ApiCall api) => _api = api;

        /// <summary>客戶端每次對話都會載入，只放不知道就會出事的規則。</summary>
        public const string Instructions =
            """
            讀寫使用者電腦上正在執行的 Power BI Desktop 模型。
            1. 先跑 pbi_overview 確認是哪個檔案。同時開了多個時問使用者，不要猜。
            2. 查詢結果會離開這台電腦。欄位等級由使用者設定、伺服器強制。被擋下時改用彙總寫法；不要換寫法繞過，也不要用計數加篩選一步步問出內容。使用者拒絕或沒回答就不要重送。
            3. 不要替使用者放寬、關閉或恢復保護，請他到儀表板 http://localhost:5500/ 做。
            4. ID_ 開頭的值是代號，不是真名。
            5. 寫入只進記憶體。寫完用 pbi_query 換個寫法驗算，再請使用者按 Ctrl+S 存檔。沒驗算就不算完成。
            6. 這裡沒有的動作（Power Query、關聯、刪除、改名、還原）用 tools/PBI-Bridge.ps1，先讀 AGENTS.md。
            """;

        public const string Definitions =
            """
            [
              {
                "name": "pbi_overview",
                "title": "看現況",
                "description": "開工與寫入之前先跑：是哪個 Power BI 檔案、有沒有壞掉的公式、資料保護狀態、資料表清單。",
                "inputSchema": { "type": "object", "additionalProperties": false, "properties": {
                  "file": { "type": "string", "description": "同時開了多個 Power BI 時指定：檔名片段或 Port" } } },
                "annotations": { "readOnlyHint": true, "openWorldHint": false }
              },
              {
                "name": "pbi_map",
                "title": "讀結構",
                "description": "每張表的欄位、型別、保護記號、量值名稱與關聯，寫 DAX 之前先看。給 measure 就改成讀量值的完整公式。不含資料內容。",
                "inputSchema": { "type": "object", "additionalProperties": false, "properties": {
                  "table": { "type": "string", "description": "表名，可用 *" },
                  "measure": { "type": "string", "description": "量值名稱，可用 *" },
                  "file": { "type": "string", "description": "同時開了多個 Power BI 時指定：檔名片段或 Port" } } },
                "annotations": { "readOnlyHint": true, "openWorldHint": false }
              },
              {
                "name": "pbi_query",
                "title": "查詢",
                "description": "唯讀 DAX 查詢，以 EVALUATE 或 DEFINE 開頭。能彙總就不要拉明細。受限欄位（記號見 pbi_map）：~ 只能計數或直接當分組鍵，結果是代號；# 只能用計數函式；+ 只能用彙總函式。",
                "inputSchema": { "type": "object", "additionalProperties": false, "required": ["dax"], "properties": {
                  "dax": { "type": "string" },
                  "max_rows": { "type": "integer", "description": "最多幾列。不給就是明細 50、彙總 300" },
                  "ask_user": { "type": "boolean", "description": "上一次被擋、而且回應說可以請使用者放行時才用。先在對話裡說明要看什麼、為什麼，再重送同一句，由使用者在確認視窗決定" },
                  "file": { "type": "string", "description": "同時開了多個 Power BI 時指定：檔名片段或 Port" } } },
                "annotations": { "readOnlyHint": true, "openWorldHint": false }
              },
              {
                "name": "pbi_set_measure",
                "title": "寫量值",
                "description": "新增或覆寫一個量值，沒給的屬性維持原值。回應附上引擎的檢查結果與覆寫前的公式。",
                "inputSchema": { "type": "object", "additionalProperties": false, "required": ["table", "name"], "properties": {
                  "table": { "type": "string", "description": "量值所在的表，完整名稱" },
                  "name": { "type": "string" },
                  "expression": { "type": "string", "description": "DAX 公式，不含「名稱 =」。新增時必填" },
                  "format": { "type": "string", "description": "格式字串，例如 #,0 或 0.0%" },
                  "description": { "type": "string" },
                  "folder": { "type": "string", "description": "顯示資料夾" },
                  "hidden": { "type": "boolean" },
                  "file": { "type": "string", "description": "同時開了多個 Power BI 時指定：檔名片段或 Port" } } },
                "annotations": { "readOnlyHint": false, "destructiveHint": true, "idempotentHint": true, "openWorldHint": false }
              },
              {
                "name": "pbi_snapshot",
                "title": "留快照",
                "description": "把整個模型的定義存成一份快照，改壞了可以還原。大範圍修改之前先留。",
                "inputSchema": { "type": "object", "additionalProperties": false, "properties": {
                  "label": { "type": "string", "description": "檔名上的標籤" },
                  "file": { "type": "string", "description": "同時開了多個 Power BI 時指定：檔名片段或 Port" } } },
                "annotations": { "readOnlyHint": false, "destructiveHint": false, "openWorldHint": false }
              }
            ]
            """;

        static readonly Dictionary<string, JsonElement> Tools =
            JsonSerializer.Deserialize<JsonElement>(Definitions).EnumerateArray().ToDictionary(t => t.Text("name")!);

        public static bool Exists(string name) => Tools.ContainsKey(name);

        /// <summary>中途要結束、而且結果是錯誤時丟這個。</summary>
        sealed class Stop : Exception { public Stop(string text) : base(text) { } }

        public async Task<ToolReply> Call(string name, JsonElement args) {
            try {
                if (Problem(Tools[name], args) is string problem) throw new Stop("❌ " + problem);
                string? target = await Target(args.Text("file"));
                return name switch {
                    "pbi_overview"    => await Overview(target),
                    "pbi_map"         => await Map(target, args),
                    "pbi_query"       => await Query(target, args),
                    "pbi_set_measure" => await SetMeasure(target, args),
                    _                 => await Snapshot(target, args)
                };
            } catch (Stop ex) {
                return new ToolReply(ex.Message, true);
            } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) {
                return new ToolReply($"❌ 服務沒有回應：{ex.Message}\n先確認剛才的動作有沒有完成，不要直接重送。", true);
            }
        }

        static string? Problem(JsonElement tool, JsonElement args) {
            if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) return "arguments 要是一個物件";
            var schema = tool.Get("inputSchema");
            var known  = schema.Get("properties");
            if (args.ValueKind == JsonValueKind.Object)
                foreach (var p in args.EnumerateObject()) {
                    var type = known.Get(p.Name).Text("type");
                    if (type == null)
                        return $"沒有 {p.Name} 這個參數。可以用的是：{string.Join("、", known.EnumerateObject().Select(k => k.Name))}";
                    bool fits = p.Value.ValueKind == JsonValueKind.Null || type switch {
                        "string"  => p.Value.ValueKind == JsonValueKind.String,
                        "integer" => p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out _),
                        _         => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    };
                    if (!fits) return $"{p.Name} 的型別要是 {type}";
                }
            var missing = schema.Items("required").Select(r => r.GetString()!).Where(r => string.IsNullOrWhiteSpace(args.Text(r))).ToList();
            return missing.Count > 0 ? $"少了 {string.Join("、", missing)}" : null;
        }

        // ── 五個工具 ─────────────────────────────────────────────────────────────

        async Task<ToolReply> Overview(string? target) {
            var all = (await Get("/api/instances", null)).Items("instances");
            if (all.Count == 0) throw new Stop("❌ 服務就緒，但沒有偵測到開著檔案的 Power BI Desktop。請使用者先開啟 .pbix 或 .pbip。");
            if (target == null && all.Count > 1)
                throw new Stop($"⚠️ 有 {all.Count} 個 Power BI 開著。問使用者要用哪一個，再用 file 指定：\n{McpText.Instances(all)}");
            var current = target == null ? all[0] : all.First(i => i.Int("port").ToString() == target);
            var style = await _api("/api/report-style", target, null);
            return new ToolReply(McpText.Overview(current, await Get("/api/schema", target), await Get("/api/validate", target),
                                                  await Get("/api/protection", target), style.Ok ? style.Json : default));
        }

        async Task<ToolReply> Map(string? target, JsonElement args) {
            var schema = await Get("/api/schema", target);
            string? table = args.Text("table"), measure = args.Text("measure");
            if (!string.IsNullOrWhiteSpace(measure)) return new ToolReply(McpText.Measures(schema, measure, table));
            var levels = await _api("/api/protection", target, null);
            return new ToolReply(McpText.Map(schema, await Get("/api/relationships", target), levels.Ok ? levels.Json : default, table));
        }

        async Task<ToolReply> Query(string? target, JsonElement args) {
            var body = new Dictionary<string, object> { ["Query"] = args.Text("dax")! };
            if (args.Get("max_rows").ValueKind == JsonValueKind.Number) body["MaxRows"] = args.Int("max_rows");
            if (args.True("ask_user")) body["AskUser"] = true;
            return new ToolReply(McpText.Rows(await Post("/api/query", target, body)));
        }

        async Task<ToolReply> SetMeasure(string? target, JsonElement args) {
            string table = args.Text("table")!, name = args.Text("name")!;
            var body = new Dictionary<string, object> { ["TableName"] = table, ["MeasureName"] = name };
            foreach (var (from, to) in new[] { ("expression", "Expression"), ("format", "FormatString"), ("description", "Description"), ("folder", "DisplayFolder") })
                if (args.Text(from) is string value) body[to] = value;
            if (args.Get("hidden").ValueKind is JsonValueKind.True or JsonValueKind.False) body["IsHidden"] = args.True("hidden");

            // 覆寫之前先記下原本的公式：改錯了馬上改得回來，回報時也要附上
            string? before = (await Get("/api/schema", target)).Items("tables").Where(t => Same(t.Text("name"), table))
                .SelectMany(t => t.Items("measures")).FirstOrDefault(m => Same(m.Text("name"), name)).Text("expression");
            var written = await Post("/api/upsert-measure", target, body);

            var text = new List<string> { "✅ " + written.Text("message") };
            if (before != null && args.Text("expression") is string now && McpText.Formula(before) != McpText.Formula(now))
                text.Add("覆寫前的公式（回報時附上）：\n" + McpText.Formula(before));

            // 寫入回「成功」只代表引擎收下了，公式可以是壞的
            var check = await _api("/api/validate", target, null);
            var broken = check.Json.Get("findings").Items("brokenObjects");
            var mine = broken.FirstOrDefault(b => Same(b.Text("object"), $"'{table}'[{name}]"));
            bool bad = mine.ValueKind == JsonValueKind.Object;
            text.Add(!check.Ok ? "⚠️ 寫進去了，但沒辦法檢查公式：" + Explain(check)
                   : bad       ? "⛔ 寫進去了，但公式有錯：" + mine.Text("error")
                               : "引擎檢查：這個公式沒有錯誤");
            if (broken.Count > (bad ? 1 : 0)) text.Add($"模型裡另外有 {broken.Count - (bad ? 1 : 0)} 個壞掉的公式，用 pbi_overview 看是哪些");
            if (!bad) text.Add("還沒存檔，數字也還沒驗算：先用 pbi_query 換個寫法對照，再請使用者按 Ctrl+S");
            return new ToolReply(string.Join("\n", text), bad);
        }

        async Task<ToolReply> Snapshot(string? target, JsonElement args) {
            var saved = await Post("/api/snapshot", target, new Dictionary<string, object?> { ["Label"] = args.Text("label") });
            return new ToolReply($"✅ 快照已建立：{saved.Text("file")}（{saved.Int("tables")} 張表、{saved.Int("measures")} 個量值）");
        }

        // Power BI 的名稱不分大小寫
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ── 呼叫 /api ────────────────────────────────────────────────────────────

        Task<JsonElement> Get(string path, string? target) => Post(path, target, null);

        async Task<JsonElement> Post(string path, string? target, object? body) {
            var reply = await _api(path, target, body);
            return reply.Ok ? reply.Json : throw new Stop(Explain(reply));
        }

        /// <summary>檔名片段換成 Port。沒給就交給服務決定：只開一個時直接用，開了多個時服務會拒絕並列出來。</summary>
        async Task<string?> Target(string? file) {
            if (string.IsNullOrWhiteSpace(file)) return null;
            var all  = (await Get("/api/instances", null)).Items("instances");
            var hits = all.Where(i => i.Int("port").ToString() == file.Trim()).ToList();
            if (hits.Count == 0)
                hits = all.Where(i => new[] { "fileName", "filePath", "windowTitle" }
                    .Any(k => i.Text(k)?.Contains(file.Trim(), StringComparison.OrdinalIgnoreCase) == true)).ToList();
            if (hits.Count == 1) return hits[0].Int("port").ToString();
            throw new Stop(all.Count == 0 ? "❌ 沒有偵測到開著檔案的 Power BI Desktop。請使用者先開啟 .pbix 或 .pbip。"
                : hits.Count == 0 ? $"❌ 沒有符合「{file}」的檔案。目前開著：\n{McpText.Instances(all)}"
                : $"❌ 「{file}」符合 {hits.Count} 個檔案，file 改給 Port：\n{McpText.Instances(hits)}");
        }

        /// <summary>服務的訊息裡會出現、而這裡有對應工具的名稱。</summary>
        static readonly (string Name, string Tool)[] SameThing = {
            ("Get-PbiProtection", "pbi_map"), ("Invoke-Dax", "pbi_query"), ("/api/schema", "pbi_map"), ("/api/validate", "pbi_overview")
        };

        /// <summary>把 /api 的錯誤講成 AI 看得懂的話。原文裡教的是 PowerShell 的用法，換成這裡的參數。</summary>
        static string Explain(ApiReply reply) {
            var json = reply.Json;
            string text;
            if (json.ValueKind == JsonValueKind.String) text = json.GetString()!;
            else if (json.ValueKind == JsonValueKind.Object) {
                var parts = new[] { "error", "reason", "hint", "detail" }.Select(k => json.Text(k)).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                if (json.True("canAskUser")) parts.Add("真的需要這個值時：先在對話裡說明要看什麼、為什麼，再加 ask_user=true 重送同一句，由使用者決定。");
                else if (json.Text("verdict") == "BLOCKED-SETTINGS") parts.Add("請使用者到儀表板的「資料保護」分頁處理。");
                text = parts.Count > 0 ? string.Join("\n", parts) : reply.Body;
            } else text = reply.Body;
            text = Regex.Replace(text, @"\n\s*PowerShell 用法：[^\n]*", "").Replace("（X-PBI-Target 標頭）", "（用 file 參數）");
            foreach (var (name, tool) in SameThing) text = text.Replace(name, tool);
            return string.IsNullOrWhiteSpace(text) ? $"❌ 服務回了 {reply.Status}，沒有說明" : text;
        }
    }
}
