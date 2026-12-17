using System.Text.RegularExpressions;

namespace PBIBridgeCSharp {

        /// <summary>/api/dmv 在資料保護啟用時的判定。</summary>
        public static class DmvGuard {
        // 資料保護啟用時 /api/dmv 可以查的系統檢視：只有模型的中繼資料與儲存統計，沒有任何一個會回傳欄位內容。
        public static readonly HashSet<string> AllowedDmvViews = new(StringComparer.OrdinalIgnoreCase) {
            "TMSCHEMA_MODEL", "TMSCHEMA_TABLES", "TMSCHEMA_COLUMNS", "TMSCHEMA_MEASURES", "TMSCHEMA_RELATIONSHIPS",
            "TMSCHEMA_HIERARCHIES", "TMSCHEMA_LEVELS", "TMSCHEMA_ROLES", "TMSCHEMA_TABLE_PERMISSIONS",
            "TMSCHEMA_CALCULATION_GROUPS", "TMSCHEMA_CALCULATION_ITEMS", "TMSCHEMA_PERSPECTIVES",
            "TMSCHEMA_TABLE_STORAGES", "TMSCHEMA_COLUMN_STORAGES", "TMSCHEMA_PARTITION_STORAGES",
            "TMSCHEMA_SEGMENT_STORAGES", "TMSCHEMA_SEGMENTS",
            "DISCOVER_STORAGE_TABLES", "DISCOVER_STORAGE_TABLE_COLUMNS", "DISCOVER_STORAGE_TABLE_COLUMN_SEGMENTS",
            "DISCOVER_OBJECT_MEMORY_USAGE", "DBSCHEMA_CATALOGS"
        };


        /// <summary>
        /// 這句 DMV 查詢能不能執行。plain：寫法是不是認得出來的單一來源；refused：不在允許清單內的檢視。
        /// head 是去掉開頭註解之後的查詢，query 是原文。
        /// </summary>
        public static bool CheckDmv(string head, string query, out bool plain, out List<string> refused) {
                    refused = new List<string>();
                    // 只認一種寫法：SELECT <欄位清單> FROM $SYSTEM.<檢視> [WHERE … | ORDER BY …]，而且整句只有一個來源。
                    // 白名單是照「認得出來的檢視名稱」比對的 —— $SYSTEM.[名稱]、[$SYSTEM].[名稱]、第二個來源、子查詢
                    // 這些寫法只要有一種引擎接受而這裡沒認出來，就等於白名單外的檢視照樣查得到。認不出來的一律不收。
                    plain = Regex.IsMatch(head.Trim().TrimEnd(';').TrimEnd(),
                        @"^SELECT\s+(?:DISTINCT\s+)?(?:TOP\s+\d+\s+)?[\w\s,\*\[\]\.]+?\s+FROM\s+\$SYSTEM\.[A-Za-z0-9_]+\s*(?:$|(?:WHERE|ORDER\s+BY)\b[\s\S]*$)",
                        RegexOptions.IgnoreCase)
                        && Regex.Matches(head, @"\$\s*SYSTEM", RegexOptions.IgnoreCase).Count == 1
                        && Regex.Matches(head, @"\bFROM\b", RegexOptions.IgnoreCase).Count == 1
                        && head.IndexOf("$SYSTEM", StringComparison.OrdinalIgnoreCase) >= 0
                        && string.Equals(head.Trim(), query.Trim(), StringComparison.Ordinal);      // 前面不能夾註解
                    if (!plain) return false;
                    var views = Regex.Matches(head, @"\$SYSTEM\.([A-Za-z0-9_]+)", RegexOptions.IgnoreCase)
                                     .Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToList();
                    refused = views.Where(v => !AllowedDmvViews.Contains(v)).ToList();
                    return refused.Count == 0;
        }
        }
}
