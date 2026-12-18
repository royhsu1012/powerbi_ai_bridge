using System.Text;
using AdomdConnection = Microsoft.AnalysisServices.AdomdClient.AdomdConnection;
using static PBIBridgeCSharp.ModelGate;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 截圖之前的檢查。截圖會把畫面上的值原樣交給 AI，欄位等級管不到像素，遮蔽與代號都作用不到圖上。
    /// 規則：那一頁會把受限欄位的內容顯示出來，就要使用者在確認視窗同意。直接放上去的欄位必須是「開放」；
    /// 量值與計算資料行的定義照查詢的規則，只是計數或彙總的不用問。
    /// 判定沿用資料保護引擎：把每一個用到的欄位寫成一句只拿來掃描、不會執行的 DAX。
    /// </summary>
    public static class SnapshotGuard {

        /// <summary>
        /// Allowed：可以直接截。CanAsk：不能直接截，但可以請使用者單次同意。兩個都是 false：沒辦法檢查，同意也不放行。
        /// </summary>
        public sealed record Verdict(bool Allowed, bool CanAsk, string? Reason, List<string> Restricted);

        static string Ref(ReportPages.FieldRef f) => $"'{f.Table.Replace("'", "''")}'[{f.Name.Replace("]", "]]")}]";

        public static string ProbeQuery(IEnumerable<ReportPages.FieldRef> fields) {
            var parts = new List<string>();
            foreach (var f in fields.Where(f => f.Kind == "Column")) parts.Add(Ref(f));
            int n = 0;
            foreach (var f in fields.Where(f => f.Kind == "Measure")) parts.Add($"\"m{++n}\", {Ref(f)}");
            return "EVALUATE SUMMARIZECOLUMNS(" + string.Join(", ", parts) + ")";
        }

        /// <summary>
        /// 這些欄位裡，哪些會把受限的內容顯示在畫面上。純計算，不連線。一個一個判斷，有問題的不會躲在沒問題的後面。
        ///   直接放在視覺或篩選條件裡的欄位：自己的等級必須是「開放」。從檔案看不出畫面上是逐列還是彙總；
        ///     「換成代號」的欄位在查詢結果裡會換成代號，在圖上卻是真名。
        ///   量值與計算資料行、計算資料表的定義：照查詢的規則判斷（2026-12-18 使用者決定放寬）。
        ///     只是計數或彙總，畫面上的內容就是查詢本來查得到的，不算；會把受限欄位的值取出來的照舊列出來。
        ///     定義裡引用整張表（COUNTROWS(表)）不等於用到表裡的受限欄位。
        ///   這只會放寬：沒有提到任何受限欄位的，和以前一樣不列。
        /// incomplete：定義多到沒展開完，不能當成檢查過。
        /// </summary>
        public static List<string> Restricted(IReadOnlyCollection<ReportPages.FieldRef> fields, DataGuard.Derivations model,
                                              DataGuard.Policy policy, out bool incomplete) {
            incomplete = false;
            var list = new List<string>();
            // 階層對應到哪些欄位，這裡查不到。查不到的不能當成開放
            foreach (var h in fields.Where(f => f.Kind == "Hierarchy")) list.Add($"'{h.Table}'[{h.Name}]（階層，查不到等級）");

            foreach (var f in fields.Where(f => f.Kind != "Hierarchy")) {
                bool column  = f.Kind == "Column";
                var expanded = DataGuard.ExpandDerivations(column ? ProbeQuery(new[] { f }) : $"EVALUATE ROW(\"m\", {Ref(f)})", model);
                if (expanded.Incomplete) { incomplete = true; return list; }
                var scan     = DataGuard.ScanDax(expanded.Text, expanded.DefinitionsFrom, expanded.Boundaries);
                var mentions = DataGuard.RestrictedMentions(scan, policy, model);
                if (mentions.Count == 0) continue;
                bool shown = (column && policy.Resolve(f.Table, f.Name) != DataGuard.Level.Open)
                          || DataGuard.CheckQuery(scan, policy, model, out _, out _) != null;
                if (!shown) continue;       // 提到了受限欄位，但只是計數或彙總：查詢查得到的內容
                foreach (var x in mentions) if (!list.Contains(x)) list.Add(x);
            }
            return list;
        }

        public static Verdict Check(string? target, ReportPages.Usage usage,
                                    Func<IModelTarget, DataGuard.Derivations, QueryProtection> protection) {
            if (!DataGuard.Enabled) return new Verdict(true, false, null, new());
            if (usage.Unreadable.Count > 0)
                return new Verdict(false, false,
                    $"這一頁有 {usage.Unreadable.Count} 個檔案讀不懂（{string.Join("、", usage.Unreadable.Take(5))}），"
                  + "沒辦法知道它用到哪些欄位。沒看到的東西不能當成沒問題。先跑 Test-PbiReport 修好。", new());
            if (usage.Fields.Count == 0) return new Verdict(true, false, null, new());

            var inst = InstanceDiscovery.Resolve(target);
            using var gate = EnterGate(inst.Port, write: false);
            using var conn = new AdomdConnection($"Data Source=localhost:{inst.Port};");
            conn.Open();
            var model = DerivationLoader.LoadDerivations(conn);
            if (model.LoadFailed)
                return new Verdict(false, false,
                    $"讀不到模型的定義（$SYSTEM.{model.LoadProblem}），沒辦法檢查這一頁用到的量值裡有沒有受限欄位。通常再試一次就好。", new());
            var settings = protection(inst, model);
            if (settings.Problem != null) return new Verdict(false, false, settings.Problem, new());

            var policy     = new DataGuard.Policy(settings.Levels, model, settings.AllOpen);
            var restricted = Restricted(usage.Fields, model, policy, out bool incomplete);
            if (incomplete)
                return new Verdict(false, false, "這一頁用到的量值定義多到無法完整檢查，不能截圖。請使用者自己截圖給你。", new());
            if (restricted.Count == 0) return new Verdict(true, false, null, restricted);

            var why = new StringBuilder($"這一頁有 {restricted.Count} 個受限欄位會把內容顯示在畫面上：直接放在視覺或篩選條件裡，或量值、計算資料行的定義會把它的值取出來（只是計數或彙總的不算）。"
                                      + "圖是照螢幕上的位置裁的，裁到的不一定是指定的那一塊，所以截哪一塊都檢查整頁。");
            why.Append("截圖會把畫面上的值原樣交給 AI，資料保護沒辦法遮蔽圖裡的內容。");
            return new Verdict(false, true, why.ToString(), restricted);
        }
    }
}
