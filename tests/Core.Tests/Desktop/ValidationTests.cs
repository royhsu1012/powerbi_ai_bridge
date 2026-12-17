using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>健檢的建議會被拿來決定刪什麼，所以「沒用到」不能誤報。</summary>
public class ValidationTests {
    static System.Text.Json.JsonElement Findings(Model model) =>
        System.Text.Json.JsonSerializer.SerializeToElement(ModelValidation.ValidateModel(model)).GetProperty("Findings");

    static string[] Unused(Model model) =>
        Findings(model).GetProperty("PossiblyUnusedColumns").EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void ColumnsUsedAnywhereInTheModelAreNotReportedAsUnused() {
        var model = SampleModel.Create();
        Assert.Contains("'Sales'[qty]", Unused(model));

        void IsUsedAfter(string column, Action<Model> use) {
            var m = SampleModel.Create();
            use(m);
            Assert.DoesNotContain(column, Unused(m));
        }
        IsUsedAfter("'Sales'[qty]", m => m.AddMeasure("x", "SUM(Sales[QTY])"));
        IsUsedAfter("'Customer's'[a]b]", m => m.AddMeasure("x", "MAX('Customer''s'[a]]b])"));
        IsUsedAfter("'Sales'[qty]", m => m.Tables["Sales"].Measures[0].FormatStringDefinition = new FormatStringDefinition { Expression = "IF(MAX(Sales[qty]) > 1, \"0\")" });
        IsUsedAfter("'Sales'[qty]", m => m.Tables["Sales"].Measures[0].DetailRowsDefinition = new DetailRowsDefinition { Expression = "VALUES(Sales[qty])" });
        IsUsedAfter("'Sales'[qty]", m => m.Functions.Add(new Function { Name = "F", Expression = "() => MAX(Sales[qty])" }));
        IsUsedAfter("'Sales'[qty]", m => {
            var h = new Hierarchy { Name = "h" };
            h.Levels.Add(new Level { Name = "l", Ordinal = 0, Column = m.Tables["Sales"].Columns["qty"] });
            m.Tables["Sales"].Hierarchies.Add(h);
        });
    }

    [Fact]
    public void TheUsualProblemsAreListed() {
        var model = SampleModel.Create();
        model.AddMeasure("same", "1"); model.AddMeasure("same", "2", "Budget");
        model.Do("add-column", new { TableName = "Sales", ColumnName = "share", Expression = "DIVIDE([amount], SUM(Sales[amount]))" });
        model.Do("upsert-relationship", new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date", CrossFilterDirection = "both", IsActive = false });
        var f = Findings(model);
        Assert.Equal(0, f.GetProperty("BrokenObjects").GetArrayLength());
        foreach (var list in new[] { "BiDirectionalRelationships", "InactiveRelationships", "DuplicateMeasureNames", "CalcColumnsUsingAggregation" })
            Assert.Equal((list, 1), (list, f.GetProperty(list).GetArrayLength()));
        Assert.Equal(new[] { "'Sales'[same]", "'Budget'[same]" }, f.GetProperty("MeasuresWithoutFormat").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(new[] { "Budget", "Customer's" }, f.GetProperty("IslandTables").EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>型別轉換失敗時，引擎會把那個轉不過去的值寫進訊息裡。</summary>
    [Fact]
    public void EngineErrorsDoNotCarryColumnContents() {
        var model = DerivationLoader.FromModel(SampleModel.Create());
        Assert.Equal("Cannot convert value '‹已遮蔽›' of type Text to type Number in column 'amount'.",
            ModelValidation.ShownError("Cannot convert value 'Contoso Ltd' of type Text to type Number in column 'amount'.", "VALUE(Sales[customer_id])", model));
        Assert.Equal("The syntax for 'SUMM' is incorrect.",
            ModelValidation.ShownError("The syntax for 'SUMM' is incorrect.", "SUMM(Sales[amount])", model));
    }
}
