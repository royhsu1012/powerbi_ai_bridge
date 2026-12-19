using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>改名要連同公式裡的引用一起改：漏改會留下壞掉的公式，多改會改到不相干的東西。</summary>
public class RenameTests {
    static string After(string type, string? table, string old, string neu, string formula) {
        var model = SampleModel.Create();
        model.AddMeasure("probe", formula);
        model.Do("rename", new { ObjectType = type, TableName = table, OldName = old, NewName = neu });
        return model.Formula("probe");
    }

    [Theory]
    [InlineData("SUM(Sales[amount])",                         "SUM('Orders'[amount])")]
    [InlineData("SUM('Sales'[amount])",                       "SUM('Orders'[amount])")]
    [InlineData("SUM(sales[amount])",                         "SUM('Orders'[amount])")]
    [InlineData("COUNTROWS(Sales)",                           "COUNTROWS('Orders')")]
    [InlineData("[Total Sales Amount] * 2",                   "[Total Sales Amount] * 2")]
    [InlineData("\"Sales by region\"",                        "\"Sales by region\"")]
    [InlineData("1 -- Sales is the fact table\n+ 1",          "1 -- Sales is the fact table\n+ 1")]
    [InlineData("1 /* 'Sales' */",                            "1 /* 'Sales' */")]
    [InlineData("Sales.Tax(1)",                               "Sales.Tax(1)")]
    [InlineData("COUNTROWS(SalesPlan)",                       "COUNTROWS(SalesPlan)")]
    public void Table(string before, string after) => Assert.Equal(after, After("table", null, "Sales", "Orders", before));

    [Fact]
    public void TableNamesWithQuotesAreEscaped() {
        Assert.Equal("COUNTROWS('Client''s')", After("table", null, "Customer's", "Client's", "COUNTROWS('Customer''s')"));
        Assert.Equal("COUNTROWS('US$0')",      After("table", null, "Sales", "US$0", "COUNTROWS(Sales)"));
    }

    [Theory]
    [InlineData("[Total Sales Amount] + 1",                   "[Revenue] + 1")]
    [InlineData("[total sales amount] + 1",                   "[Revenue] + 1")]
    [InlineData("Sales[Total Sales Amount] + 1",              "Sales[Revenue] + 1")]
    [InlineData("\"[Total Sales Amount]\"",                   "\"[Total Sales Amount]\"")]
    [InlineData("VAR x = 1\nRETURN\n    [Total Sales Amount]", "VAR x = 1\nRETURN\n    [Revenue]")]
    public void Measure(string before, string after) => Assert.Equal(after, After("measure", "Sales", "Total Sales Amount", "Revenue", before));

    [Fact]
    public void MeasureNamesAreEscaped() =>
        Assert.Equal("[Rev]] $1] + 1", After("measure", "Sales", "Total Sales Amount", "Rev] $1", "[Total Sales Amount] + 1"));

    [Theory]
    [InlineData("SUM(Sales[amount])",                         "SUM(Sales[value])")]
    [InlineData("SUM(sales[Amount])",                         "SUM(sales[value])")]
    [InlineData("SUM('Sales'[amount])",                       "SUM('Sales'[value])")]
    [InlineData("SUM(Sales [amount])",                        "SUM(Sales [value])")]
    [InlineData("SUMX(Sales, [amount] * Sales[qty])",         "SUMX(Sales, [value] * Sales[qty])")]
    [InlineData("SUM(Budget[amount])",                        "SUM(Budget[amount])")]
    [InlineData("SUMX(Budget, [amount])",                     "SUMX(Budget, [amount])")]
    [InlineData("\"Sales[amount]\"",                          "\"Sales[amount]\"")]
    public void Column(string before, string after) => Assert.Equal(after, After("column", "Sales", "amount", "value", before));

    [Fact]
    public void ColumnNamesAreEscaped() =>
        Assert.Equal("MAX('Customer''s'[c]]d])", After("column", "Customer's", "a]b", "c]d", "MAX('Customer''s'[a]]b])"));

    [Fact]
    public void DateHierarchyLevelsAreNotColumns() =>
        Assert.Equal("MAX('Date'[Date].[Date])".Replace("[Date].", "[Day]."), After("column", "Date", "Date", "Day", "MAX('Date'[Date].[Date])"));

