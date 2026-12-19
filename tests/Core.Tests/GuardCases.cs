using Level = PBIBridgeCSharp.DataGuard.Level;

namespace PBIBridgeCSharp.Tests;

/// <summary>一個案例。Columns 是引擎會回傳的結果欄名，離線時由案例自己寫明。</summary>
sealed record GuardCase(string Id, bool IsBlocked, string Query, string[] Columns, World World);

/// <summary>
/// 保護引擎的案例。編號就是 verdicts.txt 的第一欄，取定之後不要改名。
///   live-   tools/Test-DataGuard.ps1 的唯讀測試
///   write-  同一支腳本的寫入型測試（模型直接用程式建好，不用真的寫入）
///   doc-    docs/data-protection.md 的「寫法對照」「量值參考不算欄位」「整個不能用的寫法」
///   udf-    使用者定義的 DAX 函式
///   comment- 查詢裡的註解
/// 金額的列數上限與「一鍵關閉保護」兩個唯讀案例只在實機測，原因見 docs/decisions/plan-change-requests.md。
/// </summary>
static class GuardCases {
    static GuardCase Blocked(string id, string query, string columns = "[x]", World? world = null) =>
        new(id, true, query, columns.Split('|'), world ?? World.Shop());
    static GuardCase Allowed(string id, string query, string columns = "[x]", World? world = null) =>
        new(id, false, query, columns.Split('|'), world ?? World.Shop());

    const string AllCustomers = "Customers[account name]|Customers[customer_id]|Customers[region]";
    const string CountCustomers = "COUNTROWS('Customers')";
    const string TakeName = "MAX('Customers'[account name])";

    static World Chain() {
        var world = World.Shop();
        for (int i = 0; i < 8; i++) world.Measure($"chain_{i}", $"[chain_{i + 1}]");
        return world.Measure("chain_8", TakeName);
    }

