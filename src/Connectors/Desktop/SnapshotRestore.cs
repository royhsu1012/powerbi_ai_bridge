using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    /// <summary>
    /// 把快照的內容套回執行中的模型。只改模型物件，存不存檔由呼叫端決定（預覽就是套用之後不存檔）。
    ///
    /// 這是出事時的退路，所以兩件事不能省：改過名的先認回來（靠不會變的 LineageTag），
    /// 以及沒有還原的東西一定要列出來，不能讓人以為模型已經完全回到當時的狀態。
    /// 資料表與角色不會新增或刪除，只回報。
    /// </summary>
    public sealed class SnapshotRestore {

        public sealed record Outcome(object Report, List<RenameRequest> Renames);

        /// <summary>
        /// 快照只能從這個模型自己的資料夾拿，所以檔名要是一個單純的檔名。
        /// 不是列舉幾個壞字元就好：<c>C:name.json</c> 沒有任何斜線，系統卻會把它當成另一個位置。
        /// </summary>
        public static bool IsPlainFileName(string? name) =>
            !string.IsNullOrWhiteSpace(name) && !name.Contains("..") && name.IndexOfAny(NotInAFileName) < 0
            && !name.Any(char.IsControl) && name == Path.GetFileName(name);
        static readonly char[] NotInAFileName = { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };

        readonly Model _snap, _live;
        readonly ISet<string> _scope;
        readonly List<object> _done = new();
        readonly List<string> _left = new();
        readonly List<RenameRequest> _renames = new();       // 改回去的名稱：保護等級要跟著走

        SnapshotRestore(Model snap, Model live, ISet<string> scope) { _snap = snap; _live = live; _scope = scope; }

        public static Outcome Apply(Model snap, Model live, ISet<string> scope, bool dryRun, string file) {
            var r = new SnapshotRestore(snap, live, scope);
            r.MatchNames();
            if (scope.Contains("columns"))       r.Columns();
            if (scope.Contains("measures"))      r.Measures();
            if (scope.Contains("mquery"))        r.PowerQuery();
            if (scope.Contains("relationships")) r.Relationships();
            if (scope.Contains("expressions"))   r.Expressions();
            return new Outcome(r.Report(dryRun, file), r._renames);
        }

        void Log(string action, string obj, string detail = "") => _done.Add(new { Action = action, Object = obj, Detail = detail });

        static string Of(Table t, string name) => $"'{t.Name}'[{name}]";
        static bool IsAutoDate(Table t) => t.Name.StartsWith("LocalDateTable_") || t.Name.StartsWith("DateTableTemplate_");
        static bool Same(string? a, string? b) => (a ?? "") == (b ?? "");

        /// <summary>兩邊都還在的資料表。</summary>
        IEnumerable<(Table Snap, Table Live)> Pairs() {
            foreach (var s in _snap.Tables.ToList())
                if (_live.Tables.Find(s.Name) is Table l) yield return (s, l);
        }

        // ── 名稱 ────────────────────────────────────────────────────

        /// <summary>
        /// 快照之後改過名的物件。公式是用名稱引用的，名稱對不上時，還原回來的公式會是壞的，關聯線也找不到欄位。
        /// 範圍包含資料行時把模型改回原名；不包含時反過來，把快照裡的名稱換成現在的。
        /// </summary>
        void MatchNames() {
            bool back = _scope.Contains("columns");

            void Match(string type, string? table, string then, string now) {
                var req = back || type == "measure" ? new RenameRequest(type, table!, now, then, false) : new RenameRequest(type, table!, then, now, false);
                string name = table == null ? $"'{now}'" : $"'{table}'[{now}]";
                try {
                    ModelOperations.OpRename(back || type == "measure" ? _live : _snap, req);
                } catch (OpException ex) {
                    _left.Add($"{name}：快照當時叫 {then}，改不回去（{ex.Message}）");
                    return;
                }
                if (back || type == "measure") { _renames.Add(req); Log("改回原名", name, $"→ {then}"); }
                else _left.Add($"{name}：快照當時叫 {then}，這次的範圍不包含名稱，沒有改回去");
            }

            foreach (var s in _snap.Tables.ToList()) {
                if (string.IsNullOrEmpty(s.LineageTag) || _live.Tables.Find(s.Name) != null) continue;
                var l = _live.Tables.FirstOrDefault(t => t.LineageTag == s.LineageTag && _snap.Tables.Find(t.Name) == null);
                if (l != null) Match("table", null, s.Name, l.Name);
            }
            foreach (var (s, l) in Pairs().ToList()) {
                foreach (var sc in s.Columns.Where(c => c.Type != ColumnType.RowNumber).ToList()) {
                    if (string.IsNullOrEmpty(sc.LineageTag) || l.Columns.Find(sc.Name) != null) continue;
                    var lc = l.Columns.FirstOrDefault(c => c.LineageTag == sc.LineageTag && s.Columns.Find(c.Name) == null);
                    if (lc != null) Match("column", l.Name, sc.Name, lc.Name);
                }
                if (!_scope.Contains("measures")) continue;
                foreach (var sm in s.Measures.ToList()) {
                    if (string.IsNullOrEmpty(sm.LineageTag) || l.Measures.Find(sm.Name) != null) continue;
                    var lm = l.Measures.FirstOrDefault(m => m.LineageTag == sm.LineageTag && s.Measures.Find(m.Name) == null);
                    if (lm != null) Match("measure", l.Name, sm.Name, lm.Name);
                }
            }
            if (_renames.Count == 0) return;

            // 改名會替資料表加上引號。只差引號的公式換回快照的寫法，不算變更
            var original = ModelDax.Slots(_snap).GroupBy(x => x.Path).ToDictionary(g => g.Key, g => g.First().Expression);
            foreach (var slot in ModelDax.Slots(_live))
                if (original.TryGetValue(slot.Path, out var was) && was != slot.Expression && was.Replace("'", "") == slot.Expression.Replace("'", ""))
                    slot.Set(was);
        }

        // ── 資料行 ───────────────────────────────────────────────────

        void Columns() {
            foreach (var (s, l) in Pairs()) {
                foreach (var sc in s.Columns.Where(c => c.Type != ColumnType.RowNumber)) {
                    var lc = l.Columns.Find(sc.Name);
                    if (lc == null && sc is CalculatedColumn gone) {
                        lc = new CalculatedColumn { Name = gone.Name, Expression = gone.Expression, DataType = gone.DataType };
                        l.Columns.Add(lc);
                        Log("新增計算資料行", Of(l, sc.Name));
                    } else if (lc is CalculatedColumn now && sc is CalculatedColumn was
                               && (!Same(now.Expression, was.Expression) || now.IsDataTypeInferred != was.IsDataTypeInferred
                                   || (!was.IsDataTypeInferred && now.DataType != was.DataType))) {
                        now.Expression = was.Expression;
                        if (now.DataType != was.DataType)                     now.DataType = was.DataType;
                        if (now.IsDataTypeInferred != was.IsDataTypeInferred) now.IsDataTypeInferred = was.IsDataTypeInferred;
                        Log("還原計算資料行公式", Of(l, sc.Name));
                    }
                    if (lc == null) { if (s.CalculationGroup == null) _left.Add($"{Of(l, sc.Name)}：來源資料行不見了，由 Power Query 決定，還原補不回來"); }
                }
                // 屬性等整張表的資料行都在了再還原：排序依據可能指向後面才補回來的資料行
                foreach (var sc in s.Columns.Where(c => c.Type != ColumnType.RowNumber))
                    if (l.Columns.Find(sc.Name) is Column lc && Look(sc, lc)) Log("還原資料行屬性", Of(l, sc.Name));
                foreach (var lc in l.Columns.Where(c => c.Type != ColumnType.RowNumber && s.Columns.Find(c.Name) == null))
                    _left.Add($"{Of(l, lc.Name)}：快照之後新增的{(lc is CalculatedColumn ? "計算" : "來源")}資料行，沒有刪除");
            }
        }

        static bool Look(Column was, Column now) {
            bool changed = false;
            void Set<T>(T a, T b, Action<T> set) { if (!EqualityComparer<T>.Default.Equals(a, b)) { set(a); changed = true; } }
            Set(was.FormatString ?? "",  now.FormatString ?? "",  v => now.FormatString = v);
            Set(was.DisplayFolder ?? "", now.DisplayFolder ?? "", v => now.DisplayFolder = v);
            Set(was.Description ?? "",   now.Description ?? "",   v => now.Description = v);
            Set(was.DataCategory ?? "",  now.DataCategory ?? "",  v => now.DataCategory = v);
            Set(was.IsHidden,            now.IsHidden,            v => now.IsHidden = v);
            Set(was.SummarizeBy,         now.SummarizeBy,         v => now.SummarizeBy = v);
            Set(was.SortByColumn?.Name ?? "", now.SortByColumn?.Name ?? "", v => now.SortByColumn = v == "" ? null : now.Table.Columns.Find(v));
            return changed;
        }

        // ── 量值 ────────────────────────────────────────────────────

        void Measures() {
            foreach (var (s, l) in Pairs()) {
                foreach (var sm in s.Measures) {
                    var lm = l.Measures.Find(sm.Name);
                    if (lm != null) {
                        if (Restore(sm, lm)) Log("還原量值", Of(l, sm.Name));
                        continue;
                    }
                    // 快照之後搬到別張表：名稱在整個模型只能有一個，先從那裡拿掉
                    var elsewhere = _live.Tables.FirstOrDefault(t => t.Measures.Find(sm.Name) != null);
                    elsewhere?.Measures.Remove(sm.Name);
                    var copy = sm.Clone();
                    copy.LineageTag = null;
                    copy.SourceLineageTag = null;
                    l.Measures.Add(copy);
                    Log(elsewhere == null ? "新增量值" : "搬回量值", Of(l, sm.Name), elsewhere == null ? "" : $"從 '{elsewhere.Name}'");
                }
            }
            foreach (var (s, l) in Pairs())
                foreach (var lm in l.Measures.Where(m => s.Measures.Find(m.Name) == null).ToList()) {
                    l.Measures.Remove(lm);
                    Log("刪除量值(快照中不存在)", Of(l, lm.Name));
                }
        }

        static string KpiText(KPI? k) => k == null ? "" : string.Join("\n", k.TargetExpression, k.TargetFormatString, k.TargetDescription,
            k.StatusExpression, k.StatusGraphic, k.StatusDescription, k.TrendExpression, k.TrendGraphic, k.TrendDescription, k.Description);

        static bool Restore(Measure was, Measure now) {
            bool changed = false;
            void Set<T>(T a, T b, Action<T> set) { if (!EqualityComparer<T>.Default.Equals(a, b)) { set(a); changed = true; } }
            Set(was.Expression ?? "",    now.Expression ?? "",    v => now.Expression = v);
            Set(was.FormatString ?? "",  now.FormatString ?? "",  v => now.FormatString = v);
            Set(was.Description ?? "",   now.Description ?? "",   v => now.Description = v);
            Set(was.DisplayFolder ?? "", now.DisplayFolder ?? "", v => now.DisplayFolder = v);
            Set(was.IsHidden,            now.IsHidden,            v => now.IsHidden = v);
            Set(was.FormatStringDefinition?.Expression, now.FormatStringDefinition?.Expression,
                v => now.FormatStringDefinition = v == null ? null : new FormatStringDefinition { Expression = v });
            Set(was.DetailRowsDefinition?.Expression, now.DetailRowsDefinition?.Expression,
                v => now.DetailRowsDefinition = v == null ? null : new DetailRowsDefinition { Expression = v });
            Set(KpiText(was.KPI), KpiText(now.KPI), _ => now.KPI = was.KPI?.Clone());
            return changed;
        }

        // ── Power Query ─────────────────────────────────────────────

        void PowerQuery() {
            foreach (var (s, l) in Pairs()) {
                var then = s.Partitions.Where(p => p.Source is MPartitionSource).ToList();
                var now  = l.Partitions.Where(p => p.Source is MPartitionSource).ToList();
                foreach (var sp in then) {
                    var lp = now.FirstOrDefault(p => p.Name == sp.Name) ?? (then.Count == 1 && now.Count == 1 ? now[0] : null);
                    if (lp == null) { _left.Add($"'{l.Name}'：找不到對應的 M 分割區 {sp.Name}"); continue; }
                    string m = ((MPartitionSource)sp.Source).Expression;
                    if (((MPartitionSource)lp.Source).Expression == m) continue;
                    ((MPartitionSource)lp.Source).Expression = m;
                    Log("還原 M 腳本", $"'{l.Name}'", "還原後需要 /api/refresh 才會生效");
                }
            }
        }

        void Expressions() {
            foreach (var se in _snap.Expressions) {
                var le = _live.Expressions.Find(se.Name);
                if (le == null) {
                    _live.Expressions.Add(new NamedExpression { Name = se.Name, Kind = se.Kind, Expression = se.Expression, Description = se.Description });
                    Log("新增共用運算式", se.Name);
                } else if (!Same(le.Expression, se.Expression) || !Same(le.Description, se.Description)) {
                    le.Expression = se.Expression;
                    le.Description = se.Description;
                    Log("還原共用運算式", se.Name);
                }
            }
            foreach (var le in _live.Expressions.Where(e => _snap.Expressions.Find(e.Name) == null).ToList()) {
                _live.Expressions.Remove(le);
                Log("刪除共用運算式(快照中不存在)", le.Name);
            }
        }

        // ── 關聯線 ───────────────────────────────────────────────────

        static string Line(SingleColumnRelationship r) => $"{Of(r.FromTable, r.FromColumn.Name)} → {Of(r.ToTable, r.ToColumn.Name)}";

        void Relationships() {
            var then = _snap.Relationships.OfType<SingleColumnRelationship>().ToList();
            var now  = _live.Relationships.OfType<SingleColumnRelationship>().GroupBy(Line).ToDictionary(g => g.Key, g => g.First());

            // 先刪再加：同一組資料表之間不能同時有兩條啟用的關聯
            foreach (var (line, lr) in now.Where(x => !then.Any(r => Line(r) == x.Key))) {
                bool known = _snap.Tables.Find(lr.FromTable.Name)?.Columns.Find(lr.FromColumn.Name) != null
                          && _snap.Tables.Find(lr.ToTable.Name)?.Columns.Find(lr.ToColumn.Name) != null;
                if (!known) { _left.Add($"關聯 {line}：接到快照之後才有的資料行，沒有刪除"); continue; }
                _live.Relationships.Remove(lr);
                Log("刪除關聯(快照中不存在)", line);
            }
            foreach (var sr in then) {
                if (now.TryGetValue(Line(sr), out var lr)) {
                    if (lr.IsActive == sr.IsActive && lr.CrossFilteringBehavior == sr.CrossFilteringBehavior
                        && lr.FromCardinality == sr.FromCardinality && lr.ToCardinality == sr.ToCardinality) continue;
                    lr.FromCardinality        = sr.FromCardinality;
                    lr.ToCardinality          = sr.ToCardinality;
                    lr.CrossFilteringBehavior = sr.CrossFilteringBehavior;
                    lr.IsActive               = sr.IsActive;
                    Log("還原關聯設定", Line(sr));
                    continue;
                }
                var from = _live.Tables.Find(sr.FromTable.Name)?.Columns.Find(sr.FromColumn.Name);
                var to   = _live.Tables.Find(sr.ToTable.Name)?.Columns.Find(sr.ToColumn.Name);
                if (from == null || to == null) { _left.Add($"關聯 {Line(sr)}：有一端的資料行已經不在，加不回來"); continue; }
                _live.Relationships.Add(new SingleColumnRelationship {
                    Name = Guid.NewGuid().ToString(), FromColumn = from, ToColumn = to,
                    FromCardinality = sr.FromCardinality, ToCardinality = sr.ToCardinality,
                    CrossFilteringBehavior = sr.CrossFilteringBehavior, IsActive = sr.IsActive });
                Log("新增關聯", Line(sr));
            }
        }

        // ── 沒有還原的東西 ─────────────────────────────────────────────

        /// <summary>比對兩邊同一類物件的內容，把新增、刪除與改過的列進 _left。</summary>
        void Compare(Dictionary<string, string> then, Dictionary<string, string> now) {
            foreach (var name in now.Keys.Where(k => !then.ContainsKey(k)))  _left.Add($"{name}：快照之後新增的，沒有刪除");
            foreach (var name in then.Keys.Where(k => !now.ContainsKey(k)))  _left.Add($"{name}：快照之後被刪除，要重新建立");
            foreach (var name in then.Keys.Where(k => now.TryGetValue(k, out var v) && v != then[k])) _left.Add($"{name}：快照之後改過，沒有還原");
        }

        static Dictionary<string, string> Roles(Model m) => m.Roles.ToDictionary(r => $"角色 [{r.Name}]", r =>
            r.ModelPermission + "\n" + string.Join("\n", r.TablePermissions.Select(p => p.Table.Name + "\t" + p.FilterExpression).OrderBy(x => x, StringComparer.Ordinal)));

        static Dictionary<string, string> Functions(Model m) => m.Functions.ToDictionary(f => $"函式 {f.Name}", f => f.Expression ?? "");

        object Report(bool dryRun, string file) {
            var added = _live.Tables.Where(t => _snap.Tables.Find(t.Name) == null && !IsAutoDate(t)).ToList();
            foreach (var t in added) _left.Add($"'{t.Name}'：快照之後新增的資料表，沒有刪除");
            foreach (var t in _snap.Tables.Where(t => _live.Tables.Find(t.Name) == null && !IsAutoDate(t))) _left.Add($"'{t.Name}'：快照之後被刪除的資料表，要重新建立");
            foreach (var (s, l) in Pairs()) {
                string Content(Table t) => string.Join("\n", ModelDax.Slots(t).Where(x => x.Kind.StartsWith("Calculat") && x.Kind != "CalculatedColumn").Select(x => x.Path + "\t" + x.Expression));
                if (Content(s) != Content(l)) _left.Add($"'{l.Name}'：{(l.CalculationGroup != null ? "計算項目" : "計算表的公式")}在快照之後改過，沒有還原");
            }
            Compare(Roles(_snap), Roles(_live));
            Compare(Functions(_snap), Functions(_live));
            bool implicitChanged = _live.DiscourageImplicitMeasures != _snap.DiscourageImplicitMeasures;
            if (implicitChanged) _left.Add($"模型屬性 DiscourageImplicitMeasures：目前是 {_live.DiscourageImplicitMeasures}，快照是 {_snap.DiscourageImplicitMeasures}");

            return new {
                message     = (dryRun ? $"DryRun 完成，未寫入任何變更（會套用 {_done.Count} 項）" : $"還原完成，共套用 {_done.Count} 項變更")
                              + (_left.Count > 0 ? $"；⚠️ 另有 {_left.Count} 項沒有還原，請見 Uncovered.Items" : ""),
                Snapshot    = file,
                DryRun      = dryRun,
                Scope       = _scope.ToList(),
                ChangeCount = _done.Count,
                Changes     = _done,
                Uncovered   = new {
                    Items = _left,
                    NewTablesNotRemoved = added.Select(t => new { Table = t.Name, Measures = t.Measures.Count, IsCalculationGroup = t.CalculationGroup != null }).ToList(),
                    NewRolesNotRemoved  = _live.Roles.Where(r => _snap.Roles.Find(r.Name) == null).Select(r => r.Name).ToList(),
                    DiscourageImplicitMeasuresDiffers = implicitChanged ? $"目前={_live.DiscourageImplicitMeasures}，快照={_snap.DiscourageImplicitMeasures}" : null,
                    Note = "還原不會新增或刪除資料表與角色，也不會改模型層級屬性 —— 請用 Remove-PbiTable / Remove-PbiRole / Set-PbiModelProps 自行處理。"
                }
            };
        }
    }
}
