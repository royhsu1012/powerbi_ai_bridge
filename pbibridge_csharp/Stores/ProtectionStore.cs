using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelOperations;

namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 使用者在儀表板「資料保護」分頁替某個模型逐欄設定的等級。
        ///
        /// 存在 %LOCALAPPDATA%\PBI_AI_Bridge\protection\，刻意不放在專案資料夾：
        /// 專案資料夾是 AI 代理平常讀寫檔案的地方，把「AI 能讀什麼」的設定放在那裡，等於把鑰匙掛在門上。
        ///
        /// 設定檔只在服務啟動後第一次用到時從磁碟讀一次，之後以記憶體為準、只由設定端點寫入。
        /// 所以直接改那些檔案不會立刻生效 —— 要等服務重開，和 appsettings.json 一樣需要人動手。
        ///
        /// 一份模型對到哪一份設定檔（見 Find）：
        ///   ① 完整路徑對得上的那一份
        ///   ② 沒有的話，靠內容認 —— 設定檔記著模型裡一部分資料行的固定代號（LineageTag），打開的模型裡有同樣的代號就是同一份。
        ///      服務只能從 Power BI 的啟動參數得知檔案路徑：先開 Power BI 再從裡面選檔案，路徑就拿不到；
        ///      檔案搬了家、另存新檔，路徑也會變。靠內容認，這幾種情況設定都還跟著模型。
        ///
        /// 檔案讀不出來（損毀、被改壞）時**不當成「沒有設定」**：那等於把檔案弄壞就能解除保護。
        /// 讀不出來 → 這個模型的查詢一律擋下，直到使用者在儀表板重設。
        /// </summary>
        static class ProtectionStore {
            public sealed class Entry {
                public string Table  { get; set; } = "";
                public string Column { get; set; } = "";
                public string Level  { get; set; } = "";
                public string? Tag   { get; set; }           // 資料行的 LineageTag：改名之後靠它找回來
            }
            sealed class FileShape {
                public int Version { get; set; } = 2;
                public string? File { get; set; }            // 上次儲存時這份模型的檔案（不知道路徑時是視窗標題）
                public string? SavedAt { get; set; }
                public List<string> Signature { get; set; } = new();     // 模型裡一部分資料行的固定代號，用來認模型
                public List<Entry> Columns { get; set; } = new();
                // 使用者在儀表板按了「一鍵關閉保護」（全開放）。記的是當時這份模型的身分（見 Match.Identity）：
                // 只有同一個身分再打開時才算數 —— 另存新檔、搬家、改名之後要重新按，別份模型靠內容認過來的也不沿用。
                // 逐欄設定（Columns）原樣留著，恢復保護時直接回來。
                public string? AllOpenFor   { get; set; }
                public string? AllOpenSince { get; set; }
            }
            /// <summary>讀進記憶體的一份設定檔。</summary>
            public sealed class Loaded {
                public string Key = "";
                public List<Entry> Entries = new();
                public HashSet<string> Tags = new(StringComparer.OrdinalIgnoreCase);    // Signature 加上每筆設定的固定代號
                public string? Problem, SavedAt, File;
                public string? AllOpenFor, AllOpenSince;
            }
            /// <summary>這份模型對到的設定。</summary>
            public sealed class Match {
                public Loaded? File;            // null＝這份模型沒有設定過
                public string  Key = "";        // 要讀寫的檔名（不含副檔名）；空字串＝沒有任何東西可以認這份模型，存不了
                public bool    Exact;           // 照完整路徑（或在沒有固定代號可比時照名稱）對上的；false＝靠內容認出來的
                public string  Identity = "";   // 這次打開的這份模型的身分：有路徑就是路徑的代號，沒有就是「名稱＋資料行代號」
                public string? Problem => File?.Problem;
                /// <summary>使用者把這個模型的保護整個關掉了，而且是對「現在這一份」關的。</summary>
                public bool AllOpen => File != null && File.Problem == null && Identity.Length > 0
                                    && string.Equals(File.AllOpenFor, Identity, StringComparison.OrdinalIgnoreCase);
                public string? AllOpenSince => AllOpen ? File!.AllOpenSince : null;
                /// <summary>
                /// 靠內容認出來的設定，只照固定代號套用，不照「表名＋欄名」。
                /// 內容相符只代表兩份模型有共同的來源；名稱一樣的欄位未必是同一欄 ——
                /// 不這樣限制的話，別份模型上「把某欄開放」的決定，會套到這份模型同名的欄位上。
                /// </summary>
                public bool TagsOnly => File != null && !Exact;
                public List<Entry> Entries() =>
                    (File?.Entries ?? new List<Entry>()).Select(e => new Entry { Table = e.Table, Column = e.Column, Level = e.Level, Tag = e.Tag }).ToList();
            }

            static readonly object _lock = new();
            static readonly Dictionary<string, Loaded> _files = new(StringComparer.OrdinalIgnoreCase);
            static bool _scanned;
            static readonly System.Text.Json.JsonSerializerOptions _json = new() {
                PropertyNameCaseInsensitive = true, WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            public static string Folder => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PBI_AI_Bridge", "protection");

            static string PathFor(string key) => Path.Combine(Folder, key + ".json");

            static string Hash8(string s) {
                using var sha = System.Security.Cryptography.SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..8];
            }

            /// <summary>這份報表的名字（檔名；沒有路徑時是視窗標題），整理成可以當檔名的樣子。</summary>
            static string NameOf(PbiInstance inst) {
                string raw = !string.IsNullOrEmpty(inst.FilePath) ? Path.GetFileNameWithoutExtension(inst.FilePath)
                           : inst.FileName ?? "";
                string name = Regex.Replace(raw, @"[\\/:*?""<>|\p{Cc}]", "_").Trim().TrimEnd('.');
                return name.Length <= 80 ? name : name.Substring(0, 80);
            }

            static Loaded ToLoaded(string key, FileShape shape) {
                var l = new Loaded { Key = key, Entries = shape.Columns, SavedAt = shape.SavedAt, File = shape.File,
                                     AllOpenFor = string.IsNullOrWhiteSpace(shape.AllOpenFor) ? null : shape.AllOpenFor,
                                     AllOpenSince = shape.AllOpenSince };
                foreach (var t in shape.Signature) if (!string.IsNullOrWhiteSpace(t)) l.Tags.Add(t);
                foreach (var e in shape.Columns) if (!string.IsNullOrWhiteSpace(e.Tag)) l.Tags.Add(e.Tag!);
                return l;
            }

            static Loaded Read(string path) {
                string key = Path.GetFileNameWithoutExtension(path);
                try {
                    var shape = System.Text.Json.JsonSerializer.Deserialize<FileShape>(File.ReadAllText(path), _json)
                                ?? throw new InvalidDataException("檔案是空的");
                    shape.Columns   ??= new List<Entry>();
                    shape.Signature ??= new List<string>();
                    foreach (var e in shape.Columns) {
                        if (string.IsNullOrWhiteSpace(e.Table) || string.IsNullOrWhiteSpace(e.Column)
                            || !DataGuard.TryParseLevel(e.Level, out _))
                            throw new InvalidDataException($"有一筆設定看不懂（{e.Table}[{e.Column}] = {e.Level}）");
                    }
                    // 印出來讓使用者看得到：設定只該由確認過的儲存改動，筆數或時間對不上就是有人直接動過檔案
                    Console.WriteLine($"🛡️ 已載入逐欄保護設定「{key}」：{shape.Columns.Count} 筆（上次儲存 {shape.SavedAt ?? "不明"}）"
                                    + (string.IsNullOrWhiteSpace(shape.AllOpenFor) ? "" : $" —— 保護已由使用者關閉（全開放，自 {shape.AllOpenSince ?? "不明"}）"));
                    return ToLoaded(key, shape);
                } catch (Exception ex) {
                    Console.WriteLine($"⚠️ 保護設定檔讀取失敗：{path} —— {ex.Message}");
                    return new Loaded {
                        Key = key,
                        Problem = $"這個模型的資料保護設定檔讀不出來（{ex.Message}）。"
                                + "為了避免設定檔壞掉就等於解除保護，查詢先全部擋下。"
                                + "請到儀表板的「資料保護」分頁按「重設」，再重新設定。"
                    };
                }
            }

            static void EnsureLoaded() {
                if (_scanned) return;
                _scanned = true;
                if (!Directory.Exists(Folder)) return;
                foreach (var path in Directory.GetFiles(Folder, "*.json")) {
                    var l = Read(path);
                    _files[l.Key] = l;
                }
            }

            /// <summary>這份模型用哪一份設定。model 是它現在的欄位目錄（要有固定代號才能靠內容認）。</summary>
            public static Match Find(PbiInstance inst, DataGuard.Derivations? model) {
                lock (_lock) {
                    EnsureLoaded();
                    string? pathKey = ModelKey(inst);
                    string  name    = NameOf(inst);
                    var mine = new HashSet<string>(
                        model != null && model.CatalogLoaded ? model.TagToColumn.Keys : Enumerable.Empty<string>(),
                        StringComparer.OrdinalIgnoreCase);

                    // 沒設定過的話，新的設定檔要叫什麼。這個字串同時是這份模型「這次打開」的身分（Match.Identity）：
                    // 同一條路徑、或同一個名稱＋同一批資料行代號，才是同一個身分
                    string newKey = pathKey
                        ?? (name.Length == 0 && mine.Count == 0 ? ""
                            : (name.Length > 0 ? name : "untitled") + "_"
                              + (mine.Count > 0 ? "m" + Hash8(mine.Min(StringComparer.OrdinalIgnoreCase)!) : "nopath"));

                    // ① 完整路徑對得上的那一份
                    if (pathKey != null && _files.TryGetValue(pathKey, out var byPath))
                        return new Match { File = byPath, Key = byPath.Key, Exact = true, Identity = newKey };

                    // ② 靠內容認
                    Loaded? best = null;
                    bool bestExact = false;
                    foreach (var f in _files.Values) {
                        bool sameName = name.Length > 0 && f.Key.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase);
                        // 讀不出來的檔案看不到內容，只能照檔名認。寧可多擋：同名的報表在重設之前都查不了
                        if (f.Problem != null) {
                            if (sameName) return new Match { File = f, Key = f.Key, Identity = newKey };
                            continue;
                        }
                        bool hit, exact = false;
                        if (f.Tags.Count > 0 && mine.Count > 0) hit = f.Tags.Overlaps(mine);
                        // 這次讀不到模型的固定代號（或模型本來就沒有）：同名的設定照樣算數，不能因為少讀一份資料就當成沒設定過。
                        // 這種情況 TagsOnly 會讓受限的設定照欄名套用、開放的設定不套用 —— 只會比較嚴。
                        else if (f.Tags.Count > 0) hit = sameName;
                        // 設定檔裡沒有任何固定代號可比：只認同一個名字
                        else { hit = newKey.Length > 0 && f.Key.Equals(newKey, StringComparison.OrdinalIgnoreCase); exact = hit; }
                        if (!hit) continue;
                        if (best == null || string.CompareOrdinal(f.SavedAt ?? "", best.SavedAt ?? "") > 0) { best = f; bestExact = exact; }
                    }
                    return new Match { File = best, Key = best?.Key ?? newKey, Exact = bestExact, Identity = newKey };
                }
            }

            /// <summary>一筆設定現在指的是模型裡的哪一欄；找不到回 null。</summary>
            public static (string Table, string Column)? Locate(Entry e, DataGuard.Derivations model, bool tagsOnly) {
                if (!string.IsNullOrEmpty(e.Tag) && model.TagToColumn.TryGetValue(e.Tag!, out var byTag)) return byTag;
                if (tagsOnly && !string.IsNullOrEmpty(e.Tag)) return null;
                if (model.Catalog.TryGetValue(e.Table, out var cols) && cols.ContainsKey(e.Column)) return (e.Table, e.Column);
                return null;
            }

            /// <summary>
            /// 把存下來的設定對到模型「現在」的資料行，回傳 Policy 用的對照表。
            ///   · 有 LineageTag 而且模型裡找得到 → 跟著那個資料行走（改名、搬表都不會掉）
            ///   · 否則用存下來的 表＋欄 名稱（tagsOnly 時不用，見 Match.TagsOnly）
            ///   · 兩種都對不上（欄位被刪了，或在沒有 LineageTag 的情況下改了名）→ stale。
            ///     這種設定只要不是「開放」，仍然套用到所有同名的資料行 —— 資料表改名時保護才不會掉
            /// </summary>
            public static Dictionary<string, DataGuard.Level> LevelsOf(List<Entry> entries, DataGuard.Derivations? model,
                                                                        List<Entry>? stale = null, bool tagsOnly = false) {
                var map = new Dictionary<string, DataGuard.Level>();
                void Put(string table, string column, DataGuard.Level level) {
                    string k = DataGuard.Policy.Key(table, column);
                    if (!map.TryGetValue(k, out var old)) map[k] = level;
                    else if (old != level) map[k] = DataGuard.Level.CountOnly;       // 兩筆設定打架：取最嚴
                }
                var orphans = new List<(Entry E, DataGuard.Level L)>();
                foreach (var e in entries) {
                    DataGuard.TryParseLevel(e.Level, out var level);
                    if (model == null || !model.CatalogLoaded) {
                        if (!tagsOnly || level != DataGuard.Level.Open) Put(e.Table, e.Column, level);
                        continue;
                    }
                    var now = Locate(e, model, tagsOnly);
                    if (now != null) Put(now.Value.Table, now.Value.Column, level);
                    else orphans.Add((e, level));
                }
                foreach (var (e, level) in orphans) {
                    stale?.Add(e);
                    if (level == DataGuard.Level.Open) continue;
                    foreach (var t in model!.TablesWithColumn(e.Column)) {
                        string k = DataGuard.Policy.Key(t, e.Column);
                        if (!map.ContainsKey(k)) map[k] = level;
                    }
                }
                return map;
            }

            static IEnumerable<string> EntryLines(List<Entry> l) =>
                l.Select(e => $"{e.Tag}\u0001{e.Table}\u0001{e.Column}\u0001{e.Level}".ToUpperInvariant()).OrderBy(s => s, StringComparer.Ordinal);

            public static bool Same(List<Entry> a, List<Entry> b) => EntryLines(a).SequenceEqual(EntryLines(b));

            /// <summary>這一批設定的指紋（順序無關）。儀表板「一鍵關閉保護」的票用它綁住看過說明當時的設定。</summary>
            public static string Fingerprint(List<Entry> entries) {
                using var sha = System.Security.Cryptography.SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", EntryLines(entries)))));
            }

            /// <summary>「全開放」旗標要怎麼存：On＝對現在這份模型關閉保護、Off＝清掉、Keep＝照設定檔原本的。</summary>
            public enum AllOpenChange { Keep, On, Off }

            public static Loaded Save(PbiInstance inst, DataGuard.Derivations? model, Match match, List<Entry> entries,
                                      AllOpenChange allOpen = AllOpenChange.Keep) {
                if (match.Key.Length == 0) throw new OpException(NoIdentityMessage);
                lock (_lock) {
                    Directory.CreateDirectory(Folder);
                    // 認模型用的固定代號：沿用原本記著的，再補上現在模型裡的一部分。欄位會增刪，留得多一點才不容易斷線
                    var signature = new List<string>();
                    if (match.File != null && match.File.Problem == null) signature.AddRange(match.File.Tags);
                    if (model != null && model.CatalogLoaded)
                        signature.AddRange(model.TagToColumn.Keys.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).Take(64));
                    string? openFor   = match.File?.Problem == null ? match.File?.AllOpenFor   : null;
                    string? openSince = match.File?.Problem == null ? match.File?.AllOpenSince : null;
                    if (allOpen == AllOpenChange.On)  { openFor = match.Identity; openSince = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }
                    if (allOpen == AllOpenChange.Off) { openFor = null; openSince = null; }
                    var shape = new FileShape {
                        File = inst.FilePath ?? inst.FileName,
                        SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        Signature = signature.Distinct(StringComparer.OrdinalIgnoreCase).Take(256).ToList(),
                        Columns = entries.OrderBy(e => e.Table, StringComparer.OrdinalIgnoreCase)
                                         .ThenBy(e => e.Column, StringComparer.OrdinalIgnoreCase).ToList(),
                        AllOpenFor = openFor, AllOpenSince = openSince
                    };
                    // 先寫到旁邊再換過去：寫到一半斷掉不會留下半個檔案（那會被當成「讀不出來」而擋下所有查詢）
                    string path = PathFor(match.Key), tmp = path + ".tmp";
                    File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(shape, _json), new System.Text.UTF8Encoding(false));
                    File.Move(tmp, path, overwrite: true);
                    var loaded = ToLoaded(match.Key, shape);
                    _files[match.Key] = loaded;
                    return loaded;
                }
            }

            // ── 改名 ──────────────────────────────────────────────────────────
            // 通用規則是看欄名的：把 [account name] 改名成 [c1]，樣式就對不上了，那一欄會從「只能計數」變回開放 ——
            // 而改名不需要任何人確認。所以改名前後各算一次每一欄的等級（靠固定代號認同一欄），
            // 變寬鬆的就補一筆逐欄設定，維持改名前的等級。

            public sealed class LevelSnapshot {
                public List<(string? Tag, string Table, string Column, DataGuard.Level Level)> Restricted = new();
            }

            /// <summary>改名之前：記下每一個受限欄位現在的等級。</summary>
            public static LevelSnapshot Capture(PbiInstance inst, DataGuard.Derivations model) {
                var snap  = new LevelSnapshot();
                var match = Find(inst, model);
                if (match.Problem != null) return snap;
                var policy = new DataGuard.Policy(LevelsOf(match.Entries(), model, null, match.TagsOnly), model);
                var tagOf  = new Dictionary<string, string>();
                foreach (var kv in model.TagToColumn) tagOf[DataGuard.Policy.Key(kv.Value.Table, kv.Value.Column)] = kv.Key;
                foreach (var t in model.Catalog)
                    foreach (var c in t.Value.Keys) {
                        var level = policy.OfColumn(t.Key, c);
                        if (level == DataGuard.Level.Open) continue;
                        snap.Restricted.Add((tagOf.TryGetValue(DataGuard.Policy.Key(t.Key, c), out var tag) ? tag : null, t.Key, c, level));
                    }
                return snap;
            }

            /// <summary>改名並存檔之後：把等級釘回去。回傳補了幾筆。</summary>
            public static int Pin(PbiInstance inst, DataGuard.Derivations after, LevelSnapshot before, IReadOnlyList<RenameRequest> renames) {
                var match = Find(inst, after);
                if (match.Problem != null || match.Key.Length == 0) return 0;
                var entries = match.Entries();
                bool changed = false;

                (string Table, string Column) Follow(string table, string column) {
                    foreach (var rn in renames) {
                        string type = (rn.ObjectType ?? "").ToLowerInvariant();
                        if (type == "table" && table.Equals(rn.OldName, StringComparison.OrdinalIgnoreCase)) table = rn.NewName;
                        else if (type == "column" && rn.TableName != null && table.Equals(rn.TableName, StringComparison.OrdinalIgnoreCase)
                                 && column.Equals(rn.OldName, StringComparison.OrdinalIgnoreCase)) column = rn.NewName;
                    }
                    return (table, column);
                }

                // 沒有固定代號可依靠的設定：照改名的內容把名字跟著改過去
                foreach (var e in entries) {
                    if (!string.IsNullOrEmpty(e.Tag) && after.TagToColumn.ContainsKey(e.Tag!)) continue;
                    var (t, c) = Follow(e.Table, e.Column);
                    if (t != e.Table || c != e.Column) { e.Table = t; e.Column = c; changed = true; }
                }

                var policy = new DataGuard.Policy(LevelsOf(entries, after, null, match.TagsOnly), after);
                int pinned = 0;
                foreach (var r in before.Restricted) {
                    (string Table, string Column) now = r.Tag != null && after.TagToColumn.TryGetValue(r.Tag, out var byTag)
                        ? byTag : Follow(r.Table, r.Column);
                    if (!after.Catalog.TryGetValue(now.Table, out var cols) || !cols.ContainsKey(now.Column)) continue;     // 欄位不在了
                    if (!DataGuard.IsLoosening(r.Level, policy.OfColumn(now.Table, now.Column))) continue;
                    string key = DataGuard.Policy.Key(now.Table, now.Column);
                    entries.RemoveAll(e => (r.Tag != null && string.Equals(e.Tag, r.Tag, StringComparison.OrdinalIgnoreCase))
                                           || DataGuard.Policy.Key(e.Table, e.Column) == key);
                    entries.Add(new Entry { Table = now.Table, Column = now.Column, Level = DataGuard.LevelKey(r.Level), Tag = r.Tag });
                    changed = true;
                    pinned++;
                }
                if (changed) Save(inst, after, match, entries);
                return pinned;
            }
        }

    }
}
