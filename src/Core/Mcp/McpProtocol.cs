using System.Text.Json;
using System.Text.Json.Nodes;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 一次 POST 的回應。Body 是 null 代表沒有內容。
    /// 狀態碼先定、內容後等：查詢可能要等使用者按確認視窗，而客戶端 60 秒內沒看到回應開始就會放棄。
    /// </summary>
    public sealed record McpReply(int Status, Func<Task<JsonObject>>? Body);

    public sealed record McpHeaders(string? Version, string? Method, string? Name);

    /// <summary>
    /// MCP 的 Streamable HTTP，只做工具這一塊，沒有連線狀態，也不碰 HTTP 本身（所以可以離線測）。
    /// 2026-07-28 版取消了握手，每個請求自己帶版本；更早的客戶端仍然先送 initialize。兩種都收。
    /// </summary>
    public static class McpProtocol {
        public const string Current = "2026-07-28";
        static readonly string[] Older = { "2025-11-25", "2025-06-18" };

        const string MetaPrefix = "io.modelcontextprotocol/";
        const int ParseError = -32700, InvalidRequest = -32600, MethodNotFound = -32601, InvalidParams = -32602,
                  HeaderMismatch = -32020, UnsupportedVersion = -32022;

        public static McpReply Handle(string body, McpHeaders headers, McpTools tools) {
            JsonElement msg;
            try { msg = JsonSerializer.Deserialize<JsonElement>(body); }
            catch (JsonException) { return Error(400, default, ParseError, "內容不是有效的 JSON"); }

            var id = msg.Get("id");
            if (msg.Text("method") is not string method)
                // 客戶端對伺服器請求的回應。我們不會發請求，收下就好
                return msg.Get("result").ValueKind != JsonValueKind.Undefined || msg.Get("error").ValueKind != JsonValueKind.Undefined
                    ? new McpReply(202, null)
                    : Error(400, default, InvalidRequest, "一次只收一個 JSON-RPC 請求");
            if (id.ValueKind == JsonValueKind.Undefined) return new McpReply(202, null);      // 通知
            if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                return Error(400, default, InvalidRequest, "id 要是字串或數字");

            var args    = msg.Get("params");
            var meta    = args.Get("_meta");
            var version = meta.Text(MetaPrefix + "protocolVersion");
            bool older  = version == null && (method == "initialize" || headers.Version == null || Older.Contains(headers.Version));

            if (!older) {
                if (version == null && headers.Version == Current)
                    return Error(400, id, InvalidParams, $"_meta 少了 {MetaPrefix}protocolVersion");
                if (version != null && headers.Version != version)
                    return Error(400, id, HeaderMismatch, $"MCP-Protocol-Version 標頭（{headers.Version ?? "沒有"}）和內容（{version}）不一致");
                if (version != Current)
                    return Error(400, id, UnsupportedVersion, "Unsupported protocol version", new JsonObject {
                        ["supported"] = new JsonArray(new[] { Current }.Concat(Older).Select(v => (JsonNode)v).ToArray()),
                        ["requested"] = version ?? headers.Version });
                if (headers.Method != method)
                    return Error(400, id, HeaderMismatch, $"Mcp-Method 標頭（{headers.Method ?? "沒有"}）和內容（{method}）不一致");
                if (method == "tools/call" && headers.Name != args.Text("name"))
                    return Error(400, id, HeaderMismatch, $"Mcp-Name 標頭（{headers.Name ?? "沒有"}）和內容（{args.Text("name")}）不一致");
                if (meta.Get(MetaPrefix + "clientCapabilities").ValueKind != JsonValueKind.Object)
                    return Error(400, id, InvalidParams, $"_meta 少了 {MetaPrefix}clientCapabilities");
            }

            switch (method) {
                case "initialize" when older:
                    var asked = args.Text("protocolVersion");
                    return Result(id, older, new JsonObject {
                        ["protocolVersion"] = Older.Contains(asked) ? asked : Older[0],
                        ["capabilities"]    = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"]      = ServerInfo(),
                        ["instructions"]    = McpTools.Instructions });
                case "ping" when older:
                    return Result(id, older, new JsonObject());
                case "server/discover" when !older:
                    return Result(id, older, Cacheable(new JsonObject {
                        ["supportedVersions"] = new JsonArray(new[] { Current }.Concat(Older).Select(v => (JsonNode)v).ToArray()),
                        ["capabilities"]      = new JsonObject { ["tools"] = new JsonObject() },
                        ["instructions"]      = McpTools.Instructions }));
                case "tools/list":
                    var list = new JsonObject { ["tools"] = JsonNode.Parse(McpTools.Definitions) };
                    return Result(id, older, older ? list : Cacheable(list));
                case "tools/call":
                    if (args.Text("name") is not string name || !McpTools.Exists(name))
                        return Error(200, id, InvalidParams, $"Unknown tool: {args.Text("name")}");
                    return new McpReply(200, async () => {
                        var reply = await tools.Call(name, args.Get("arguments"));
                        return Envelope(id, "result", Shape(older, new JsonObject {
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.Text }),
                            ["isError"] = reply.IsError }));
                    });
                default:
                    return Error(older ? 200 : 404, id, MethodNotFound, $"Method not found: {method}");
            }
        }

        /// <summary>還沒讀到請求就要拒絕（來源或權杖不對）時用。</summary>
        public static JsonObject Refusal(string message) =>
            new() { ["jsonrpc"] = "2.0", ["error"] = new JsonObject { ["code"] = InvalidRequest, ["message"] = message } };

        static JsonObject ServerInfo() => new() { ["name"] = "pbi-ai-bridge", ["version"] = "0.1.0" };

        // 工具清單只有換版重啟才會變
        static JsonObject Cacheable(JsonObject result) {
            result["ttlMs"] = 3_600_000;
            result["cacheScope"] = "private";
            return result;
        }

        static JsonObject Shape(bool older, JsonObject result) {
            if (older) return result;
            result["resultType"] = "complete";
            result["_meta"] = new JsonObject { [MetaPrefix + "serverInfo"] = ServerInfo() };
            return result;
        }

        static McpReply Result(JsonElement id, bool older, JsonObject result) =>
            new(200, () => Task.FromResult(Envelope(id, "result", Shape(older, result))));

        static McpReply Error(int status, JsonElement id, int code, string message, JsonObject? data = null) {
            var error = new JsonObject { ["code"] = code, ["message"] = message };
            if (data != null) error["data"] = data;
            return new(status, () => Task.FromResult(Envelope(id, "error", error)));
        }

        static JsonObject Envelope(JsonElement id, string kind, JsonObject content) {
            var o = new JsonObject { ["jsonrpc"] = "2.0" };
            if (id.ValueKind != JsonValueKind.Undefined) o["id"] = JsonNode.Parse(id.GetRawText());
            o[kind] = content;
            return o;
        }
    }
}
