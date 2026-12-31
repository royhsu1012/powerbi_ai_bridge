using System.Collections.Concurrent;

namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 儀表板「一鍵關閉保護」的一次性票：看過說明（會影響幾欄、哪些）才拿得到，綁著當時的設定，
        /// 幾分鐘內有效、用一次就作廢。沒有票就代表沒有經過「先說明、再確認」那一步。
        /// </summary>
        static class OpenTickets {
            public const int LifetimeSeconds = 180;
            static readonly ConcurrentDictionary<string, (string Scope, DateTime Expires)> _tickets = new();

            public static string Issue(string scope) {
                Sweep();
                string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                _tickets[id] = (scope, DateTime.UtcNow.AddSeconds(LifetimeSeconds));
                return id;
            }

            /// <summary>票對不對：存在、沒過期、針對同一份設定開的。對就撕掉（只能用一次）。</summary>
            public static bool Redeem(string? id, string scope, out string why) {
                Sweep();
                if (string.IsNullOrWhiteSpace(id) || !_tickets.TryRemove(id.Trim(), out var t)) {
                    why = "沒有先看過說明，或說明已經過期 —— 請重新關一次「資料保護」的開關"; return false;
                }
                if (DateTime.UtcNow > t.Expires) { why = "說明已經過期，請重新關一次「資料保護」的開關"; return false; }
                if (!string.Equals(t.Scope, scope, StringComparison.Ordinal)) { why = "看過說明之後這份模型的設定變過了，請重新關一次「資料保護」的開關"; return false; }
                why = ""; return true;
            }

            static void Sweep() {
                foreach (var kv in _tickets) if (DateTime.UtcNow > kv.Value.Expires) _tickets.TryRemove(kv.Key, out _);
            }
        }

    }
}
