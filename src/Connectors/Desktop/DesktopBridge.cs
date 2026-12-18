using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace PBIBridgeCSharp {

    /// <summary>
    /// Power BI Desktop 內建的 Desktop Bridge：本機具名管道、JSON-RPC 2.0、用 Content-Length 分隔訊息。
    /// 用它知道開著的檔案有沒有未存檔的變更、從磁碟重新載入、擷取報表頁面。
    /// 微軟文件沒寫清楚的地方以 2026-12-18 的實測為準，見 docs/decisions/desktop-reload-and-screenshot.md。
    /// 這裡不裝微軟的命令列工具，也不操控畫面。
    /// </summary>
    public static class DesktopBridge {

        public const string StateMethod    = "application.state.get/v1";
        public const string ReloadMethod   = "file.reload/v1";
        public const string SnapshotMethod = "report.snapshot.capture/v2";    // v2 才能只截頁面的一塊

        const string ClientName   = "pbi-ai-bridge";
        const int    ConnectMs    = 2_000;
        const int    MaxFrameBytes = 64 * 1024 * 1024;

        public const string NotAvailable =
            "❌ 連不上這個 Power BI Desktop 的 Desktop Bridge。可能是版本太舊（要 2026 年 6 月以後）、"
          + "選項被關掉（「選項」→「安全性」→ Desktop Bridge），或公司用原則停用了。"
          + "改用原本的做法：請使用者在 Power BI 按「接受變更」，要看畫面時請他截圖。";

        public sealed record State(string? FilePath, bool HasUnsavedChanges);
        /// <summary>頁面上的一塊，單位是 PBIR 的頁面座標（和 visual.json 的 position 相同）。</summary>
        public sealed record Region(double X, double Y, double Width, double Height);
        public sealed record Snapshot(byte[] Png, string? PageId, string? PageName);

        public static string PipeName(int pbiPid) => $"pbi-desktop-bridge-{pbiPid}";

        public static async Task<State> GetStateAsync(string pipe) {
            var r = await CallAsync(pipe, StateMethod, new { }, 15_000);
            // 讀不到「有沒有未存檔的變更」就不能當成沒有：重新載入會把沒存的東西蓋掉
            if (!r.TryGetProperty("hasUnsavedChanges", out var unsaved)
                || unsaved.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new OpException("❌ Power BI 回報的狀態裡沒有「是否有未存檔的變更」，沒辦法判斷能不能重新載入。", 502);
            return new State(Str(r, "currentFilePath"), unsaved.GetBoolean());
        }

        /// <summary>
        /// 從磁碟重新載入開著的專案。有未存檔的變更時拒絕：重新載入會用磁碟上的內容取代記憶體裡的。
        /// reloadModel 是 false 時只載入報表，模型不動。
        /// </summary>
        public static async Task<State> ReloadFromDiskAsync(string pipe, bool reloadModel) {
            var before = await GetStateAsync(pipe);
            if (before.HasUnsavedChanges)
                throw new OpException("❌ 沒有重新載入：Power BI 裡有還沒存檔的變更，重新載入會用磁碟上的內容蓋掉它。"
                                    + "先存檔（Save-PbiModel，並確認要保留的內容都在磁碟上），或請使用者決定要不要放棄那些變更。", 409);
            var r = await CallAsync(pipe, ReloadMethod, new { reloadModelDefinition = reloadModel }, 180_000);
            if (!(r.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True))
                throw new OpException("❌ Power BI 回報重新載入沒有成功。請使用者看一下 Power BI 的畫面有沒有錯誤訊息。", 502);
            return before;
        }

        /// <summary>
        /// 重新載入這個實例。期間不讓查詢與寫入插進來：連模型一起載入時，模型的定義會整份換掉。
        /// 鎖不能跨 await，所以這個方法是同步的，呼叫端要放在背景執行緒上跑。
        /// </summary>
        public static State Reload(PbiInstance inst, bool reloadModel) {
            using var gate = ModelGate.EnterGate(inst.Port, write: true);
            return ReloadFromDiskAsync(PipeName(inst.PbiPid), reloadModel).GetAwaiter().GetResult();
        }

        /// <summary>擷取一頁（或其中一塊）的 PNG。scale 的範圍是 1.0 到 3.0。</summary>
        public static async Task<Snapshot> CaptureAsync(string pipe, string pageId, Region? region, double scale) {
            scale = Math.Clamp(scale, 1.0, 3.0);
            object args = region == null
                ? new { pageId, scale }
                : new { pageId, scale, region = new { x = region.X, y = region.Y, width = region.Width, height = region.Height } };
            var r = await CallAsync(pipe, SnapshotMethod, args, 60_000);
            string? payload = Str(r, "payload");
            if (string.IsNullOrEmpty(payload)) throw new OpException("❌ Power BI 沒有回傳圖。", 502);
            // 只有 Power BI 目前顯示的那一頁截得到。回來的不是要的那一頁，或沒說是哪一頁，就不交出去
            if (!string.Equals(Str(r, "pageId"), pageId, StringComparison.OrdinalIgnoreCase))
                throw new OpException("❌ Power BI 回傳的不是要的那一頁，圖沒有交出去。請使用者在 Power BI 點一下那一頁再試。", 502);
            byte[] png;
            try { png = Convert.FromBase64String(payload); }
            catch (FormatException) { throw new OpException("❌ Power BI 回傳的圖解不開。", 502); }
            return new Snapshot(png, Str(r, "pageId"), Str(r, "pageDisplayName"));
        }

        /// <summary>送一個請求、讀一個回應。一次連線只做一件事，Desktop 那邊同一時間也只跑一個操作。</summary>
        public static async Task<JsonElement> CallAsync(string pipe, string method, object args, int timeoutMs) {
            using var cts = new CancellationTokenSource(timeoutMs);
            try {
                await using var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await stream.ConnectAsync(ConnectMs, cts.Token); }
                catch (TimeoutException) { throw new OpException(NotAvailable, 503); }
                catch (IOException)      { throw new OpException(NotAvailable, 503); }

                // 每個方法都要帶 params 物件，方法自己的參數放在 args 裡。不帶會回 -32602
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(
                    new { jsonrpc = "2.0", id = 1, method, @params = new { client = ClientName, args } });
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), cts.Token);
                await stream.WriteAsync(body, cts.Token);
                await stream.FlushAsync(cts.Token);

                using var doc = JsonDocument.Parse(await ReadFrameAsync(stream, cts.Token));
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                    throw ToException(method, err);
                if (!root.TryGetProperty("result", out var result))
                    throw new OpException($"❌ Power BI 的回應看不懂（{method}）。", 502);
                return result.Clone();
            } catch (OperationCanceledException) {
                throw new OpException($"❌ Power BI 在 {timeoutMs / 1000} 秒內沒有回應（{method}）。", 504);
            } catch (JsonException) {
                throw new OpException($"❌ Power BI 的回應不是合法的 JSON（{method}）。", 502);
            } catch (IOException) {
                throw new OpException($"❌ Power BI 中途關閉了連線（{method}）。", 502);
            }
        }

        static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken ct) {
            // 標頭一次讀一個位元組，讀到空行為止：多讀會吃到內容
            var head = new List<byte>(64);
            var one  = new byte[1];
            while (true) {
                if (await stream.ReadAsync(one, ct) == 0) throw new EndOfStreamException();
                head.Add(one[0]);
                int n = head.Count;
                if (n >= 4 && head[n - 4] == 13 && head[n - 3] == 10 && head[n - 2] == 13 && head[n - 1] == 10) break;
                if (n > 4096) throw new JsonException();
            }
            int length = -1;
            foreach (var line in Encoding.ASCII.GetString(head.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)) {
                int colon = line.IndexOf(':');
                if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    _ = int.TryParse(line[(colon + 1)..].Trim(), out length);
            }
            if (length < 0 || length > MaxFrameBytes) throw new JsonException();
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, ct);
            return body;
        }

        static OpException ToException(string method, JsonElement err) {
            int    code    = err.TryGetProperty("code", out var c) && c.TryGetInt32(out int v) ? v : 0;
            string message = Str(err, "message") ?? "";
            if (message.Length > 300) message = message[..300] + "…";
            return code switch {
                -32601 => new OpException($"❌ 這一版 Power BI Desktop 沒有這個功能（{method}）。請使用者更新 Power BI Desktop，或改用原本的做法。", 501),
                // 2026-12-18 實測：不是目前顯示的那一頁，截圖會等到逾時
                -32504 => new OpException($"❌ Power BI 做到一半逾時（{method}）。截圖時多半是那一頁還沒顯示過："
                                        + "請使用者在 Power BI 點一下那一頁再試。不要連續重送。", 504),
                _      => new OpException($"❌ Power BI 拒絕了這個要求（{method}，代碼 {code}）：{message}", 502)
            };
        }

        static string? Str(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;
    }
}
