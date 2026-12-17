using Level = PBIBridgeCSharp.DataGuard.Level;

namespace PBIBridgeCSharp.Tests;

/// <summary>案例執行時的環境：一個假的模型，加上逐欄設定。不連 Power BI。</summary>
sealed class World {
    public DataGuard.Derivations Model { get; } = new() { NamesLoaded = true, CatalogLoaded = true };
    public Dictionary<string, Level> Levels { get; } = new();

    public World Column(string table, string name, bool numeric = false) {
        if (!Model.Catalog.TryGetValue(table, out var cols))
            Model.Catalog[table] = cols = new(StringComparer.OrdinalIgnoreCase);
        cols[name] = numeric;
        Model.ColumnNames.Add(DataGuard.Norm(name));
        return this;
    }
    public World CalcColumn(string table, string name, string expression) {
        Define(Model.ByToken, name, expression);
        return Column(table, name);
    }
    public World Measure(string name, string expression) {
        Model.MeasureNames.Add(name);
        Define(Model.ByToken, name, expression);
        return this;
    }
    /// <summary>計算表，或計算群組的一個計算項目。</summary>
    public World TableDefinition(string table, string expression) {
        Define(Model.ByTable, table, expression);
        return this;
    }
    /// <summary>模型裡的使用者定義函式。</summary>
    public World Function(string name, string expression) {
        Define(Model.ByFunction, name, expression);
        return this;
    }
    public World Level(string table, string column, Level level) {
        Levels[DataGuard.Policy.Key(table, column)] = level;
        return this;
    }
    static void Define(Dictionary<string, List<string>> map, string name, string expression) {
        if (!map.TryGetValue(name, out var list)) map[name] = list = new();
        list.Add(expression);
    }

    /// <summary>docs/data-protection.md 的例子用的模型。受限的欄位都由通用規則決定。</summary>
    public static World Shop() => new World()
        .Column("Customers", "account name").Column("Customers", "customer_id", numeric: true).Column("Customers", "region")
        .Column("Sales", "product_line").Column("Sales", "quantity", numeric: true).Column("Sales", "amount", numeric: true)
        .Measure("Total Revenue", "SUM(Sales[amount])")
        .Measure("V3_Amt", "SUM(Sales[amount])")
        .Measure("Customer Rank", "RANKX(ALL(Sales[product_line]), [Total Revenue])")
        .Measure("Top Customer", "MAX(Customers[account name])");

    /// <summary>客戶名稱改成「換成代號」的同一個模型。</summary>
    public static World ShopWithCodes() => Shop().Level("Customers", "account name", DataGuard.Level.Pseudonym);

    /// <summary>tools/Test-DataGuard.ps1 寫入型測試建立的暫時資料表。</summary>
    public static World Probe(Level pid = DataGuard.Level.Pseudonym) => new World()
        .Column("probe", "probe_pid").Column("probe", "probe_grp").Column("probe", "probe_val", numeric: true)
        .Level("probe", "probe_pid", pid).Level("probe", "probe_val", DataGuard.Level.AggregateOnly);
}
