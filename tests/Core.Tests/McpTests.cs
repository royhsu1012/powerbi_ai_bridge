using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>MCP 入口：協定的兩個版本、五個工具各自呼叫哪些 /api、排出來的文字。不需要 Power BI，也不開服務。</summary>
public class McpTests {

    // ── 假的 /api ───────────────────────────────────────────────────────────
    readonly Dictionary<string, (int Status, string Body)> _api = new() {
        ["/api/instances"] = (200, """{"instances":[{"port":53333,"fileName":"週報","filePath":"C:\\報表\\週報.pbix","kind":"PBIX"}]}"""),
        ["/api/schema"] = (200, """
            {"tables":[
              {"name":"客戶's","isHidden":false,"mQuery":"let 機密連線字串 = 1",
               "columns":[{"name":"客戶名稱","dataType":"String"},{"name":"a]b","dataType":"Int64"},{"name":"新欄位","dataType":"String"},{"name":"地區","dataType":"String"}],
               "measures":[{"name":"成長率","expression":"VAR t = 1\r\nRETURN\r\n    t + 2","formatString":"0.0%"},{"name":"客戶數","expression":"COUNTROWS(x)","formatString":""}]},
              {"name":"時間","isHidden":true,"columns":[{"name":"項目","dataType":"String"}],"measures":[],"calculationItems":[{"name":"YTD","expression":"機密運算式"}]},
              {"name":"日期","isHidden":false,"expression":"CALENDAR(機密日期, 1)","columns":[{"name":"Date","dataType":"DateTime"}],"measures":[]}]}
            """),
        ["/api/relationships"] = (200, """
            {"relationships":[
              {"fromTable":"訂單","fromColumn":"k","toTable":"客戶's","toColumn":"k","isActive":true,"cardinality":"Many -> One","crossFilterDirection":"OneDirection"},
              {"fromTable":"訂單","fromColumn":"d","toTable":"時間","toColumn":"d","isActive":false,"cardinality":"Many -> Many","crossFilterDirection":"BothDirections"},
              {"fromTable":"訂單","fromColumn":"出貨日","toTable":"LocalDateTable_1a2b","toColumn":"Date","isActive":true,"cardinality":"Many -> One","crossFilterDirection":"OneDirection"}]}
            """),
        ["/api/protection"] = (200, """
            {"enabled":true,"problem":null,"allOpen":false,"configured":false,"inheritedFrom":null,"stale":[],"tables":[
              {"name":"客戶's","columns":[{"name":"客戶名稱","level":"pseudonym"},{"name":"a]b","level":"aggregateOnly"},{"name":"地區","level":"countOnly"}]},
              {"name":"時間","columns":[{"name":"項目","level":"open"}]}]}
            """),
        ["/api/validate"] = (200, """
            {"totalRelationships":3,"findings":{"brokenObjects":[{"object":"'客戶's'[壞掉的]","kind":"Measure","error":"語法錯誤"}],
             "inactiveRelationships":[{"path":"x"}],"autoDateTableCount":0}}
            """),
        ["/api/report-style"] = (200, """{"mode":"default","style":null}"""),
        ["/api/upsert-measure"] = (200, """{"message":"量值 '客戶's'[成長率] 已覆蓋更新"}"""),
        ["/api/snapshot"] = (200, """{"file":"20260101_000000__a.json","path":"C:\\x","tables":3,"measures":2}"""),
        ["/api/query"] = (200, """
            {"columns":["客戶","[額]","日","備註"],"rowCount":2,"truncated":true,"pseudonymized":["客戶"],"approvedByUser":false,
             "rows":[{"客戶":"ID_3FA2B81C07","[額]":1234.5,"日":"2026-01-02T00:00:00","備註":"a\tb\nc"},{"客戶":null,"[額]":0,"日":"2026-01-02T08:30:00","備註":""}]}
            """)
    };
    readonly List<(string Path, string? Target, string? Body)> _calls = new();
    readonly McpTools _tools;

    public McpTests() => _tools = new McpTools((path, target, body) => {
        _calls.Add((path, target, body == null ? null : JsonSerializer.Serialize(body)));
        return Task.FromResult(new ApiReply(_api[path].Status, _api[path].Body));
    });

    Task<ToolReply> Call(string tool, string args = "{}") => _tools.Call(tool, JsonSerializer.Deserialize<JsonElement>(args));
    JsonElement Sent(string path) => JsonSerializer.Deserialize<JsonElement>(_calls.Last(c => c.Path == path).Body!);

    // ── 協定 ────────────────────────────────────────────────────────────────

