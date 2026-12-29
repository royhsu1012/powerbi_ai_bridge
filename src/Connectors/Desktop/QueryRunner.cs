using System.Diagnostics;
// 只引入需要的型別：AdomdClient 與 Tabular 都有 Measure 型別，整個引入會模稜兩可
using AdomdConnection = Microsoft.AnalysisServices.AdomdClient.AdomdConnection;
using AdomdErrorResponseException = Microsoft.AnalysisServices.AdomdClient.AdomdErrorResponseException;
using static PBIBridgeCSharp.ModelGate;

namespace PBIBridgeCSharp {

        /// <summary>查詢被資料保護擋下時的原因。/api/query 用它決定要不要、以及怎麼請使用者確認。</summary>
        public sealed class GuardOutcome {
            public string? Verdict, Reason, File;
            public List<string> Mentioned = new();     // 查詢裡提到的受限欄位
            public string? Fingerprint;                // 查詢＋展開的定義（見 DataGuard.Fingerprint）
            public bool CanAskUser;                    // 這種擋法能不能請使用者單次放行
        }

        public static class QueryRunner {

            // 使用者同意放行單一句查詢時的額度。列數與每格的長度都要有上限 ——
            // 不然 CONCATENATEX 把整欄串成一格，「最多幾列」就成了空話。
            public const int MaxApprovedRows      = 1000;
            public const int MaxApprovedCellChars = 200;

            /// <summary>任何情況下一次最多回這麼多列。保護關閉時就是這個數字。</summary>
            public const int MaxOpenRows = 10_000;

            /// <summary>
            /// 一次查詢最多回幾列。保護開著時一律收到 cap，呼叫端只能要更少。
            /// 使用者關掉整個模型的保護時，明講要幾列就照他要的；沒有講還是收到 cap，免得一次倒出一大堆。
            /// </summary>
            public static int RowLimit(int maxRows, bool asked, int cap, bool allOpen) =>
                allOpen && asked ? maxRows : Math.Min(maxRows, cap);

