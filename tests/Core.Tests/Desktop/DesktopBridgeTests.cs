using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// Desktop Bridge 的用戶端。對面是測試裡的假管道，不需要 Power BI。
/// 最重要的一條：有未存檔的變更時不重新載入，因為重新載入會用磁碟上的內容蓋掉記憶體裡的。
/// </summary>
public class DesktopBridgeTests {

    const string Saved   = "\"result\":{\"currentFilePath\":\"C:\\\\work\\\\Sample.pbip\",\"hasUnsavedChanges\":false}";
    const string Unsaved = "\"result\":{\"currentFilePath\":\"C:\\\\work\\\\Sample.pbip\",\"hasUnsavedChanges\":true}";

    [Fact]
    public async Task State_says_which_file_is_open_and_whether_it_has_unsaved_changes() {
        await using var bridge = new FakeBridge((_, _) => Unsaved);
        var state = await DesktopBridge.GetStateAsync(bridge.Pipe);
        Assert.Equal(@"C:\work\Sample.pbip", state.FilePath);
        Assert.True(state.HasUnsavedChanges);
    }

    [Fact]
    public async Task Each_request_carries_the_params_object_the_bridge_requires() {
        await using var bridge = new FakeBridge((_, _) => Saved);
        await DesktopBridge.GetStateAsync(bridge.Pipe);
        var call = Assert.Single(bridge.Calls);
        Assert.Equal(DesktopBridge.StateMethod, call.Method);
        Assert.Equal(JsonValueKind.Object, call.Params.GetProperty("args").ValueKind);     // 不帶 params 會被 Desktop 拒絕
        Assert.False(string.IsNullOrEmpty(call.Params.GetProperty("client").GetString()));
    }