    const string Meta = """
        "_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}
        """;

    async Task<(int Status, JsonNode? Body)> Send(string body, string? version = null, string? method = null, string? name = null) {
        var reply = McpProtocol.Handle(body, new McpHeaders(version, method, name), _tools);
        return (reply.Status, reply.Body == null ? null : await reply.Body());
    }

    [Fact]
    public async Task OlderClientShakesHandsThenListsAndCalls() {
        var (status, hello) = await Send("""{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}""");
        Assert.Equal(200, status);
        Assert.Equal("2025-06-18", (string)hello!["result"]!["protocolVersion"]!);
        Assert.Contains("pbi_overview", (string)hello["result"]!["instructions"]!);
        Assert.Equal((202, null), await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", "2025-06-18"));

        var (_, list) = await Send("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", "2025-06-18");
        Assert.Equal(5, list!["result"]!["tools"]!.AsArray().Count);
        Assert.Null(list["result"]!["resultType"]);

        var (_, call) = await Send("""{"jsonrpc":"2.0","id":"a","method":"tools/call","params":{"name":"pbi_snapshot","arguments":{"label":"a"}}}""", "2025-06-18");
        Assert.Equal("a", (string)call!["id"]!);
        Assert.False((bool)call["result"]!["isError"]!);
    }

    [Fact]
    public async Task OlderClientAskingForAnUnknownVersionGetsTheNewestOlderOne() {
        var (_, hello) = await Send("""{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""");
        Assert.Equal("2025-11-25", (string)hello!["result"]!["protocolVersion"]!);
    }

    [Fact]
    public async Task CurrentClientNeedsNoHandshake() {
        var (_, found) = await Send($$"""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{ {{Meta}} } }""", "2026-07-28", "server/discover");
        Assert.Equal("2026-07-28", (string)found!["result"]!["supportedVersions"]![0]!);
        var (_, list) = await Send($$"""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{ {{Meta}} } }""", "2026-07-28", "tools/list");
        foreach (var r in new[] { found["result"]!, list!["result"]! }) {
            Assert.Equal("complete", (string)r["resultType"]!);
            Assert.Equal("private", (string)r["cacheScope"]!);
            Assert.NotNull(r["ttlMs"]);
        }
        var (status, call) = await Send($$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"pbi_overview", {{Meta}} } }""", "2026-07-28", "tools/call", "pbi_overview");
        Assert.Equal(200, status);
        Assert.Equal("complete", (string)call!["result"]!["resultType"]!);
        Assert.StartsWith("📂 週報", (string)call["result"]!["content"]![0]!["text"]!);
    }

    [Theory]
    [InlineData("2026-07-28", "tools/list", null, 400, -32020)]              // Mcp-Method 和內容不同
    [InlineData("2026-07-28", "tools/call", "pbi_query", 400, -32020)]       // Mcp-Name 和內容不同
    [InlineData(null,         "tools/call", "pbi_overview", 400, -32020)]    // 沒帶版本標頭
    public async Task HeadersThatDisagreeWithTheBodyAreRefused(string? version, string method, string? name, int status, int code) {
        var (s, body) = await Send($$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"pbi_overview", {{Meta}} } }""", version, method, name);
        Assert.Equal((status, code), (s, (int)body!["error"]!["code"]!));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task AFutureVersionIsToldWhatWeSupport() {
        var (status, body) = await Send("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2099-01-01"}}}""", "2099-01-01", "tools/list");
        Assert.Equal(400, status);
        Assert.Equal(-32022, (int)body!["error"]!["code"]!);
        Assert.Equal("2026-07-28", (string)body["error"]!["data"]!["supported"]![0]!);
    }

    [Theory]
    [InlineData("不是 JSON", 400, -32700)]
    [InlineData("[]", 400, -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}""", 200, -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"沒有這個"}}""", 200, -32602)]
    public async Task BadRequestsGetAnErrorNotAnException(string body, int status, int code) {
        var (s, reply) = await Send(body);
        Assert.Equal((status, code), (s, (int)reply!["error"]!["code"]!));
    }

    // ── 工具 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MapMarksRestrictedColumnsAndHidesFormulasAndM() {
        var map = (await Call("pbi_map")).Text;
        Assert.Contains("'客戶''s' | 文字 [客戶名稱]~ [新欄位]? [地區]# | 整數 [a]]b]+ | 量值 [成長率] [客戶數]", map);
        Assert.Contains("'時間' [隱藏] | 文字 [項目] | 計算項目 [YTD]", map);
        Assert.Contains("'日期' [計算表] | 日期 [Date]?", map);
        Assert.Contains("'訂單'[k] → '客戶''s'[k]\n", map);
        Assert.Contains("'訂單'[d] → '時間'[d]（停用、雙向、Many -> Many）", map);
        Assert.Contains("'訂單' [出貨日]", map);
        Assert.DoesNotContain("LocalDateTable_", map);
        Assert.DoesNotContain("機密", map);
    }

    [Fact]
    public async Task MapTreatsUnreadableLevelsAsUnknown() {
        _api["/api/protection"] = (500, """{"detail":"x"}""");
        var map = (await Call("pbi_map", """{"table":"時*"}""")).Text;
        Assert.StartsWith("⚠️ 讀不到保護等級", map);
        Assert.Contains("[項目]?", map);
        Assert.DoesNotContain("客戶名稱", map);
    }

    [Fact]
    public async Task MapOfAHugeModelListsTablesOnly() {
        var tables = Enumerable.Range(1, 40).Select(t => new { name = "大表" + t, columns = Enumerable.Range(1, 30).Select(c => new { name = $"很長的欄位名稱_{t}_{c}", dataType = "String" }) });
        _api["/api/schema"] = (200, JsonSerializer.Serialize(new { tables }));
        var all = (await Call("pbi_map")).Text;
        Assert.Contains("'大表7'　欄位 30（受限 30）　量值 0", all);
        Assert.DoesNotContain("很長的欄位名稱_7_1", all);
        Assert.Contains("很長的欄位名稱_7_1", (await Call("pbi_map", """{"table":"大表7"}""")).Text);
    }

    [Fact]
    public async Task MapWithAMeasureReadsTheWholeFormula() =>
        Assert.Equal("'客戶''s'\n── [成長率]　格式 0.0%\nVAR t = 1\nRETURN\n    t + 2", (await Call("pbi_map", """{"measure":"成長*"}""")).Text);

    [Fact]
    public async Task QueryPrintsEachNameOnceAndSaysWhatIsMissing() {
        var reply = await Call("pbi_query", """{"dax":"EVALUATE x"}""");
        Assert.Equal("⚠️ 只帶回前 2 列，後面還有，不要當成全部（總數用 COUNTROWS）\n這些欄位的值是代號，不是真名：客戶\n客戶\t[額]\t日\t備註\n"
                   + "ID_3FA2B81C07\t1234.5\t2026-01-02\ta\\tb\\nc\n\t0\t2026-01-02T08:30:00\t\"\"", reply.Text);
        // 沒要求的不能代為要求：列數上限與確認視窗都由服務決定
        Assert.False(Sent("/api/query").TryGetProperty("MaxRows", out _));
        Assert.False(Sent("/api/query").TryGetProperty("AskUser", out _));
    }

    [Fact]
    public async Task ABlockedQueryIsAnErrorWithTheWayForward() {
        _api["/api/query"] = (403, """{"error":"⛔ 已被攔截","reason":"讀到受限欄位","hint":"改成彙總","verdict":"BLOCKED","canAskUser":true,"howToOverride":"以 Invoke-Dax -AskUser 重送"}""");
        var reply = await Call("pbi_query", """{"dax":"EVALUATE x"}""");
        Assert.True(reply.IsError);
        Assert.Contains("讀到受限欄位", reply.Text);
        Assert.Contains("ask_user=true", reply.Text);
        Assert.DoesNotContain("Invoke-Dax", reply.Text);
        Assert.Single(_calls, c => c.Path == "/api/query");           // 不會自己重送
    }

    [Fact]
    public async Task SetMeasureSendsOnlyWhatWasGivenAndKeepsTheOldFormula() {
        var reply = await Call("pbi_set_measure", """{"table":"客戶's","name":"成長率","expression":"1"}""");
        Assert.False(reply.IsError);
        Assert.Contains("覆寫前的公式（回報時附上）：\nVAR t = 1\nRETURN\n    t + 2", reply.Text);
        Assert.Contains("這個公式沒有錯誤", reply.Text);
        Assert.Contains("另外有 1 個壞掉的公式", reply.Text);
        Assert.Equal(new[] { "TableName", "MeasureName", "Expression" }, Sent("/api/upsert-measure").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task SetMeasureReportsAFormulaTheEngineRejects() {
        var reply = await Call("pbi_set_measure", """{"table":"客戶's","name":"壞掉的","expression":"SUMM(1)"}""");
        Assert.True(reply.IsError);
        Assert.Contains("寫進去了，但公式有錯：語法錯誤", reply.Text);
    }

    [Fact]
    public async Task OverviewCoversFileHealthAndProtection() {
        var text = (await Call("pbi_overview")).Text;
        Assert.Contains(@"C:\報表\週報.pbix", text);
        Assert.Contains("模型：3 張表／6 個資料行／2 個量值／3 條關聯", text);
        Assert.Contains("1 個壞掉的公式：'客戶's'[壞掉的]", text);
        Assert.Contains("停用的關聯 1", text);
        Assert.Contains("開放 1／換成代號 1／只能計數 1／只能彙總 1", text);
        Assert.Contains("還沒設定過", text);
        Assert.Contains("   客戶's：4／2／3", text);
        Assert.DoesNotContain("機密", text);
    }

    // ── 開了多個檔案 ─────────────────────────────────────────────────────────

    const string Two = """{"instances":[{"port":1111,"fileName":"週報","filePath":"C:\\a\\週報.pbix","kind":"PBIX"},{"port":2222,"fileName":"月報","filePath":"C:\\b\\月報.pbip","kind":"PBIP"}]}""";

    [Fact]
    public async Task FileIsTurnedIntoThePort() {
        _api["/api/instances"] = (200, Two);
        await Call("pbi_query", """{"dax":"EVALUATE x","file":"月報"}""");
        Assert.Equal("2222", _calls.Last().Target);
        await Call("pbi_query", """{"dax":"EVALUATE x","file":"1111"}""");
        Assert.Equal("1111", _calls.Last().Target);
    }

    [Theory]
    [InlineData("pbi_overview", "{}", "問使用者")]
    [InlineData("pbi_snapshot", """{"file":"報"}""", "符合 2 個檔案")]
    [InlineData("pbi_snapshot", """{"file":"年報"}""", "沒有符合「年報」")]
    public async Task AnUnclearFileIsNeverGuessed(string tool, string args, string says) {
        _api["/api/instances"] = (200, Two);
        var reply = await Call(tool, args);
        Assert.True(reply.IsError);
        Assert.Contains(says, reply.Text);
        Assert.Contains("Port 2222", reply.Text);
        Assert.All(_calls, c => Assert.Equal("/api/instances", c.Path));
    }

    [Fact]
    public async Task TheServicesOwnRefusalIsRewordedForTheseTools() {
        _api["/api/snapshot"] = (400, JsonSerializer.Serialize("❌ 目前有 2 個 Power BI 實例在執行，請指定要操作哪一個（X-PBI-Target 標頭）：\n   Port 1111\n   PowerShell 用法：Use-PbiInstance <檔名片段或 Port>"));
        Assert.Equal("❌ 目前有 2 個 Power BI 實例在執行，請指定要操作哪一個（用 file 參數）：\n   Port 1111", (await Call("pbi_snapshot")).Text);
    }

    /// <summary>原文是服務真的會回的句子。AI 照著做會找不到那個指令，或改成自己送 HTTP（P-053）。</summary>
    [Theory]
    [InlineData("每個欄位目前的等級可以用 Get-PbiProtection 查。", "每個欄位目前的等級可以用 pbi_map 查。")]
    [InlineData("要看模型結構請用 /api/schema、/api/validate；", "要看模型結構請用 pbi_map、pbi_overview；")]
    public async Task HintsNameTheToolsTheClientHas(string hint, string says) {
        _api["/api/query"] = (403, JsonSerializer.Serialize(new { error = "⛔ 已被攔截", reason = "讀到受限欄位", hint }));
        var reply = await Call("pbi_query", """{"dax":"EVALUATE x"}""");
        Assert.True(reply.IsError);
        Assert.EndsWith(says, reply.Text);
    }

    [Theory]
    [InlineData("pbi_query", "{}", "少了 dax")]
    [InlineData("pbi_query", """{"dax":"EVALUATE x","rows":5}""", "沒有 rows 這個參數")]
    [InlineData("pbi_query", """{"dax":"EVALUATE x","max_rows":"5"}""", "max_rows 的型別要是 integer")]
    [InlineData("pbi_set_measure", """{"table":"t"}""", "少了 name")]
    public async Task WrongArgumentsNeverReachTheService(string tool, string args, string says) {
        var reply = await Call(tool, args);
        Assert.True(reply.IsError);
        Assert.Contains(says, reply.Text);
        Assert.Empty(_calls);
    }

    [Fact]
    public void InstructionsFitWhatClientsKeep() => Assert.True(McpTools.Instructions.Length < 1000);     // Claude Code 截在 4,096 字元
}