            // 共用的 ADOMD 執行邏輯（/api/query 與 /api/dmv 都用它）
            //   approvedRows         使用者剛在確認視窗同意放行這一句：不擋、不換代號，最多回傳這麼多列
            //   approvedFingerprint  他同意的那一刻，查詢與它用到的定義的指紋；執行前對不上就不算數
            //   outcome              被擋下時把原因記在這裡（確認視窗要用）
            public static ModelResult RunAdomd(string? target, string query, int? maxRowsIn, int? timeoutIn, string label,
                             Func<IModelTarget, DataGuard.Derivations, QueryProtection> protection,
                             bool isDax = false, int? approvedRows = null, string? approvedFingerprint = null,
                             GuardOutcome? outcome = null) {
                // 查詢碰到受限欄位時，引擎的錯誤訊息要先遮掉引用的資料內容才能回傳（見 DataGuard.RedactError）
                bool redactErrors = false;
                DataGuard.Derivations? errModel = null;
                try {
                    var inst = InstanceDiscovery.Resolve(target);
                    int maxRows = approvedRows ?? Math.Clamp(maxRowsIn ?? 1000, 1, MaxOpenRows);
                    int timeout = Math.Clamp(timeoutIn ?? 60, 1, 600);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 🔎 {label} → {inst.FileName}（上限 {maxRows} 列 / {timeout} 秒）...");
                    var sw = Stopwatch.StartNew();

                    // 攔截時的共用出口：記稽核，並告訴呼叫端怎麼請使用者決定。
                    var mentioned = new List<string>();      // 這句查詢提到的受限欄位（掃描完才有）
                    string? fingerprint = null;              // 查詢＋展開的定義（展開完才有）
                    ModelResult Blocked(string verdict, string reason, string hint, int rows) {
                        DataGuard.Audit(verdict, reason, query, rows, inst.FileName);
                        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ⛔ 資料保護攔截：{reason}");
                        // 只有「某個欄位的等級不允許這樣取值」可以請使用者單次放行。
                        // 沒辦法檢查（設定檔壞了、定義讀不到或太多）、寫法本身被禁用、定義中途被換掉 —— 這些按一下「是」也不放行：
                        // 「我們看不到這句查詢會帶出什麼」不能變成「那就不檢查」。
                        bool canAsk = fingerprint != null && verdict is "BLOCKED-A" or "BLOCKED-B" or "BLOCKED-ROWS";
                        if (outcome != null) {
                            outcome.Verdict = verdict; outcome.Reason = reason;
                            outcome.File = inst.FileName; outcome.Mentioned = mentioned;
                            outcome.Fingerprint = fingerprint; outcome.CanAskUser = canAsk;
                        }
                        return ModelResult.Json(new {
                            Error = "⛔ 已被資料保護機制攔截（伺服器端）", Reason = reason, Hint = hint,
                            Verdict = verdict, CanAskUser = canAsk,
                            HowToOverride = canAsk
                                ? "先想這個值是不是真的需要 —— 多半換成彙總寫法就夠了。真的需要時，先向使用者說明要看哪些欄位、為什麼，"
                                + "再以 Invoke-Dax -AskUser 重送同一句：使用者的螢幕會跳出確認視窗，由他決定要不要放行這一次。"
                                : verdict == "BLOCKED-SETTINGS"
                                ? "這個狀況不能用單次同意放行，要先請使用者到儀表板的「資料保護」分頁處理。"
                                : "這個狀況不能用單次同意放行（-AskUser 也一樣）。請換一種寫法。"
                        }, statusCode: 403);
                    }

                    // 從讀模型定義到讀完結果，中間不讓任何寫入插進來（見 ModelGate）
                    using var gate = EnterGate(inst.Port, write: false);
                    using (var conn = new AdomdConnection($"Data Source=localhost:{inst.Port};")) {
                        conn.Open();

                        // ── 第一關：執行前掃描查詢文字 ──────────────────────────────
                        // 放在 conn.Open() 之後，是因為展開量值定義、讀欄位目錄都需要連線。
                        // 敏感欄位可以藏在量值裡，不展開就等於沒檢查。
                        bool touchesMoney = false;
                        DataGuard.Policy?      policy  = null;
                        DataGuard.Derivations? derived = null;
                        // DMV 不走這兩關：它只能查白名單上的系統檢視（見 /api/dmv），那些檢視的欄名是固定的
                        // 中繼資料欄位（Name、Description、Expression…），拿模型的欄名樣式去比對沒有意義，只會誤擋。
                        bool enforce = DataGuard.Enabled && isDax;            // 這句查詢歸資料保護管
                        bool guarded = enforce && approvedRows == null;       // 沒有使用者的單次同意：照規則擋
                        if (enforce) {
                            derived = DerivationLoader.LoadDerivations(conn);
                            if (derived.LoadFailed)
                                return Blocked("BLOCKED-LOAD",
                                    $"讀不到模型的定義（$SYSTEM.{derived.LoadProblem}），沒辦法檢查這句查詢用到的量值與計算欄位裡有沒有受限欄位。"
                                  + "沒看到的東西不能當成沒問題。",
                                    "通常再送一次就好。持續發生的話，請把這段訊息回報給使用者。", 0);
                            int measureCount = derived.Count;
                            // 這份模型的逐欄設定。要先讀到模型的欄位目錄：服務看不到檔案路徑時，是靠欄位的固定代號認設定檔的
                            var settings = protection(inst, derived);
                            if (settings.Problem != null)
                                return Blocked("BLOCKED-SETTINGS", settings.Problem,
                                    "請使用者到儀表板（http://localhost:5500/）的「資料保護」分頁處理。", 0);
                            // settings.AllOpen：使用者在儀表板關閉了這個模型的保護，每一欄都當成開放（寫法禁令照舊；列數見 RowLimit）
                            policy = new DataGuard.Policy(
                                settings.Levels, derived, settings.AllOpen);
                            var expanded = DataGuard.ExpandDerivations(query, derived);
                            if (expanded.Incomplete)
                                return Blocked("BLOCKED-INCOMPLETE", "這句查詢牽涉到的量值／計算資料行定義多到無法完整檢查，沒看完的東西不能當成沒問題。",
                                    "請把查詢拆小，或直接引用較底層的量值。", 0);
                            fingerprint = DataGuard.Fingerprint(expanded);
                            var scan = DataGuard.ScanDax(expanded.Text, expanded.DefinitionsFrom, expanded.Boundaries);
                            mentioned.AddRange(DataGuard.RestrictedMentions(scan, policy, derived));
                            redactErrors = mentioned.Count > 0;
                            errModel     = derived;

                            if (!guarded) {
                                // 使用者同意的是確認視窗列出來的那些內容。視窗開著的期間，量值或計算欄位的定義被換掉
                                // （寫入量值不需要確認），現在要執行的就不是他看到的那件事了。
                                if (fingerprint != approvedFingerprint)
                                    return Blocked("BLOCKED-CHANGED",
                                        "這句查詢用到的量值或計算欄位，在使用者回答確認視窗的期間被改過。剛才的同意是針對改之前的內容，不適用於現在的。",
                                        "不要在等待確認的期間修改模型。向使用者說明之後重新詢問一次。", 0);
                            } else {
                                var violation = DataGuard.CheckQuery(scan, policy, derived, out touchesMoney, out bool hard);
                                if (violation != null)
                                    return Blocked(hard ? "BLOCKED-FUNC" : "BLOCKED-A", $"{violation}（已展開 {measureCount} 筆量值定義）",
                                        "欄位名稱可以自由讀取，被擋的是欄位內容。改用彙總寫法即可，"
                                      + "例如 EVALUATE ROW(\"客戶數\", DISTINCTCOUNT(<表>[<欄>]))。"
                                      + "每個欄位目前的等級可以用 Get-PbiProtection 查。", 0);

                                // ── 列數上限：由伺服器決定，不由呼叫端決定 ─────────────────
                                // MaxRows 原本是請求參數 —— 那不是護欄，只是預設值：
                                // 呼叫端（也就是 AI）可以自己填 10000。這裡改成只能往下收。
                                //   逐列明細 → MaxDetailRows
                                //   彙總結果 → MaxAggregateRows（統計量不是資料細節）
                                bool isAgg = DataGuard.IsAggregateQuery(expanded.Text);
                                int  cap   = isAgg ? DataGuard.MaxAggregateRows : DataGuard.MaxDetailRows;
                                int  limit = RowLimit(maxRows, maxRowsIn != null, cap, policy.AllOpen);
                                if (limit < maxRows) {
                                    Console.WriteLine($"   ↓ 列數上限收緊為 {limit} 列（{(isAgg ? "彙總查詢" : "逐列明細")}）");
                                    maxRows = limit;
                                }
                            }
                        }

                        using (var cmd = conn.CreateCommand()) {
                            cmd.CommandText = query;
                            cmd.CommandTimeout = timeout;
                            using (var reader = cmd.ExecuteReader()) {
                                // 欄位名稱去重，避免 DAX 回傳同名欄位時後者覆蓋前者
                                // rawNames 是引擎給的原名，資料保護用它判斷每一欄的等級；
                                // colNames 是去重之後的，只拿來當輸出的鍵（加了 _1 的名字對不回模型的欄位）
                                var colNames = new List<string>();
                                var rawNames = new List<string>();
                                var seen = new Dictionary<string, int>();
                                for (int i = 0; i < reader.FieldCount; i++) {
                                    string n = reader.GetName(i);
                                    if (string.IsNullOrEmpty(n)) n = $"Column{i + 1}";
                                    rawNames.Add(n);
                                    if (seen.TryGetValue(n, out int c)) { seen[n] = c + 1; n = $"{n}_{c + 1}"; }
                                    else seen[n] = 0;
                                    colNames.Add(n);
                                }

                                // ── 第二關：執行後、讀取任何一列之前檢查結果欄位 ──────────────
                                // 補第一關的盲點：整表 EVALUATE 的查詢文字裡沒有任何欄名，
                                // 但引擎回報的結果欄名是 Table[Column]，在這裡才抓得到。
                                // 注意順序 —— 這道檢查在 reader.Read() 之前，值連讀都沒讀進來。
                                // maskIdx：設為「換成代號」的欄位。它們的值要換成代號；對照表只印在主控台，不回傳。
                                var maskIdx = new HashSet<int>();
                                if (guarded) {
                                    var colViolation = DataGuard.CheckResultColumns(rawNames, policy!, derived, out maskIdx);
                                    if (colViolation != null)
                                        return Blocked("BLOCKED-B", colViolation,
                                            "請改以彙總方式取得所需資訊，不要整表取出。", 0);
                                }
                                var pseudoMap = new Dictionary<string, string>();

                                var rows = new List<Dictionary<string, object?>>();
                                bool truncated = false;
                                while (reader.Read()) {
                                    if (rows.Count >= maxRows) { truncated = true; break; }
                                    var row = new Dictionary<string, object?>();
                                    for (int i = 0; i < reader.FieldCount; i++) {
                                        var v = reader.GetValue(i);
                                        object? val = v == DBNull.Value ? null : v;
                                        if (maskIdx.Contains(i) && val != null) {
                                            string real = val.ToString() ?? "";
                                            string code = DataGuard.Pseudonym(real)!;
                                            if (real.Length > 0) pseudoMap[code] = real;
                                            val = code;
                                        } else if (approvedRows != null && val is string cell && cell.Length > MaxApprovedCellChars) {
                                            val = cell.Substring(0, MaxApprovedCellChars) + "…（已截斷）";
                                        }
                                        row[colNames[i]] = val;
                                    }
                                    rows.Add(row);
                                }
                                sw.Stop();

                                // ── 金額查詢的列數上限 ────────────────────────────────
                                // 後備防線：金額有被聚合（過了第一關），但分組鍵的基數太高。
                                // 例如按料號分組 → 幾千列的單一料號營收，
                                // 那已經接近逐筆金額，不是 KPI 彙總了。
                                if (guarded && touchesMoney && rows.Count > DataGuard.MaxRowsWithMoney)
                                    return Blocked("BLOCKED-ROWS",
                                        $"金額查詢回傳 {rows.Count} 列，超過上限 {DataGuard.MaxRowsWithMoney} 列。",
                                        "請改用基數較低的分組鍵（產品線、月份、廠別），或先篩選再彙總。", rows.Count);

                                DataGuard.Audit("OK", string.Join("；", new[] {
                                    policy != null && policy.AllOpen ? "保護關閉中（全開放）" : null,
                                    touchesMoney ? "含金額欄位" : null }.Where(s => s != null)), query, rows.Count, inst.FileName);

                                Console.WriteLine($"✅ 查詢完成：{rows.Count} 列 / {sw.ElapsedMilliseconds} ms" +
                                                  (truncated ? $"（已截斷至 {maxRows} 列）" : ""));
                                if (maskIdx.Count > 0) {
                                    Console.WriteLine($"   🎭 {maskIdx.Count} 個「換成代號」欄位／{pseudoMap.Count} 個相異值已換成代號"
                                                    + "　對照表只印在這裡，不會回傳給 AI：");
                                    int shown = 0;
                                    foreach (var kv in pseudoMap) {
                                        if (shown++ >= 50) {
                                            Console.WriteLine($"      …另有 {pseudoMap.Count - 50} 筆未列出");
                                            break;
                                        }
                                        Console.WriteLine($"      {kv.Key}  =  {kv.Value}");
                                    }
                                }

                                return ModelResult.Ok(new {
                                    Columns   = colNames,
                                    RowCount  = rows.Count,
                                    Truncated = truncated,
                                    ElapsedMs = sw.ElapsedMilliseconds,
                                    // 讓 AI 知道哪些欄位是代號，不要拿去當真名解讀
                                    Pseudonymized = maskIdx.Select(i => colNames[i]).ToList(),
                                    // 使用者剛在確認視窗同意放行：這份結果沒有經過遮蔽，裡面是真實內容
                                    ApprovedByUser = approvedRows != null,
                                    Rows      = rows
                                });
                            }
                        }
                    }
                } catch (AdomdErrorResponseException ex) {
                    // DAX 語法或執行期錯誤：回 400 並附上引擎的訊息，方便直接修正公式
                    Console.WriteLine($"❌ 查詢錯誤: {ex.Message}");
                    string shown = redactErrors ? DataGuard.RedactError(ex.Message, query, errModel) : ex.Message;
                    return ModelResult.BadRequest($"❌ 查詢錯誤: {shown}"
                        + (shown != ex.Message ? "\n（這句查詢碰到受限欄位，訊息裡引用的資料內容已遮蔽；原文印在服務主控台。）" : ""));
                } catch (OpException ex) {
                    return ex.StatusCode == 404 ? ModelResult.NotFound(ex.Message) : ModelResult.BadRequest(ex.Message);
                } catch (Exception ex) {
                    Console.WriteLine($"❌ 查詢失敗: {ex.Message}");
                    return ModelResult.Problem(detail: redactErrors ? DataGuard.RedactError(ex.Message, query, errModel) : ex.Message,
                                           statusCode: 500);
                }
            }
        }
}
