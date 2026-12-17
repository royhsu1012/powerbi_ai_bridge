using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp.Tests;

/// <summary>記憶體裡的假模型。寫入動作只改模型物件，所以不需要 Power BI 也能測。</summary>
static class SampleModel {
    public static Model Create() {
        var db = new Database { Name = "sample", ID = "sample", CompatibilityLevel = 1702, Model = new Model { Name = "Model" } };
        var model = db.Model;

        var sales = DataTable("Sales", ("amount", DataType.Double), ("qty", DataType.Int64), ("customer_id", DataType.String), ("date", DataType.DateTime));
        sales.Columns.Add(new CalculatedColumn { Name = "net", Expression = "[amount] * 0.9" });
        sales.Measures.Add(new Measure { Name = "Total Sales Amount", Expression = "SUM(Sales[amount])", FormatString = "#,0" });
        model.Tables.Add(sales);

        // 另一張表有同名的資料行：沒寫資料表的 [amount] 在這裡指的是它自己的
        var budget = DataTable("Budget", ("amount", DataType.Double), ("date", DataType.DateTime));
        budget.Columns.Add(new CalculatedColumn { Name = "rounded", Expression = "ROUND([amount], 0)" });
        model.Tables.Add(budget);

        model.Tables.Add(DataTable("Customer's", ("customer_id", DataType.String), ("a]b", DataType.String)));
        var date = new Table { Name = "Date" };
        date.Columns.Add(new DataColumn { Name = "Date", DataType = DataType.DateTime, SourceColumn = "Date" });
        date.Partitions.Add(new Partition { Name = "Date", Source = new CalculatedPartitionSource { Expression = "CALENDAR(MIN(Sales[date]), MAX(Sales[date]))" } });
        model.Tables.Add(date);
        return model;
    }

    static Table DataTable(string name, params (string Name, DataType Type)[] columns) {
        var t = new Table { Name = name };
        foreach (var c in columns) t.Columns.Add(new DataColumn { Name = c.Name, DataType = c.Type, SourceColumn = c.Name });
        t.Partitions.Add(new Partition { Name = name, Source = new MPartitionSource { Expression = "let Source = 1 in Source" } });
        return t;
    }

    /// <summary>和批次端點走同一條路：操作名稱加上 JSON 參數。</summary>
    public static object Do(this Model model, string op, object args) =>
        ModelOperations.DispatchOp(model, op, System.Text.Json.JsonSerializer.SerializeToElement(args));

    public static void AddMeasure(this Model model, string name, string expression, string table = "Sales") =>
        model.Tables[table].Measures.Add(new Measure { Name = name, Expression = expression });

    /// <summary>整個模型的定義，用來確認「什麼都沒變」。</summary>
    public static string Snapshot(this Model model) => JsonSerializer.SerializeDatabase((Database)model.Database);

    public static string Formula(this Model model, string name) =>
        model.Tables.SelectMany(t => t.Measures).Single(m => m.Name == name).Expression;
}
