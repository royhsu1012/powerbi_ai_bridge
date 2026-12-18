using System.Collections.Concurrent;
using System.Diagnostics;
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
        const int    NotReadyStatus = 425;
        /// <summary>Power BI 的主程式不接受操作：多半是它開著一個對話框（P-037）。</summary>
        public const int HostBusyStatus = 423;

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

        /// <summary>
        /// 擷取一頁（或其中一塊）的 PNG。scale 的範圍是 1.0 到 3.0。
        /// 剛重新載入的頭幾百毫秒 Power BI 會回「還沒準備好」，這裡自己等一下再試，最多等 readyWaitMs。
        /// 主程式不接受操作時也先等：剛開檔時是暫時的，開著對話框時等不到，等完照實回報。
        /// </summary>
        public static async Task<Snapshot> CaptureAsync(string pipe, string pageId, Region? region, double scale,
                                                        int readyWaitMs = 6_000, int retryMs = 400) {
            scale = Math.Clamp(scale, 1.0, 3.0);
            object args = region == null
                ? new { pageId, scale }
                : new { pageId, scale, region = new { x = region.X, y = region.Y, width = region.Width, height = region.Height } };
            var waited = Stopwatch.StartNew();
            JsonElement r;
            while (true) {
                try { r = await CallAsync(pipe, SnapshotMethod, args, 60_000); break; }
                catch (OpException ex) when (ex.StatusCode is NotReadyStatus or HostBusyStatus) {
                    if (waited.ElapsedMilliseconds >= readyWaitMs) {
                        if (ex.StatusCode == HostBusyStatus) throw;
                        throw new OpException("❌ Power BI 的報表畫面一直沒有準備好，沒有截圖。等幾秒再截一次。", 504);
                    }
                    await Task.Delay(retryMs);
                }
            }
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

        // ── 重新載入之後（P-032）──────────────────────────────────────────

        /// <summary>這個 Power BI 上一次由服務重新載入時，磁碟上的報表是什麼樣子，以及那是什麼時候。</summary>
        static readonly ConcurrentDictionary<string, (string Stamp, long At, bool Restless)> Loaded = new(StringComparer.OrdinalIgnoreCase);

        public static string LoadKey(PbiInstance inst) => $"{inst.PbiPid}|{inst.FilePath}";

        /// <summary>剛重新載入過：記下當時磁碟上的報表。stamp 要在重新載入之前算。</summary>
        public static void Remember(string key, string stamp) => Loaded[key] = (stamp, Environment.TickCount64, false);

        /// <summary>
        /// 上一次截圖等到上限畫面還在變（頁面上有動畫，或查詢真的很久）：下一次不用再等那麼久。
        /// 畫完一次或重新載入之後恢復。
        /// </summary>
        public static bool IsRestless(string key) => Loaded.TryGetValue(key, out var have) && have.Restless;

        public static void SetRestless(string key, bool restless) {
            if (Loaded.TryGetValue(key, out var have) && have.Restless != restless) Loaded[key] = (have.Stamp, have.At, restless);
        }

        /// <summary>距離上一次重新載入多久。沒有紀錄回 long.MaxValue。</summary>
        public static long MsSinceLoad(string key) =>
            Loaded.TryGetValue(key, out var have) ? Environment.TickCount64 - have.At : long.MaxValue;

        /// <summary>
        /// 讓畫面上的報表等於磁碟上的那一份，回傳這次有沒有真的重新載入。
        /// 磁碟上的報表和上一次載入時一樣、Power BI 也沒有未存檔的變更：畫面已經是那一份，不用再載入。
        /// 每次都載入的話，畫面每次都要幾秒才畫完，截到的是空白或半透明的圖。
        /// </summary>
        public static async Task<bool> EnsureLoadedAsync(string pipe, string key, string stamp) {
            if (Loaded.TryGetValue(key, out var have) && have.Stamp == stamp) {
                var state = await GetStateAsync(pipe);
                if (!state.HasUnsavedChanges) return false;
                throw new OpException("❌ Power BI 裡有還沒存檔的變更，畫面上的不是磁碟上的那一份，沒辦法檢查它用到哪些欄位。"
                                    + "先存檔，或請使用者決定要不要放棄那些變更。", 409);
            }
            Loaded.TryRemove(key, out _);
            await ReloadFromDiskAsync(pipe, reloadModel: false);
            Remember(key, stamp);
            return true;
        }

        /// <summary>同上，期間不讓查詢與寫入插進來。同步的，呼叫端要放在背景執行緒上跑。</summary>
        public static bool EnsureLoaded(PbiInstance inst, string stamp) {
            using var gate = ModelGate.EnterGate(inst.Port, write: true);
            return EnsureLoadedAsync(PipeName(inst.PbiPid), LoadKey(inst), stamp).GetAwaiter().GetResult();
        }

        public sealed record SettledShot(Snapshot Shot, bool Settled, int WaitedMs);

        /// <summary>
        /// 等畫面畫完才交出圖。每一次截圖都這樣確認，不只是剛重新載入的時候。
        /// 2026-12-18 實測（P-036）：畫完的畫面連續截幾張，位元組完全相同；還在畫的時候每一張都不同，
        /// 包括大小已經不變、只剩一個視覺還在轉圈的那幾秒。所以比整張圖一不一樣，不比大小，也不問引擎。
        /// 比的是整個報表區，不是要的那一塊：那一塊可能剛好沒有截到還在轉圈的地方。畫完之後才截要的那一塊。
        /// 連續三張相同才算畫完。剛重新載入時畫面可能還沒開始變，所以從頭到尾沒變過的圖要等載入滿 quietMs 才採信。
        /// 等到 maxWaitMs 還在變，就交出最後一張並標出來。
        /// </summary>
        /// <param name="sinceLoadMs">距離上一次重新載入多久。不知道就不給。</param>
        public static async Task<SettledShot> CaptureSettledAsync(string pipe, string pageId, Region? region, double scale,
                                                                 long sinceLoadMs = long.MaxValue, int maxWaitMs = 30_000,
                                                                 int quietMs = 5_000, int pauseMs = 200) {
            var clock = Stopwatch.StartNew();
            byte[]? last = null;
            int same = 0, frames = 0;
            bool changed = false;
            while (true) {
                var view = await CaptureAsync(pipe, pageId, null, scale);
                frames++;
                if (last != null) {
                    if (view.Png.AsSpan().SequenceEqual(last)) same++;
                    else { same = 0; changed = true; }
                }
                last = view.Png;
                bool trusted = changed || sinceLoadMs >= quietMs - clock.ElapsedMilliseconds;
                bool settled = same >= 2 && trusted;
                if (settled || clock.ElapsedMilliseconds >= maxWaitMs) {
                    var shot = region == null ? view : await CaptureAsync(pipe, pageId, region, scale);
                    return new SettledShot(shot, settled, (int)clock.ElapsedMilliseconds);
                }
                // 兩種間隔輪流用：轉圈的動畫不會每一次都剛好轉回同一格
                await Task.Delay(frames % 2 == 0 ? pauseMs : pauseMs + 150);
            }
        }

        /// <summary>PNG 的寬與高（像素）。不是 PNG 回 null。</summary>
        public static (int Width, int Height)? PngSize(byte[] png) {
            if (png.Length < 24 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47) return null;
            int w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            return w > 0 && h > 0 ? (w, h) : null;
        }

        /// <summary>
        /// 圖幾乎是空白的：整張同一個顏色的 PNG 壓得非常小（P-033）。
        /// 2026-12-18 實測，不在螢幕上的範圍是 976×299、1.5 KB 的白圖；有內容的同樣大小是幾十 KB。
        /// </summary>
        public static bool LooksBlank(byte[] png) =>
            PngSize(png) is (int w, int h) && png.Length * 150L < (long)w * h;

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
            // 開著對話框（錯誤訊息、登入、安裝外掛）時整個主程式不接受操作，等也沒有用（P-037）。
            // 它的訊息裡也有 not ready，要先判斷
            string reason = err.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? Str(data, "reason") ?? "" : "";
            if (reason.Equals("HostNotReady", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Host is not ready", StringComparison.OrdinalIgnoreCase))
                return new OpException("❌ Power BI 現在不接受操作。多半是它開著一個對話框（錯誤訊息、登入、安裝外掛），"
                                     + "請使用者到 Power BI 關掉它再試；剛開檔的話等幾秒。不要連續重送。", HostBusyStatus);
            // 剛重新載入的頭幾百毫秒：Report canvas capture metadata is not ready
            if (message.Contains("not ready", StringComparison.OrdinalIgnoreCase))
                return new OpException("❌ Power BI 的報表畫面還沒準備好（通常是剛重新載入）。", NotReadyStatus);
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