    [Fact]
    public async Task Reload_is_refused_while_power_bi_has_unsaved_changes() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Unsaved : "\"result\":{\"success\":true}");
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.ReloadFromDiskAsync(bridge.Pipe, reloadModel: false));
        Assert.Equal(409, ex.StatusCode);
        Assert.DoesNotContain(bridge.Calls, c => c.Method == DesktopBridge.ReloadMethod);  // 連送都不能送
    }

    [Fact]
    public async Task A_state_reply_without_the_unsaved_flag_is_not_read_as_saved() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod
            ? "\"result\":{\"currentFilePath\":null}" : "\"result\":{\"success\":true}");
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.ReloadFromDiskAsync(bridge.Pipe, reloadModel: false));
        Assert.Equal(502, ex.StatusCode);
        Assert.DoesNotContain(bridge.Calls, c => c.Method == DesktopBridge.ReloadMethod);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reload_passes_on_whether_to_reload_the_model(bool reloadModel) {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : "\"result\":{\"success\":true}");
        await DesktopBridge.ReloadFromDiskAsync(bridge.Pipe, reloadModel);
        var reload = Assert.Single(bridge.Calls, c => c.Method == DesktopBridge.ReloadMethod);
        Assert.Equal(reloadModel, reload.Params.GetProperty("args").GetProperty("reloadModelDefinition").GetBoolean());
    }

    [Fact]
    public async Task A_reload_that_reports_no_success_is_an_error() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : "\"result\":{\"success\":false}");
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.ReloadFromDiskAsync(bridge.Pipe, reloadModel: false));
        Assert.Equal(502, ex.StatusCode);
    }

    [Fact]
    public async Task Capture_returns_the_png_and_sends_the_region() {
        byte[] png = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        string reply = "\"result\":{\"payload\":\"" + Convert.ToBase64String(png) + "\",\"mimeType\":\"image/png\",\"encoding\":\"Base64\","
                     + "\"pageId\":\"p1\",\"pageDisplayName\":\"Overview\"}";
        await using var bridge = new FakeBridge((_, _) => reply);
        var shot = await DesktopBridge.CaptureAsync(bridge.Pipe, "p1", new DesktopBridge.Region(0, 100, 640, 200), scale: 1.0);
        Assert.Equal(png, shot.Png);
        Assert.Equal("Overview", shot.PageName);
        var args = Assert.Single(bridge.Calls).Params.GetProperty("args");
        Assert.Equal("p1", args.GetProperty("pageId").GetString());
        Assert.Equal(100, args.GetProperty("region").GetProperty("y").GetDouble());
        Assert.Equal(200, args.GetProperty("region").GetProperty("height").GetDouble());
    }

    // 2026-12-18 實測：只有 Power BI 目前顯示的那一頁截得到。回來的圖不是要的那一頁時，不能交出去
    [Theory]
    [InlineData("\"result\":{\"payload\":\"AAAA\",\"pageId\":\"p2\",\"pageDisplayName\":\"Detail\"}")]
    [InlineData("\"result\":{\"payload\":\"AAAA\"}")]
    public async Task A_capture_that_is_not_the_requested_page_is_not_handed_over(string reply) {
        await using var bridge = new FakeBridge((_, _) => reply);
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0));
        Assert.Equal(502, ex.StatusCode);
    }

    [Theory]
    [InlineData(0.2, 1.0)]
    [InlineData(2.0, 2.0)]
    [InlineData(9.0, 3.0)]
    public async Task Scale_is_kept_inside_the_range_the_bridge_accepts(double asked, double sent) {
        await using var bridge = new FakeBridge((_, _) => "\"result\":{\"payload\":\"AAAA\",\"pageId\":\"p1\"}");
        await DesktopBridge.CaptureAsync(bridge.Pipe, "p1", region: null, scale: asked);
        var args = Assert.Single(bridge.Calls).Params.GetProperty("args");
        Assert.Equal(sent, args.GetProperty("scale").GetDouble());
        Assert.False(args.TryGetProperty("region", out _));                               // 沒指定就是整頁
    }

    // ── P-032：重新載入之後畫面要幾秒才畫完 ─────────────────────────────

    static string Shot(int bytes) => "\"result\":{\"payload\":\"" + Convert.ToBase64String(new byte[bytes]) + "\",\"pageId\":\"p1\"}";
    const string NotReady = "\"error\":{\"code\":-32603,\"message\":\"Report canvas capture metadata is not ready. Clip=40,728\"}";
    const string Reloaded = "\"result\":{\"success\":true}";
    static string NewKey() => "k-" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task A_capture_is_retried_while_the_canvas_is_not_ready() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => ++n <= 2 ? NotReady : Shot(10));
        var shot = await DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0, readyWaitMs: 5_000, retryMs: 5);
        Assert.Equal(10, shot.Png.Length);
        Assert.Equal(3, bridge.Calls.Count);
    }

    [Fact]
    public async Task A_canvas_that_never_gets_ready_is_an_error_that_says_to_wait() {
        await using var bridge = new FakeBridge((_, _) => NotReady);
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0, readyWaitMs: 60, retryMs: 5));
        Assert.Equal(504, ex.StatusCode);
        Assert.Contains("再截一次", ex.Message);
    }

    // ── P-036、P-038：畫完了沒有，看這一張和上一張是不是完全相同 ─────────────
    // 實測：畫完的畫面每一張的位元組都相同；還在畫的時候每一張都不同，包括大小已經不變、只剩一個視覺還在轉圈的那幾秒

    static string Frame(int bytes, int mark) {
        var png = new byte[bytes];
        png[0] = (byte)mark;
        return "\"result\":{\"payload\":\"" + Convert.ToBase64String(png) + "\",\"pageId\":\"p1\"}";
    }
    static bool HasRegion(JsonElement p) => p.GetProperty("args").TryGetProperty("region", out _);

    [Fact]
    public async Task Two_identical_frames_in_a_row_are_a_finished_page() {
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, 1));
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, pauseMs: 2);
        Assert.True(r.Settled);
        Assert.Equal(2, bridge.Calls.Count);
        Assert.Equal(2, r.Frames);
    }

    [Fact]
    public async Task Frames_of_the_same_size_that_still_differ_are_not_a_finished_page() {
        int n = 0;                                   // 前六張大小一樣、內容不同，之後每一張都相同
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, Math.Min(++n, 7)));
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, pauseMs: 2);
        Assert.True(r.Settled);
        Assert.Equal(8, bridge.Calls.Count);         // 第 8 張和第 7 張相同
        Assert.Equal(7, r.Shot.Png[0]);
    }

    [Fact]
    public async Task A_picture_that_keeps_changing_is_handed_over_marked_as_not_settled() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, ++n % 250));
        // 時間上限要容得下兩張以上：機器忙的時候，經由管道的一張就可能超過 100 毫秒（P-046）
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, maxWaitMs: 1_000, pauseMs: 2);
        Assert.False(r.Settled);
        Assert.True(r.Frames > 1);
    }

    // 剛重新載入時畫面還沒開始變：從頭到尾沒變過的圖先不採信
    [Fact]
    public async Task Right_after_a_reload_a_picture_that_has_not_changed_yet_is_not_trusted() {
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, 1));
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, sinceLoadMs: 0, quietMs: 1_000, pauseMs: 2, readyMs: 0);
        Assert.True(r.Settled);
        Assert.True(r.WaitedMs >= 1_000, $"只等了 {r.WaitedMs} ms");
        Assert.True(bridge.Calls.Count > 2);
    }

    [Fact]
    public async Task Right_after_a_reload_a_picture_that_changed_and_then_stopped_is_trusted() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, Math.Min(++n, 2)));
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, sinceLoadMs: 0, quietMs: 60_000, pauseMs: 2, readyMs: 0);
        Assert.True(r.Settled);
        Assert.Equal(3, bridge.Calls.Count);         // 一張舊的，接著兩張相同
    }

    // 比的是要的那一塊：頁面別處有一個很慢的視覺時，不用陪它等（P-038）
    [Fact]
    public async Task Only_the_requested_area_is_compared() {
        await using var bridge = new FakeBridge((_, _) => Frame(50, 9));
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", new DesktopBridge.Region(0, 0, 100, 50), 1.0, pauseMs: 2);
        Assert.True(r.Settled);
        Assert.Equal(new[] { true, true }, bridge.Calls.Select(c => HasRegion(c.Params)).ToArray());
    }

    // 不是 Power BI 目前顯示的頁，實測每張 2.5 秒上下。再截一張來比對就超過上限，所以只截一張並標出來
    [Fact]
    public async Task When_another_frame_would_not_fit_the_one_in_hand_is_handed_over() {
        await using var bridge = new FakeBridge((_, _) => { Thread.Sleep(80); return Frame(1_000, 1); });
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, maxWaitMs: 100, pauseMs: 2);
        Assert.False(r.Settled);
        Assert.Equal(1, r.Frames);
        Assert.Single(bridge.Calls);
    }

    // P-039：不是目前顯示的頁每一張都不一樣，剛重新載入時上限是 20 秒，比下去只是白等。連續兩張都慢就不比了
    [Fact]
    public async Task Two_slow_frames_in_a_row_are_handed_over_without_comparing_further() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => { Thread.Sleep(500); return Frame(1_000, ++n); });
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, maxWaitMs: 10_000, pauseMs: 2, slowFrameMs: 400);
        Assert.False(r.Settled);
        Assert.True(r.Slow);
        Assert.Equal(2, r.Frames);
    }

    // P-040：剛重新載入時 Power BI 很忙，目前這一頁的第一張也慢，後面就快了。只看第一張會把還沒畫完的圖交出去
    [Fact]
    public async Task A_slow_first_frame_followed_by_fast_ones_is_still_compared() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => { if (++n == 1) Thread.Sleep(500); return Frame(1_000, n == 1 ? 1 : 2); });
        var r = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, maxWaitMs: 10_000, pauseMs: 2, slowFrameMs: 400);
        Assert.True(r.Settled);
        Assert.False(r.Slow);
        Assert.Equal(3, r.Frames);
    }

    // P-041：重新載入一回來就截，Power BI 還在換報表，要求會被丟掉、等到逾時。等它準備好再截第一張
    [Fact]
    public async Task The_first_frame_waits_until_power_bi_is_ready_after_a_reload() {
        await using var bridge = new FakeBridge((_, _) => Frame(1_000, 1));
        var soon  = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, sinceLoadMs: 50, quietMs: 0, pauseMs: 2, readyMs: 300);
        var later = await DesktopBridge.CaptureSettledAsync(bridge.Pipe, "p1", null, 1.0, sinceLoadMs: 5_000, quietMs: 0, pauseMs: 2, readyMs: 300);
        Assert.InRange(soon.WaitedMs, 240, 2_000);
        Assert.InRange(later.WaitedMs, 0, 200);
    }

    // 平常最多等 3 秒；剛重新載入時 Power BI 還在重畫，等到畫完。檔案改了沒有，決定要不要先健檢
    [Fact]
    public async Task The_wait_is_three_seconds_unless_the_report_was_just_reloaded() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : Reloaded);
        string key = NewKey();
        Assert.Equal(3_000, DesktopBridge.WaitBudgetMs(key));
        Assert.False(DesktopBridge.IsLoaded(key, "s1"));
        await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s1");
        Assert.Equal(20_000, DesktopBridge.WaitBudgetMs(key));
        Assert.True(DesktopBridge.IsLoaded(key, "s1"));
        Assert.False(DesktopBridge.IsLoaded(key, "s2"));                      // 檔案又改了
    }

    // ── P-042：經由這個工具寫進模型、還沒存檔時不重新載入 ──────────────────
    // Power BI 不一定把這種變更算成未存檔，重新載入卻會停在載入中。服務自己記，存檔確認過才放行
    [Fact]
    public async Task A_reload_is_refused_while_a_write_through_the_tool_is_not_saved() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : Reloaded);
        string key = NewKey();
        DesktopBridge.NoteWritten(key);
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s1"));
        Assert.Equal(409, ex.StatusCode);
        Assert.Contains("Save-PbiModel", ex.Message);
        Assert.Empty(bridge.Calls);                                           // 沒有去動 Power BI
        DesktopBridge.NoteSaved(key);
        Assert.True(await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s1"));
    }

    // ── P-037：Power BI 開著對話框時不接受任何操作 ─────────────────────────
    const string HostBusy = "\"error\":{\"data\":{\"reason\":\"HostNotReady\",\"message\":\"Host is not ready to accept operations\",\"retryable\":true,\"retryAfterMs\":2000},"
                          + "\"code\":-32502,\"message\":\"Host is not ready to accept operations\"}";

    [Fact]
    public async Task A_blocked_power_bi_is_not_reported_as_just_reloaded() {
        await using var bridge = new FakeBridge((_, _) => HostBusy);
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.GetStateAsync(bridge.Pipe));
        Assert.Equal(423, ex.StatusCode);
        Assert.Contains("對話框", ex.Message);
        Assert.DoesNotContain("重新載入", ex.Message);
    }

    [Fact]
    public async Task A_capture_waits_a_little_for_a_blocked_power_bi_and_then_says_why() {
        await using var bridge = new FakeBridge((_, _) => HostBusy);
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0, readyWaitMs: 1_000, retryMs: 5));
        Assert.Equal(423, ex.StatusCode);
        Assert.Contains("對話框", ex.Message);
        Assert.True(bridge.Calls.Count > 1);
    }

    [Fact]
    public async Task A_power_bi_that_was_only_briefly_blocked_is_captured() {
        int n = 0;
        await using var bridge = new FakeBridge((_, _) => ++n <= 2 ? HostBusy : Frame(10, 1));
        var shot = await DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0, readyWaitMs: 5_000, retryMs: 5);
        Assert.Equal(10, shot.Png.Length);
    }

    // 每次截圖都重新載入，畫面就每次都要重畫。磁碟上的報表沒變、也沒有未存檔的變更時，畫面就是磁碟上的那一份
    [Fact]
    public async Task The_report_is_not_reloaded_again_while_the_files_stay_the_same() {
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : Reloaded);
        string key = NewKey();
        Assert.True(await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "stamp-1"));
        Assert.False(await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "stamp-1"));
        Assert.True(await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "stamp-2"));      // 檔案變了
        Assert.Equal(2, bridge.Calls.Count(c => c.Method == DesktopBridge.ReloadMethod));
        Assert.True(DesktopBridge.MsSinceLoad(key) < 5_000);
        Assert.Equal(long.MaxValue, DesktopBridge.MsSinceLoad(NewKey()));
    }

    [Fact]
    public async Task Unsaved_changes_still_stop_a_capture_when_no_reload_is_needed() {
        bool unsaved = false;
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? (unsaved ? Unsaved : Saved) : Reloaded);
        string key = NewKey();
        await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s");
        unsaved = true;
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s"));
        Assert.Equal(409, ex.StatusCode);
    }

    [Fact]
    public async Task A_failed_reload_is_not_remembered_as_loaded() {
        bool fail = true;
        await using var bridge = new FakeBridge((method, _) => method == DesktopBridge.StateMethod ? Saved : fail ? "\"result\":{\"success\":false}" : Reloaded);
        string key = NewKey();
        await Assert.ThrowsAsync<OpException>(() => DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s"));
        fail = false;
        Assert.True(await DesktopBridge.EnsureLoadedAsync(bridge.Pipe, key, "s"));
    }

    // ── P-033：不在螢幕上的範圍是一張空白的圖 ───────────────────────────

    static byte[] Png(int width, int height, int totalBytes) {
        var b = new byte[totalBytes];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        for (int i = 0; i < 4; i++) { b[16 + i] = (byte)(width >> (24 - 8 * i)); b[20 + i] = (byte)(height >> (24 - 8 * i)); }
        return b;
    }

    [Theory]
    [InlineData(976, 299, 1_560, true)]       // 實測：不在螢幕上的範圍
    [InlineData(976, 229, 54_800, false)]     // 實測：畫面內的範圍
    [InlineData(40, 30, 300, false)]          // 很小的圖本來就小
    public void A_nearly_empty_image_is_flagged(int width, int height, int bytes, bool blank) {
        byte[] png = Png(width, height, bytes);
        Assert.Equal((width, height), DesktopBridge.PngSize(png));
        Assert.Equal(blank, DesktopBridge.LooksBlank(png));
    }

    [Fact]
    public void Something_that_is_not_a_png_is_not_called_blank() {
        Assert.Null(DesktopBridge.PngSize(new byte[] { 1, 2, 3 }));
        Assert.False(DesktopBridge.LooksBlank(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public async Task A_missing_pipe_says_the_bridge_is_not_available() {
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.GetStateAsync("pbi-test-nobody-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(503, ex.StatusCode);
        Assert.Contains("接受變更", ex.Message);                                           // 要講退路
    }

    [Fact]
    public async Task A_timeout_reply_tells_the_caller_not_to_resend() {
        await using var bridge = new FakeBridge((_, _) => "\"error\":{\"code\":-32504,\"message\":\"report.snapshot.capture exceeded timeout of 30s.\"}");
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.CaptureAsync(bridge.Pipe, "p1", null, 1.0));
        Assert.Equal(504, ex.StatusCode);
        Assert.Contains("不要連續重送", ex.Message);
    }

    [Fact]
    public async Task An_unknown_method_says_this_version_does_not_have_it() {
        await using var bridge = new FakeBridge((_, _) => "\"error\":{\"code\":-32601,\"message\":\"Method not found\"}");
        var ex = await Assert.ThrowsAsync<OpException>(() => DesktopBridge.GetStateAsync(bridge.Pipe));
        Assert.Equal(501, ex.StatusCode);
    }

    [Fact]
    public async Task A_reply_split_across_writes_is_read_whole() {
        await using var bridge = new FakeBridge((_, _) => Saved, splitWrites: true);
        var state = await DesktopBridge.GetStateAsync(bridge.Pipe);
        Assert.False(state.HasUnsavedChanges);
    }

    /// <summary>假的 Desktop Bridge：一次接一條連線，讀一個請求，照 reply 回一個回應。</summary>
    sealed class FakeBridge : IAsyncDisposable {
        public string Pipe { get; } = "pbi-test-" + Guid.NewGuid().ToString("N");
        public List<(string Method, JsonElement Params)> Calls { get; } = new();

        readonly Func<string, JsonElement, string> _reply;
        readonly bool _splitWrites;
        readonly CancellationTokenSource _stop = new();
        readonly Task _loop;

        public FakeBridge(Func<string, JsonElement, string> reply, bool splitWrites = false) {
            _reply = reply;
            _splitWrites = splitWrites;
            var first = NewServer();           // 建好才回傳，用戶端不用等
            _loop = Task.Run(() => ServeAsync(first));
        }

        NamedPipeServerStream NewServer() =>
            new(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        async Task ServeAsync(NamedPipeServerStream server) {
            try {
                while (true) {
                    await using (server) {
                        await server.WaitForConnectionAsync(_stop.Token);
                        using var request = JsonDocument.Parse(await ReadFrameAsync(server));
                        string method = request.RootElement.GetProperty("method").GetString()!;
                        var parameters = request.RootElement.GetProperty("params").Clone();
                        lock (Calls) Calls.Add((method, parameters));
                        byte[] body = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1," + _reply(method, parameters) + "}");
                        byte[] head = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
                        if (_splitWrites) {
                            await WriteAsync(server, head[..5]); await WriteAsync(server, head[5..]);
                            await WriteAsync(server, body[..(body.Length / 2)]); await WriteAsync(server, body[(body.Length / 2)..]);
                        } else {
                            await WriteAsync(server, head.Concat(body).ToArray());
                        }
                        server.WaitForPipeDrain();
                    }
                    server = NewServer();
                }
            } catch (OperationCanceledException) {
            } catch (IOException) {
            }
        }

        async Task WriteAsync(Stream s, byte[] bytes) {
            await s.WriteAsync(bytes, _stop.Token);
            await s.FlushAsync(_stop.Token);
            if (_splitWrites) await Task.Delay(20, _stop.Token);
        }

        async Task<byte[]> ReadFrameAsync(Stream s) {
            var head = new List<byte>();
            var one = new byte[1];
            while (!(head.Count >= 4 && head[^4] == 13 && head[^3] == 10 && head[^2] == 13 && head[^1] == 10)) {
                if (await s.ReadAsync(one, _stop.Token) == 0) throw new EndOfStreamException();
                head.Add(one[0]);
            }
            int length = int.Parse(Encoding.ASCII.GetString(head.ToArray()).Split(':')[1].Trim());
            var body = new byte[length];
            await s.ReadExactlyAsync(body, _stop.Token);
            return body;
        }

        public async ValueTask DisposeAsync() {
            _stop.Cancel();
            try { await _loop; } catch (Exception) { }
            _stop.Dispose();
        }
    }
}
