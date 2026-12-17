using System.Collections.Concurrent;

namespace PBIBridgeCSharp {

        static class ModelGate {

        // 查詢與寫入不能交錯。資料保護是先讀模型的定義（量值、計算欄位）來檢查，然後才執行查詢；
        // 兩步之間如果有另一個請求把量值換掉，被檢查的就不是真正執行的那一份。
        // 所以查詢從「讀定義」到「讀完結果」全程拿讀鎖，會改動模型的請求拿寫鎖。
        // 鎖是每個 Power BI 實例（Port）各一把：要保護的是同一份模型的定義，別份模型的重新整理不必等 ——
        // 好幾個 session 同時開發不同的報表時，才不會一個重新整理卡住所有人。
        static readonly ConcurrentDictionary<int, ReaderWriterLockSlim> ModelGates = new();
        const int GateWaitMs = 30_000;

        sealed class GateLease : IDisposable {
            readonly ReaderWriterLockSlim _gate;
            readonly bool _write;
            public GateLease(ReaderWriterLockSlim gate, bool write) { _gate = gate; _write = write; }
            public void Dispose() { if (_write) _gate.ExitWriteLock(); else _gate.ExitReadLock(); }
        }
        internal static IDisposable EnterGate(int port, bool write) {
            var gate = ModelGates.GetOrAdd(port, _ => new ReaderWriterLockSlim());
            bool ok = write ? gate.TryEnterWriteLock(GateWaitMs) : gate.TryEnterReadLock(GateWaitMs);
            if (!ok) throw new OpException(write
                ? "❌ 這份模型有查詢或另一個寫入正在進行，等了 30 秒還沒結束。請稍後再試。"
                : "❌ 這份模型正在被寫入（重新整理或套用變更），等了 30 秒還沒結束。請稍後再試。");
            return new GateLease(gate, write);
        }
        }
}
