using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PBIBridgeCSharp;
using Xunit;

namespace Core.Tests.Desktop;

/// <summary>
/// 實機探針：量執行中的 Power BI 怎麼反應，不用重啟服務。平常不跑（沒有設定環境變數就直接通過）。
/// 只記時間與指紋，不存圖、不看圖。改截圖的等待規則之前先跑這個，照量到的數字寫規則（P-036、P-038）。
///   PBI_LIVE_PROBE="行程編號|目前顯示的頁面 ID|另一頁的 ID|結果檔[|min 或 reload]"
///   dotnet test tests/Core.Tests --filter LiveProbe
/// 最後加 min：把視窗縮到最小再截，確認服務會自己還原。加 reload：只量重新載入之後馬上截的情況（會真的重新載入報表）。
/// </summary>
public class LiveProbe {
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    const int ShowMinNoActivate = 7;

    [Fact]
    public async Task Measure_the_running_power_bi() {
        string? spec = Environment.GetEnvironmentVariable("PBI_LIVE_PROBE");
        if (string.IsNullOrEmpty(spec)) return;
        string[] part = spec.Split('|');
        int pid = int.Parse(part[0]);
        string page = part[1], other = part[2], file = part[3];
        string pipe = DesktopBridge.PipeName(pid);
        var log = new StringBuilder();
        var ids = new Dictionary<string, int>();

        // 直接截一張：花多久、是第幾種畫面
        async Task Raw(string title, string pageId, int n) {
            var seq = new List<string>();
            for (int i = 0; i < n; i++) {
                var sw = Stopwatch.StartNew();
                try {
                    var s = await DesktopBridge.CaptureAsync(pipe, pageId, null, 1.0, readyWaitMs: 0);
                    string h = Convert.ToHexString(SHA256.HashData(s.Png))[..8];
                    if (!ids.ContainsKey(h)) ids[h] = ids.Count + 1;
                    seq.Add($"#{ids[h]}/{sw.ElapsedMilliseconds}ms");
                } catch (OpException ex) { seq.Add($"ERR{ex.StatusCode}/{sw.ElapsedMilliseconds}ms"); }
                await Task.Delay(150);
            }
            log.AppendLine($"{title}: {string.Join("  ", seq)}");
        }

        // 產品實際走的路：還原、放到最上面、截到畫完、放回去
        async Task Product(string title, string pageId, DesktopBridge.Region? region = null, string? key = null) {
            var sw = Stopwatch.StartNew();
            bool? restored = await DesktopWindow.RestoreAsync(pid);
            var up = DesktopWindow.Raise(pid);
            try {
                if (up != null || restored == true) await Task.Delay(250);
                var r = key == null
                    ? await DesktopBridge.CaptureSettledAsync(pipe, pageId, region, 1.0)
                    : await DesktopBridge.CaptureSettledAsync(pipe, pageId, region, 1.0, sinceLoadMs: DesktopBridge.MsSinceLoad(key),
                                                              maxWaitMs: DesktopBridge.WaitBudgetMs(key));
                log.AppendLine($"{title}: {sw.ElapsedMilliseconds}ms settled={r.Settled} slow={r.Slow} frames={r.Frames} bytes={r.Shot.Png.Length} "
                             + $"blank={DesktopBridge.LooksBlank(r.Shot.Png)} restored={restored} raised={(up != null)}");
            } catch (OpException ex) { log.AppendLine($"{title}: ERR{ex.StatusCode} after {sw.ElapsedMilliseconds}ms {ex.Message[..Math.Min(40, ex.Message.Length)]}"); }
            finally { DesktopWindow.PutBack(up); }
        }

        string mode = part.Length > 4 ? part[4] : "";
        if (mode == "reload") {
            // 重新載入之後馬上截：目前這一頁第一張慢、後面快，要比到畫完；別頁每一張都慢，兩張就交（P-039、P-040）
            var top = new DesktopBridge.Region(0, 0, 1280, 300);
            foreach (var (id, gapMs) in new[] { (page, 0), (page, 1000), (other, 1000), (other, 0) }) {
                await DesktopBridge.EnsureLoadedAsync(pipe, "probe", Guid.NewGuid().ToString());
                await Task.Delay(gapMs);
                await Product($"{(id == page ? "page" : "other page")} {gapMs}ms after a reload", id, top, "probe");
            }
            await Product("page again", page, top, "probe");
            File.WriteAllText(file, log.ToString());
            return;
        }
        await Raw("as found", page, 4);
        await Product("page", page);
        await Product("page again", page);
        await Product("region on screen", page, new DesktopBridge.Region(0, 0, 1280, 300));
        await Product("region below the screen", page, new DesktopBridge.Region(0, 1500, 1280, 300));
        await Product("other page", other);
        await Product("other page again", other);
        await Product("other page, top region", other, new DesktopBridge.Region(0, 0, 1280, 300));
        await Product("other page, bottom region", other, new DesktopBridge.Region(0, 650, 1280, 300));
        await Product("page right after the other page", page);
        await Product("page again", page);
        if (mode == "min") {
            using (var p = Process.GetProcessById(pid)) ShowWindow(p.MainWindowHandle, ShowMinNoActivate);
            await Task.Delay(1500);
            await Product("page while minimized", page);
            await Product("page again", page);
        }
        File.WriteAllText(file, log.ToString());
    }
}