    [Fact]
    public void ColumnReferencesWithoutATableFollowTheTableTheyAreWrittenIn() {
        var model = SampleModel.Create();
        model.Do("rename", new { ObjectType = "column", TableName = "Sales", OldName = "amount", NewName = "value" });
        Assert.Equal("[value] * 0.9",      ((CalculatedColumn)model.Tables["Sales"].Columns["net"]).Expression);
        Assert.Equal("ROUND([amount], 0)", ((CalculatedColumn)model.Tables["Budget"].Columns["rounded"]).Expression);
    }

    [Fact]
    public void EveryPlaceThatHoldsDaxIsRewritten() {
        var model = SampleModel.Create();
        var m = model.Tables["Sales"].Measures["Total Sales Amount"];
        m.FormatStringDefinition = new FormatStringDefinition { Expression = "IF(SUM(Sales[amount]) > 1, \"0\", \"0.0\")" };
        m.DetailRowsDefinition   = new DetailRowsDefinition { Expression = "SELECTCOLUMNS(Sales, \"a\", Sales[amount])" };
        m.KPI = new KPI { TargetExpression = "MAX(Sales[amount])", StatusExpression = "MIN(Sales[amount])", TrendExpression = "AVERAGE(Sales[amount])" };
        model.Tables["Sales"].DefaultDetailRowsDefinition = new DetailRowsDefinition { Expression = "TOPN(1, Sales, Sales[amount])" };
        model.Functions.Add(new Function { Name = "Biggest", Expression = "() => MAX(Sales[amount])" });
        model.Do("upsert-role", new { RoleName = "r", TablePermissions = new[] { new { TableName = "Sales", FilterExpression = "[amount] > 1" } } });
        model.Do("upsert-calc-group", new { TableName = "Time", DiscourageImplicitMeasures = true });
        model.Do("upsert-calc-item", new { TableName = "Time", ItemName = "i", Expression = "MAX(Sales[amount])", FormatStringExpression = "MIN(Sales[amount])" });

        model.Do("rename", new { ObjectType = "column", TableName = "Sales", OldName = "amount", NewName = "value" });

        string everything = model.Snapshot();
        Assert.DoesNotContain("Sales[amount]", everything);
        Assert.Equal("[value] > 1", model.Roles["r"].TablePermissions["Sales"].FilterExpression);
        Assert.Equal("() => MAX(Sales[value])", model.Functions["Biggest"].Expression);
    }

    [Fact]
    public void DryRunChangesNothing() {
        var model = SampleModel.Create();
        string before = model.Snapshot();
        dynamic report = model.Do("rename", new { ObjectType = "table", OldName = "Sales", NewName = "Orders", DryRun = true });
        Assert.Equal(before, model.Snapshot());
        Assert.Equal(2, (int)report.GetType().GetProperty("RewriteCount")!.GetValue(report));      // 一個量值、一張計算表
    }

    [Fact]
    public void NamesAlreadyInUseAreRefused() {
        var model = SampleModel.Create();
        model.AddMeasure("Other", "1", "Budget");
        Assert.Throws<OpException>(() => model.Do("rename", new { ObjectType = "measure", TableName = "Sales", OldName = "Total Sales Amount", NewName = "Other" }));
        Assert.Throws<OpException>(() => model.Do("rename", new { ObjectType = "column", TableName = "Sales", OldName = "amount", NewName = "qty" }));
        Assert.Throws<OpException>(() => model.Do("rename", new { ObjectType = "table", OldName = "Sales", NewName = "Budget" }));
    }
}

public class RenameMessageTests {
    static string Message(object args) =>
        System.Text.Json.JsonSerializer.SerializeToElement(SampleModel.Create().Do("rename", args)).GetProperty("message").GetString()!;

    /// <summary>訊息裡的新名稱照 DAX 的寫法，資料表不能寫成中括號（那是資料行與量值）。</summary>
    [Fact]
    public void TheNewNameIsWrittenTheWayDaxWritesIt() {
        Assert.Contains("→ 'Orders'", Message(new { ObjectType = "table", OldName = "Sales", NewName = "Orders" }));
        Assert.Contains("→ [day]", Message(new { ObjectType = "column", TableName = "Sales", OldName = "date", NewName = "day" }));
    }
}
