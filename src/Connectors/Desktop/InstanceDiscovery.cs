using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

        public static class InstanceDiscovery {

        // =====================================================================
        // 多實例探索
        //
        // 一台機器上可以同時開好幾個 Power BI Desktop，每一個都會生出自己的
        // msmdsrv 子行程、各自監聽不同的 Port。舊版直接取 msmdsrv[0]，開兩個檔
        // 就會隨機挑一個來改 —— 這裡改成完整列舉並要求明確指定目標。
        //
        // 配對方式：msmdsrv.ParentProcessId 就是它所屬的 PBIDesktop.ProcessId。
        // =====================================================================

        /// <summary>取得所有 LISTENING 的 127.0.0.1 連接埠，對應到擁有它的行程。</summary>
        static Dictionary<int, int> GetListeningPortsByPid() {
            var map = new Dictionary<int, int>();
            var psi = new ProcessStartInfo("netstat", "-ano") {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            using (var p = Process.Start(psi)!) {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                foreach (var line in output.Split('\n')) {
                    // 格式：  TCP    127.0.0.1:55820    0.0.0.0:0    LISTENING    24752
                    var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5 || parts[3] != "LISTENING") continue;
                    var m = Regex.Match(parts[1], @"^127\.0\.0\.1:(\d+)$");
                    if (!m.Success) continue;
                    if (!int.TryParse(parts[^1], out int pid)) continue;
                    if (!map.ContainsKey(pid)) map[pid] = int.Parse(m.Groups[1].Value);
                }
            }
            return map;
        }

        /// <summary>從 PBIDesktop 的命令列取出它開啟的檔案路徑。</summary>
        static string? ExtractOpenFile(string? commandLine) {
            if (string.IsNullOrWhiteSpace(commandLine)) return null;
            var m = Regex.Match(commandLine, @"""([^""]+\.(?:pbix|pbip))""", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(commandLine, @"(\S+\.(?:pbix|pbip))", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// 命令列上沒有檔案路徑時（先開 Power BI、再從裡面選檔案開啟，就會這樣），至少從視窗標題認出這份報表叫什麼。
        /// 標題只有名字、沒有路徑，所以不能拿來找檔案 —— 只用來顯示、選定目標，以及替逐欄保護設定取檔名。
        /// </summary>
        static string? TitleName(string? title) {
            if (string.IsNullOrWhiteSpace(title)) return null;
            string t = Regex.Replace(title, @"\s*[-–—]\s*Power BI Desktop\s*$", "", RegexOptions.IgnoreCase).Trim();
            return t.Length == 0 || t.Equals("Power BI Desktop", StringComparison.OrdinalIgnoreCase) ? null : t;
        }

        public static List<PbiInstance> DiscoverInstances() {
            var result = new List<PbiInstance>();

            // ① msmdsrv → 父行程
            var msmdToParent = new Dictionary<int, int>();
            using (var s = new System.Management.ManagementObjectSearcher(
                       "SELECT ProcessId, ParentProcessId FROM Win32_Process WHERE Name = 'msmdsrv.exe'")) {
                foreach (var o in s.Get())
                    msmdToParent[Convert.ToInt32(o["ProcessId"])] = Convert.ToInt32(o["ParentProcessId"]);
            }
            if (msmdToParent.Count == 0) return result;

            // ② PBIDesktop 命令列 → 開啟的檔案
            var pbiFiles = new Dictionary<int, string?>();
            using (var s = new System.Management.ManagementObjectSearcher(
                       "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'PBIDesktop.exe'")) {
                foreach (var o in s.Get())
                    pbiFiles[Convert.ToInt32(o["ProcessId"])] = ExtractOpenFile(o["CommandLine"]?.ToString());
            }

            // ③ 一次 netstat 建 pid → port
            var ports = GetListeningPortsByPid();

            foreach (var kv in msmdToParent) {
                if (!ports.TryGetValue(kv.Key, out int port)) continue;   // 還沒起完，跳過
                pbiFiles.TryGetValue(kv.Value, out string? file);

                string? title = null;
                try { title = Process.GetProcessById(kv.Value).MainWindowTitle; } catch { }

                result.Add(new PbiInstance(
                    Port        : port,
                    MsmdsrvPid  : kv.Key,
                    PbiPid      : kv.Value,
                    FilePath    : file,
                    FileName    : file != null ? Path.GetFileName(file) : TitleName(title),
                    WindowTitle : string.IsNullOrWhiteSpace(title) ? null : title,
                    Kind        : file == null ? "Unknown"
                                  : file.EndsWith(".pbip", StringComparison.OrdinalIgnoreCase) ? "PBIP" : "PBIX"));
            }
            return result.OrderBy(i => i.FileName ?? "~").ThenBy(i => i.Port).ToList();
        }

        static string FormatInstanceList(IEnumerable<PbiInstance> list) =>
            string.Join("\n", list.Select(i =>
                $"   · Port {i.Port}  {i.FileName ?? "(未開啟檔案)"}  [{i.Kind}]"));

        /// <summary>
        /// 決定這次請求要操作哪一個 Power BI 實例。
        ///   · X-PBI-Target 標頭：Port 數字，或檔名/路徑/視窗標題的片段（不分大小寫）
        ///   · 沒指定時：只有一個實例就直接用；有多個一律拒絕，不猜。
        /// 猜錯的代價是改到別的模型，所以寧可回錯誤也不要預設挑一個。
        /// </summary>
        public static PbiInstance Resolve(string? target) {
            var all = DiscoverInstances();
            if (all.Count == 0)
                throw new OpException("⚠️ 找不到正在執行的 Power BI 檔案。請先開啟一份 PBIX 或 PBIP。", 404);

            if (string.IsNullOrWhiteSpace(target)) {
                if (all.Count == 1) return all[0];
                throw new OpException(
                    $"❌ 目前有 {all.Count} 個 Power BI 實例在執行，請指定要操作哪一個（X-PBI-Target 標頭）：\n" +
                    FormatInstanceList(all) +
                    "\n   PowerShell 用法：Use-PbiInstance <檔名片段或 Port>");
            }

            if (int.TryParse(target, out int port)) {
                return all.FirstOrDefault(i => i.Port == port)
                       ?? throw new OpException($"❌ 找不到 Port {port} 的實例。目前有：\n{FormatInstanceList(all)}", 404);
            }

            var hits = all.Where(i =>
                (i.FilePath?.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0) ||
                (i.WindowTitle?.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

            if (hits.Count == 1) return hits[0];
            if (hits.Count == 0)
                throw new OpException($"❌ 沒有實例符合「{target}」。目前有：\n{FormatInstanceList(all)}", 404);
            throw new OpException(
                $"❌「{target}」同時符合 {hits.Count} 個實例，請改用 Port 精確指定：\n{FormatInstanceList(hits)}");
        }
        }
}
