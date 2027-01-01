using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 給 AI 的標準入口（MCP）。收到工具呼叫之後，用服務自己的金鑰轉呼叫同一個服務的 /api ——
        /// 所以保護、確認視窗、自動快照和稽核和別的呼叫端走同一段程式，這裡沒有第二條路。
        /// 轉呼叫不帶瀏覽器的標頭，只有儀表板能做的事（關閉保護、暫停確認、關掉自動快照）從這裡做不到。
        /// </summary>
        static void MapMcp(WebApplication app, string apiKey, string token, string[] allowedOrigins) {
            var http = new HttpClient(new HttpClientHandler { UseProxy = false }) {
                BaseAddress = new Uri("http://localhost:5500"), Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.Add("X-API-Key", apiKey);

            var tools = new McpTools(async (path, target, body) => {
                using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
                if (body != null) request.Content = JsonContent.Create(body);
                if (target != null) request.Headers.Add("X-PBI-Target", target);
                using var response = await http.SendAsync(request);
                return new ApiReply((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            });
            var expected = Encoding.UTF8.GetBytes("Bearer " + token);

            // 只收 POST。GET 與 DELETE 由路由回 405，正是規格要的
            app.MapPost("/mcp", async (HttpContext ctx) => {
                var headers = ctx.Request.Headers;
                // 瀏覽器一定會帶 Origin：別的網站不能透過使用者的瀏覽器叫得動這裡
                if (headers.Origin.FirstOrDefault() is string origin && !allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ 拒絕來自 {OneLine(origin, 80)} 的 MCP 連線");
                    await Reply(ctx, 403, () => Task.FromResult(McpProtocol.Refusal("這個來源不能連線")));
                    return;
                }
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(headers.Authorization.ToString()), expected)) {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⚠️ MCP 連線沒有帶權杖，或權杖不對");
                    await Reply(ctx, 401, () => Task.FromResult(McpProtocol.Refusal("沒有帶連線權杖，或權杖不對。權杖由 tools/Get-McpHeaders.ps1 提供")));
                    return;
                }
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                var reply = McpProtocol.Handle(await reader.ReadToEndAsync(), new McpHeaders(
                    headers["MCP-Protocol-Version"].FirstOrDefault(), headers["Mcp-Method"].FirstOrDefault(), headers["Mcp-Name"].FirstOrDefault()), tools);
                await Reply(ctx, reply.Status, reply.Body);
            });

            static async Task Reply(HttpContext ctx, int status, Func<Task<System.Text.Json.Nodes.JsonObject>>? body) {
                ctx.Response.StatusCode = status;
                if (body == null) return;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.StartAsync();
                await ctx.Response.Body.FlushAsync();       // 先讓客戶端知道收到了：工具可能要等使用者按確認視窗
                await ctx.Response.WriteAsync((await body()).ToJsonString(
                    new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
        }
    }
}
