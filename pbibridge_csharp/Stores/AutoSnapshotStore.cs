namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 使用者有沒有關掉「寫入之前自動留快照」。預設是開著的；關掉時在使用者資料夾放一個空檔案，
        /// 所有模型共用，重新啟動也記得。
        /// </summary>
        static class AutoSnapshotStore {
            static readonly string _off = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PBI_AI_Bridge", "auto-snapshot.off");

            public static bool Enabled => !File.Exists(_off);

            public static void Set(bool enabled) {
                if (enabled) { File.Delete(_off); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(_off)!);
                File.WriteAllText(_off, "");
            }
        }
    }
}