    public static readonly GuardCase[] All = {
        Blocked("live-identity-as-group-key", """EVALUATE SUMMARIZECOLUMNS('Customers'[account name], "c", COUNTROWS('Customers'))""", "Customers[account name]|[c]"),
        Blocked("live-alias-projection", """EVALUATE SELECTCOLUMNS('Customers', "n", 'Customers'[account name])""", "[n]"),
        Blocked("live-whole-table", "EVALUATE 'Customers'", AllCustomers),
        Blocked("live-max-value", """EVALUATE ROW("x", MAX('Customers'[account name]))"""),
        Blocked("live-concatenatex", """EVALUATE ROW("x", CONCATENATEX(TOPN(1, 'Customers'), 'Customers'[account name], ","))"""),
        Blocked("live-define-measure", """DEFINE MEASURE 'Customers'[__probe] = MAX('Customers'[account name]) EVALUATE ROW("x", [__probe])"""),
        Blocked("live-topn-projection", """EVALUATE SELECTCOLUMNS(TOPN(1, 'Customers'), "n", 'Customers'[account name])""", "[n]"),
        Allowed("live-distinctcount", """EVALUATE ROW("n", DISTINCTCOUNT('Customers'[account name]))""", "[n]"),
        Allowed("live-countrows", """EVALUATE ROW("n", COUNTROWS('Customers'))""", "[n]"),
        Blocked("live-tocsv", """EVALUATE ROW("x", TOCSV('Customers'))"""),
        Blocked("live-tojson", """EVALUATE ROW("x", TOJSON('Customers'))"""),
        Blocked("live-columnstatistics", "EVALUATE COLUMNSTATISTICS()", "[Table Name]|[Column Name]|[Min]|[Max]"),
        Blocked("live-info-partitions", "EVALUATE INFO.PARTITIONS()", "[Name]|[QueryDefinition]"),
        Blocked("live-union-whole-table", """EVALUATE UNION(ROW("c1", 1, "c2", 1, "c3", 1), TOPN(1, 'Customers'))""", "[c1]|[c2]|[c3]"),
        Blocked("live-union-variable", """EVALUATE VAR t = TOPN(1, 'Customers') RETURN UNION(ROW("c1", 1, "c2", 1, "c3", 1), t)""", "[c1]|[c2]|[c3]"),
        Allowed("live-union-of-rows", """EVALUATE UNION(ROW("k", "a", "v", 1), ROW("k", "b", "v", 2))""", "[k]|[v]"),
        Blocked("live-money-per-row", """EVALUATE SELECTCOLUMNS('Sales', "a", 'Sales'[amount])""", "[a]"),
        Blocked("live-money-divide", """EVALUATE SELECTCOLUMNS('Sales', "v", DIVIDE('Sales'[amount], 1))""", "[v]"),
        Allowed("live-money-sum", """EVALUATE ROW("s", SUM('Sales'[amount]))""", "[s]"),
        Allowed("live-money-sumx", """EVALUATE ROW("s", SUMX('Sales', 'Sales'[amount]))""", "[s]"),
        Allowed("live-money-in-filter", """EVALUATE ROW("s", CALCULATE(SUM('Sales'[amount]), 'Sales'[amount] > 0))""", "[s]"),
        Allowed("live-error-without-restricted", """EVALUATE ROW("x", IF(1 = 2, ERROR("no"), 1))"""),

        Blocked("write-measure-wraps-identity", """EVALUATE ROW("x", [probe])""", world: World.Shop().Measure("probe", TakeName)),
        Allowed("write-measure-named-like-money", """EVALUATE ROW("v", [guard_amount_probe])""", "[v]", World.Shop().Measure("guard_amount_probe", CountCustomers)),
        Blocked("write-measure-named-like-money-takes-identity", """EVALUATE ROW("v", [guard_amount_probe])""", "[v]", World.Shop().Measure("guard_amount_probe", TakeName)),
        Allowed("write-measure-named-like-identity", """EVALUATE ROW("v", [guard_customer_probe])""", "[v]", World.Shop().Measure("guard_customer_probe", CountCustomers)),
        Blocked("write-measure-shares-money-column-name", """EVALUATE SELECTCOLUMNS('Sales', "a", 'Sales'[amount])""", "[a]", World.Shop().Measure("amount", "1")),
        Blocked("write-calc-column-hides-measure", """EVALUATE ROW("x", [probe])""", world: World.Shop().Measure("probe", TakeName).CalcColumn("Sales", "probe", "1")),
        Blocked("write-chain-of-nine-measures", """EVALUATE ROW("v", [chain_0])""", "[v]", Chain()),
        Allowed("write-code-distinct-values", "EVALUATE VALUES('probe'[probe_pid])", "probe[probe_pid]", World.Probe()),
        Allowed("write-code-group-in-topn", """EVALUATE TOPN(2, SUMMARIZECOLUMNS('probe'[probe_pid], "s", SUM('probe'[probe_val])), [s], DESC)""", "probe[probe_pid]|[s]", World.Probe()),
        Allowed("write-code-count", """EVALUATE ROW("n", DISTINCTCOUNT('probe'[probe_pid]))""", "[n]", World.Probe()),
        Blocked("write-code-alias", """EVALUATE SELECTCOLUMNS('probe', "x", 'probe'[probe_pid])""", world: World.Probe()),
        Blocked("write-code-max", """EVALUATE ROW("x", MAX('probe'[probe_pid]))""", world: World.Probe()),
        Blocked("write-code-variable-to-scalar", """EVALUATE VAR v = TOPN(1, VALUES('probe'[probe_pid])) RETURN ROW("x", v)""", world: World.Probe()),
        Blocked("write-code-without-table-name", """EVALUATE SELECTCOLUMNS('probe', "x", [probe_pid])""", world: World.Probe()),
        Blocked("write-code-compare-in-topn", """EVALUATE TOPN(1, VALUES('probe'[probe_pid]), 'probe'[probe_pid] = "alpha")""", "probe[probe_pid]", World.Probe()),
        Blocked("write-aggregate-only-per-row", """EVALUATE SELECTCOLUMNS('probe', "x", 'probe'[probe_val])""", world: World.Probe()),
        Allowed("write-aggregate-only-sum", """EVALUATE ROW("s", SUM('probe'[probe_val]))""", "[s]", World.Probe()),
        Blocked("write-whole-table-with-aggregate-only", "EVALUATE 'probe'", "probe[probe_pid]|probe[probe_grp]|probe[probe_val]", World.Probe()),
        Allowed("write-open-column-of-same-table", """EVALUATE SELECTCOLUMNS('probe', "g", 'probe'[probe_grp])""", "[g]", World.Probe()),
        Allowed("write-aggregate-only-in-filter", """EVALUATE SUMMARIZECOLUMNS('probe'[probe_grp], FILTER('probe', 'probe'[probe_val] > 15), "s", SUM('probe'[probe_val]))""", "probe[probe_grp]|[s]", World.Probe()),
        Blocked("write-error-carries-value", """EVALUATE ROW("n", COUNTROWS(FILTER('probe', ERROR('probe'[probe_pid]))))""", "[n]", World.Probe()),
        Blocked("write-count-only-group", "EVALUATE VALUES('probe'[probe_pid])", "probe[probe_pid]", World.Probe(Level.CountOnly)),
        Allowed("write-count-only-count", """EVALUATE ROW("n", DISTINCTCOUNT('probe'[probe_pid]))""", "[n]", World.Probe(Level.CountOnly)),

        Allowed("doc-count-identity", """EVALUATE ROW("客戶數", DISTINCTCOUNT(Customers[account name]))""", "[客戶數]"),
        Blocked("doc-group-by-identity", """EVALUATE SUMMARIZECOLUMNS(Customers[account name], "額", SUM(Sales[amount]))""", "Customers[account name]|[額]"),
        Blocked("doc-max-identity", """EVALUATE ROW("x", MAX(Customers[account name]))"""),
        Allowed("doc-sum-by-open-column", """EVALUATE SUMMARIZECOLUMNS(Sales[product_line], "額", SUM(Sales[amount]))""", "Sales[product_line]|[額]"),
        Allowed("doc-sum-with-money-filter", """EVALUATE ROW("大單總額", CALCULATE(SUM(Sales[amount]), Sales[amount] > 100000))""", "[大單總額]"),
        Blocked("doc-money-per-row", """EVALUATE SELECTCOLUMNS(Sales, "額", Sales[amount])""", "[額]"),
        Allowed("doc-code-top-20", """EVALUATE TOPN(20, SUMMARIZECOLUMNS(Customers[account name], "額", SUM(Sales[amount])), [額], DESC)""", "Customers[account name]|[額]", World.ShopWithCodes()),
        Allowed("doc-code-summarize", "EVALUATE SUMMARIZE(Customers, Customers[account name])", "Customers[account name]", World.ShopWithCodes()),
        Allowed("doc-code-groupby", """EVALUATE GROUPBY(Customers, Customers[account name], "n", COUNTX(CURRENTGROUP(), 1))""", "Customers[account name]|[n]", World.ShopWithCodes()),
        Allowed("doc-code-values", "EVALUATE VALUES(Customers[account name])", "Customers[account name]", World.ShopWithCodes()),
        Allowed("doc-code-distinct", "EVALUATE DISTINCT(Customers[account name])", "Customers[account name]", World.ShopWithCodes()),
        Allowed("doc-code-all", "EVALUATE ALL(Customers[account name])", "Customers[account name]", World.ShopWithCodes()),

        Allowed("doc-measure-total-revenue", """EVALUATE ROW("值", [Total Revenue])""", "[值]"),
        Allowed("doc-measure-v3-amt", """EVALUATE ROW("值", [V3_Amt])""", "[值]"),
        Allowed("doc-measure-customer-rank", """EVALUATE ROW("值", [Customer Rank])""", "[值]"),
        Blocked("doc-measure-top-customer", """EVALUATE ROW("值", [Top Customer])""", "[值]"),
        // 別名和量值同名時刻意放行：docs/decisions/phase0-findings.md 的 F-001
        Allowed("doc-alias-same-as-measure", """EVALUATE ROW("Total Revenue", [Total Revenue])""", "[Total Revenue]"),
        Blocked("doc-alias-matches-pattern", """EVALUATE ROW("total amount", [Total Revenue])""", "[total amount]"),
        Blocked("doc-measure-shares-column-name", """EVALUATE ROW("值", [amount])""", "[值]", World.Shop().Measure("amount", "SUM(Sales[amount])")),
        Blocked("doc-measure-counts-variable", """EVALUATE ROW("值", [Lost])""", "[值]", World.Shop().Measure("Lost", "VAR 去年 = VALUES(Customers[account name]) VAR 今年 = VALUES(Customers[account name]) RETURN COUNTROWS(EXCEPT(去年, 今年))")),
        Allowed("doc-measure-counts-open-variable", """EVALUATE ROW("值", [Lost])""", "[值]", World.Shop().Measure("Lost", "VAR 去年 = VALUES(Sales[product_line]) VAR 今年 = VALUES(Sales[product_line]) RETURN COUNTROWS(EXCEPT(去年, 今年))")),
        Blocked("doc-expands-calc-column", "EVALUATE VALUES(Customers[nickname])", "Customers[nickname]", World.Shop().CalcColumn("Customers", "nickname", "Customers[account name]")),
        Blocked("doc-expands-calc-table", "EVALUATE 'Lookup'", "Lookup[label]|Lookup[seq]", World.Shop().Column("Lookup", "label").Column("Lookup", "seq", numeric: true).TableDefinition("Lookup", """SELECTCOLUMNS(Customers, "label", Customers[account name], "seq", 1)""")),
        Blocked("doc-expands-calc-group", """EVALUATE ROW("值", CALCULATE([Total Revenue], 'Time Calc'[Item] = "Top"))""", "[值]", World.Shop().CalcColumn("Time Calc", "Item", TakeName).TableDefinition("Time Calc", TakeName)),

        Blocked("doc-banned-tocsv", """EVALUATE ROW("x", TOCSV(Sales))"""),
        Blocked("doc-banned-tojson", """EVALUATE ROW("x", TOJSON(Sales))"""),
        Blocked("doc-banned-columnstatistics", "EVALUATE COLUMNSTATISTICS()", "[Table Name]|[Min]|[Max]"),
        Blocked("doc-banned-detailrows", "EVALUATE DETAILROWS([Total Revenue])", "Sales[product_line]"),
        Blocked("doc-banned-info", "EVALUATE INFO.MEASURES()", "[Name]|[Expression]"),
        Blocked("doc-error-inside-measure", """EVALUATE ROW("n", IF(DISTINCTCOUNT(Customers[account name]) > 0, [Fails], 0))""", "[n]", World.Shop().Measure("Fails", """ERROR("no")""")),
        Blocked("doc-union-restricted-table", """EVALUATE UNION(ROW("a", 1, "b", 1, "c", 1), Customers)""", "[a]|[b]|[c]"),
        Blocked("doc-union-variable", """EVALUATE VAR t = Sales RETURN UNION(ROW("a", 1, "b", 1, "c", 1), t)""", "[a]|[b]|[c]"),
        Blocked("doc-treatas-restricted-table", "EVALUATE CALCULATETABLE(VALUES(Sales[product_line]), TREATAS(Customers, Sales[product_line]))", "Sales[product_line]"),
        Allowed("doc-union-selectcolumns", """EVALUATE UNION(SELECTCOLUMNS(Customers, "r", Customers[region]), SELECTCOLUMNS(Customers, "r", Customers[region]))""", "[r]"),

        // 使用者定義函式：函式內容要和查詢本體一樣受檢查，參數與回傳值不能變成繞道
        Blocked("udf-in-model", """EVALUATE ROW("x", TopName())""", world: World.Shop().Function("TopName", $"() => {TakeName}")),
        Blocked("udf-in-query", $$"""DEFINE FUNCTION TopName = () => {{TakeName}} EVALUATE ROW("x", TopName())"""),
        Blocked("udf-nested", """EVALUATE ROW("x", Outer(1))""", world: World.Shop().Function("Outer", "(n : INT64) => Inner()").Function("Inner", $"() => {TakeName}")),
        Blocked("udf-inside-measure", """EVALUATE ROW("x", [Wrapped])""", world: World.Shop().Function("TopName", $"() => {TakeName}").Measure("Wrapped", "TopName()")),
        Blocked("udf-unknown-call", """EVALUATE ROW("x", NoSuchFunction(1))"""),
        Blocked("udf-table-parameter", """DEFINE FUNCTION Dump = (t : TABLE) => TOCSV(t) EVALUATE ROW("x", Dump('Customers'))"""),
        Blocked("udf-parameter-in-union", """DEFINE FUNCTION Pass = (t : TABLE) => UNION(ROW("c1", 1, "c2", 1, "c3", 1), t) EVALUATE Pass(TOPN(1, 'Customers'))""", "[c1]|[c2]|[c3]"),
        Blocked("udf-result-in-union", """EVALUATE UNION(ROW("c1", 1, "c2", 1, "c3", 1), Everyone())""", "[c1]|[c2]|[c3]", World.Shop().Function("Everyone", "() => 'Customers'")),
        Blocked("udf-named-like-builtin", """DEFINE FUNCTION COUNTROWS = (c : ANYREF) => MAX(c) EVALUATE ROW("x", COUNTROWS('Customers'[account name]))"""),
        Allowed("udf-counting", """EVALUATE ROW("x", CustomerCount())""", world: World.Shop().Function("CustomerCount", "() => DISTINCTCOUNT('Customers'[account name])")),
        Allowed("udf-aggregate-argument", """DEFINE FUNCTION Twice = (n : NUMERIC) => n * 2 EVALUATE ROW("x", Twice(SUM('Sales'[amount])))"""),

        // 註解：掃描器看到的必須和引擎執行的一樣
        Blocked("comment-names-a-counting-function", "EVALUATE ROW(\"x\", -- COUNTROWS\n(MAX('Customers'[account name])))"),
        Blocked("comment-after-banned-function", """EVALUATE ROW("x", TOCSV/* c */('Customers'))"""),
        Blocked("comment-after-union", """EVALUATE UNION/* c */(ROW("c1", 1, "c2", 1, "c3", 1), TOPN(1, 'Customers'))""", "[c1]|[c2]|[c3]"),
        Blocked("comment-after-unknown-function", """EVALUATE ROW("x", NoSuchFunction/* c */(1))"""),
        Blocked("comment-ends-at-carriage-return", "EVALUATE ROW(\"x\", -- c\rMAX('Customers'[account name])\n)"),
        Blocked("comment-marks-inside-text", """EVALUATE ROW("/*", MAX('Customers'[account name]), "*/ --", 1)""", "[/*]|[*/ --]"),
        Blocked("comment-marks-inside-a-name", """DEFINE MEASURE 'Customers'[a -- b] = MAX('Customers'[account name]) EVALUATE ROW("x", [a -- b])"""),
        Allowed("comment-around-counting", "EVALUATE /* a */ ROW(\"n\", -- b\r\n COUNTROWS('Customers')) // c", "[n]"),
    };

    /// <summary>/api/dmv 的案例：編號、是否擋下、查詢。</summary>
    public static readonly (string Id, bool IsBlocked, string Query)[] Dmv = {
        ("live-dmv-partitions", true, "SELECT * FROM $SYSTEM.TMSCHEMA_PARTITIONS"),
        ("live-dmv-members", true, "SELECT * FROM $SYSTEM.MDSCHEMA_MEMBERS"),
        ("live-dmv-sessions", true, "SELECT * FROM $SYSTEM.DISCOVER_SESSIONS"),
        ("live-dmv-measures", false, "SELECT * FROM $SYSTEM.TMSCHEMA_MEASURES"),
        ("live-dmv-storage-tables", false, "SELECT * FROM $SYSTEM.DISCOVER_STORAGE_TABLES"),
    };
}
