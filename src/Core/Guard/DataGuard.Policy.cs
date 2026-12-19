namespace PBIBridgeCSharp {

        public static partial class DataGuard {

            /// <summary>
            /// 這次查詢適用的保護規則：這個模型的逐欄設定 ＞ 通用樣式（appsettings.json）＞ 開放。
            /// </summary>
            public sealed class Policy {
                readonly Dictionary<string, Level> _explicit;
                readonly Derivations? _model;

                /// <summary>
                /// 使用者在儀表板把這個模型的保護整個關掉了（全開放）：每一欄都當成「開放」，逐欄設定與通用規則暫停生效。
                /// 只影響欄位等級 —— 列數上限、整個不能用的寫法（TOCSV、INFO.*）、DMV 白名單照舊。
                /// 逐欄設定還留在設定檔裡，恢復保護時原樣回來（見 ProtectionStore.Match.AllOpen）。
                /// </summary>
                public bool AllOpen { get; }

                public Policy(Dictionary<string, Level>? explicitLevels, Derivations? model, bool allOpen = false) {
                    _explicit = explicitLevels ?? new Dictionary<string, Level>();
                    _model    = model;
                    AllOpen   = allOpen;
                }

                public static string Key(string table, string column) =>
                    table.Trim().ToUpperInvariant() + "\u0001" + column.Trim().ToUpperInvariant();

                /// <summary>
                /// 通用樣式給這個欄名的等級。numeric：已知是數值欄位 true、已知不是 false、不知道（別名）null。
                /// 金額樣式只對數值欄位給「只能彙總」—— 文字欄位的 MAX / MIN 回傳的是一個真實的值，不是統計量，
                /// 所以名稱像金額的文字欄位（amount_note 之類）歸到「只能計數」。
                /// </summary>
                public static Level PatternLevel(string column, bool? numeric, out string? rule) {
                    if (Matches(column, AllowColumns, out rule)) return Level.Open;
                    if (Matches(column, DenyColumns,  out rule)) return Level.CountOnly;
                    if (Matches(column, MoneyColumns, out rule)) return numeric == false ? Level.CountOnly : Level.AggregateOnly;
                    rule = null;
                    return Level.Open;
                }

                bool? IsNumeric(string table, string column) =>
                    _model != null && _model.Catalog.TryGetValue(table, out var cols) && cols.TryGetValue(column, out var n) ? n : null;

                /// <summary>模型裡的某一欄的等級，以及這個等級是誰決定的（全開放時 source 是 allOpen）。</summary>
                public Level OfColumn(string table, string column, out string source, out string? rule) {
                    if (AllOpen) { source = "allOpen"; rule = null; return Level.Open; }
                    return UnderlyingOfColumn(table, column, out source, out rule);
                }
                public Level OfColumn(string table, string column) => OfColumn(table, column, out _, out _);

                /// <summary>不管全開放的旗標，這一欄照逐欄設定與通用規則算出來的等級 —— 恢復保護之後會回到的等級。</summary>
                public Level UnderlyingOfColumn(string table, string column, out string source, out string? rule) {
                    bool? numeric = IsNumeric(table, column);
                    if (_explicit.TryGetValue(Key(table, column), out var set)) {
                        source = "explicit"; rule = null;
                        // 設定檔被手動改成「文字欄位只能彙總」的話，照樣當成只能計數（理由同 PatternLevel）
                        return set == Level.AggregateOnly && numeric == false ? Level.CountOnly : set;
                    }
                    var level = PatternLevel(column, numeric, out rule);
                    source = rule != null ? "pattern" : "default";
                    return level;
                }

                /// <summary>
                /// 查詢文字或結果欄位裡的一個參考，適用哪個等級。
                ///   · 表名明確、而且那張表真的有這一欄 → 那一欄的等級
                ///   · 沒有表名（或表名不是模型的資料表）→ 所有同名資料行裡最嚴的
                ///   · 模型裡沒有這個欄名（別名、查詢自己定義的欄位）→ 只看通用樣式
                /// </summary>
                public Level Resolve(string? table, string column) {
                    if (AllOpen) return Level.Open;
                    if (_model != null && _model.CatalogLoaded) {
                        if (table != null && _model.Catalog.TryGetValue(table, out var cols) && cols.ContainsKey(column))
                            return OfColumn(table, column);
                        var owners = _model.TablesWithColumn(column);
                        if (owners.Count > 0) return Combine(owners.Select(t => OfColumn(t, column)));
                        return PatternLevel(column, null, out _);
                    }
                    // 欄位目錄讀不到：分不出這個參考是哪張表的欄位 —— 同名的逐欄設定全部算進來取最嚴的。
                    // 逐欄設成「開放」的在這裡不會放寬任何東西（Combine 會略過開放）。
                    var levels = new List<Level> { PatternLevel(column, null, out _) };
                    string suffix = "\u0001" + column.Trim().ToUpperInvariant();
                    foreach (var kv in _explicit)
                        if (kv.Key.EndsWith(suffix, StringComparison.Ordinal)) levels.Add(kv.Value);
                    return Combine(levels);
                }

                /// <summary>這張表有沒有任何一欄不是開放的。</summary>
                public bool HasRestrictedColumn(string table) =>
                    _model != null && _model.Catalog.TryGetValue(table, out var cols)
                    && cols.Keys.Any(c => OfColumn(table, c) != Level.Open);
            }

            // ── 建議 ──────────────────────────────────────────────────────────
            // 給設定畫面的提示：目前是「開放」、但欄名看起來像敏感資料的欄位。
            // 只是提示 —— 不影響查詢的判定，使用者沒按套用就什麼都不會變。
            // 通用樣式（appsettings.json）預設只認得英文；這裡補上中文欄名，讓第一次設定不必從零開始。
            static readonly string[] IdentityWords = {
                "客戶", "顧客", "客人", "公司名", "廠商", "供應商", "經銷", "代理商", "聯絡", "姓名", "人名", "員工",
                "業務員", "業務代表", "業務姓名", "負責人", "窗口", "電話", "手機", "信箱", "郵件", "地址",
                "統編", "統一編號", "身分證", "護照", "帳號", "帳戶",
                "customer", "client", "account", "contact", "partner", "vendor", "supplier", "dealer", "distributor",
                "owner", "person", "employee", "staff", "salesrep", "salesperson", "email", "phone", "mobile", "address", "passport"
            };
            static readonly string[] FreeTextWords = {
                "備註", "註記", "說明", "描述", "意見", "留言", "memo", "comment", "remark", "note", "description"
            };
            static readonly string[] MoneyWords = {
                "金額", "單價", "價格", "售價", "成本", "毛利", "營收", "收入", "薪資", "薪水", "費用",
                "amount", "amt", "price", "revenue", "cost", "margin", "salary", "profit"
            };

            public static Level? Suggest(string column, bool numeric, out string? why) {
                string n = Norm(column);
                foreach (var w in IdentityWords)
                    if (n.Contains(w)) { why = $"欄名有「{w}」，看起來是可以辨識出特定人或公司的資料"; return Level.CountOnly; }
                foreach (var w in FreeTextWords)
                    if (n.Contains(w)) { why = $"欄名有「{w}」，自由填寫的文字裡常夾著姓名與細節"; return Level.CountOnly; }
                if (numeric)
                    foreach (var w in MoneyWords)
                        if (n.Contains(w)) { why = $"欄名有「{w}」，看起來是金額"; return Level.AggregateOnly; }
                why = null;
                return null;
            }
        }
}
