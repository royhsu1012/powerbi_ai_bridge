namespace PBIBridgeCSharp {

    /// <summary>
    /// 物件改名時，改寫一段 DAX 裡對它的引用。
    ///
    /// 逐字解析而不是用文字取代：字串、註解與別的名稱裡剛好有同一個字時不能動
    /// （把資料表 Sales 改名，不能連 [Total Sales Amount] 一起改）。
    /// DAX 的名稱不分大小寫，所以 sales[Amount] 也算引用。
    /// </summary>
    public static class DaxRename {

        enum Kind { Word, Quoted, Bracket, Symbol }
        readonly record struct Tok(Kind Kind, int Start, int End, string Name);

        // 沒加引號時是語法的一部分，不是資料表：RETURN [x]、DATEADD(…, YEAR)、ORDER BY … DESC
        static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase) {
            "VAR", "RETURN", "DEFINE", "EVALUATE", "MEASURE", "COLUMN", "TABLE", "FUNCTION", "ORDER", "BY", "START", "AT",
            "IN", "NOT", "AND", "OR", "TRUE", "FALSE", "ASC", "DESC", "SKIP", "DENSE", "BLANKS", "DEFAULT", "FIRST", "LAST",
            "YEAR", "QUARTER", "MONTH", "WEEK", "DAY", "HOUR", "MINUTE", "SECOND", "BOTH", "NONE", "ONEWAY",
            "INTEGER", "DOUBLE", "STRING", "BOOLEAN", "CURRENCY", "DATETIME", "KEEP", "REL", "ROWS", "COLUMNS"
        };

        public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static string QuoteTable(string name) => "'" + name.Replace("'", "''") + "'";
        public static string QuoteName(string name)  => "[" + name.Replace("]", "]]") + "]";

        /// <summary>資料表改名。改寫後一律加引號，新名稱有空白或符號也不會出錯。</summary>
        public static string Table(string dax, string old, string neu) =>
            Rewrite(dax, (toks, i) => IsTable(toks, i, old) ? QuoteTable(neu) : null);

        /// <summary>量值改名：沒寫資料表的 [名稱]，以及寫了它所在資料表的 表[名稱]。</summary>
        public static string Measure(string dax, string table, string old, string neu) =>
            Rewrite(dax, (toks, i) => IsReference(toks, i, old, out var owner) && (owner == null || Same(owner, table)) ? QuoteName(neu) : null);

        /// <summary>資料行改名：表[名稱]。沒寫資料表的 [名稱] 指的是不是這一欄，由呼叫端判斷（bare）。</summary>
        public static string Column(string dax, string table, string old, string neu, bool bare) =>
            Rewrite(dax, (toks, i) => IsReference(toks, i, old, out var owner) && (owner == null ? bare : Same(owner, table)) ? QuoteName(neu) : null);

        /// <summary>這段 DAX 有沒有引用這張資料表。</summary>
        public static bool Mentions(string dax, string table) {
            var toks = Scan(dax);
            return Enumerable.Range(0, toks.Count).Any(i => IsTable(toks, i, table));
        }

        static bool IsTable(List<Tok> toks, int i, string name) {
            var t = toks[i];
            if (!Same(t.Name, name)) return false;
            if (t.Kind == Kind.Quoted) return true;
            if (t.Kind != Kind.Word)   return false;
            bool column = i + 1 < toks.Count && toks[i + 1].Kind == Kind.Bracket && toks[i + 1].Start == t.End;
            bool call   = i + 1 < toks.Count && toks[i + 1].Name == "(";
            return column || !(call || Keywords.Contains(t.Name));
        }

        /// <summary>第 i 個字是不是 [name] 這個引用；owner 是寫在前面的資料表，沒寫就是 null。</summary>
        static bool IsReference(List<Tok> toks, int i, string name, out string? owner) {
            owner = null;
            if (toks[i].Kind != Kind.Bracket || !Same(toks[i].Name, name)) return false;
            if (i == 0) return true;
            var p = toks[i - 1];
            if (p.Name == "." && p.Kind == Kind.Symbol) return false;                 // 'Date'[Date].[Year] 的 [Year] 是階層的層級
            if (p.Kind == Kind.Quoted || (p.Kind == Kind.Word && (p.End == toks[i].Start || !Keywords.Contains(p.Name)))) owner = p.Name;
            return true;
        }

        static string Rewrite(string dax, Func<List<Tok>, int, string?> replace) {
            var toks = Scan(dax);
            var sb   = new System.Text.StringBuilder(dax.Length + 16);
            int done = 0;
            for (int i = 0; i < toks.Count; i++) {
                var text = replace(toks, i);
                if (text == null) continue;
                sb.Append(dax, done, toks[i].Start - done).Append(text);
                done = toks[i].End;
            }
            return done == 0 ? dax : sb.Append(dax, done, dax.Length - done).ToString();
        }

        /// <summary>拆成名稱與符號。字串、註解與空白不會出現在結果裡。</summary>
        static List<Tok> Scan(string s) {
            var toks = new List<Tok>();
            int i = 0;
            while (i < s.Length) {
                char c = s[i], next = i + 1 < s.Length ? s[i + 1] : '\0';
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if ((c == '/' && next == '/') || (c == '-' && next == '-')) {
                    while (i < s.Length && s[i] != '\r' && s[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && next == '*') {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? s.Length : end + 2;
                    continue;
                }
                if (c == '"' || c == '\'' || c == '[') {
                    char close = c == '[' ? ']' : c;
                    int j = i + 1;
                    while (j < s.Length && !(s[j] == close && !(j + 1 < s.Length && s[j + 1] == close))) j += s[j] == close ? 2 : 1;
                    if (j >= s.Length) break;                                         // 沒收尾：後面的內容認不得，原樣保留
                    if (c != '"') toks.Add(new Tok(c == '[' ? Kind.Bracket : Kind.Quoted, i, j + 1,
                                                   s.Substring(i + 1, j - i - 1).Replace(new string(close, 2), close.ToString())));
                    i = j + 1;
                    continue;
                }
                if (char.IsLetterOrDigit(c) || c == '_') {
                    int j = i;
                    while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || s[j] == '.')) j++;
                    toks.Add(new Tok(Kind.Word, i, j, s.Substring(i, j - i)));        // 含句點：My.Function 是一個名稱
                    i = j;
                    continue;
                }
                toks.Add(new Tok(Kind.Symbol, i, i + 1, c.ToString()));
                i++;
            }
            return toks;
        }
    }
}
