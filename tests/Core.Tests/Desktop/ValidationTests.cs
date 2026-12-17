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
            EngineErrors.Mask("Cannot convert value 'Contoso Ltd' of type Text to type Number in column 'amount'.", "VALUE(Sales[customer_id])", model));
        Assert.Equal("The syntax for 'SUMM' is incorrect.",
            EngineErrors.Mask("The syntax for 'SUMM' is incorrect.", "SUMM(Sales[amount])", model));
    }
}

/// <summary>寫入、重新整理與批次失敗時回傳的訊息：留下看得懂的部分，不帶出欄位內容。</summary>
public class EngineErrorTests {
    static string Shown(string message) {
        var model = SampleModel.Create();
        model.AddMeasure("ratio", "DIVIDE([Total Sales Amount], 'missing'[x])");
        return EngineErrors.Shown(new InvalidOperationException(message), model);
    }

    [Theory]
    [InlineData("Column 'customer_id' in Table 'Customer's' contains a duplicate value 'C-001' and this is not allowed.", "C-001")]
    [InlineData("Cannot convert value 'Contoso Ltd' of type Text to type Number.", "Contoso")]
    [InlineData("無法將類型 Text 的值「王小明」轉換為類型 Number。", "王小明")]
    [InlineData("OLE DB or ODBC error: [DataFormat.Error] We couldn't convert to Number.\r\nDetails:\r\n    Contoso Ltd", "Contoso")]
    [InlineData("[DataFormat.Error] 無法轉換為 Number。 詳細資料: Contoso Ltd", "Contoso")]
    public void ContentsAreMasked(string message, string secret) => Assert.DoesNotContain(secret, Shown(message));

    [Fact]
    public void WhatIsNeededToFixTheFormulaStays() {
        Assert.Equal("Cannot find table 'missing'.", Shown("Cannot find table 'missing'."));
        Assert.Contains("'customer_id'", Shown("Column 'customer_id' in Table 'Sales' contains a duplicate value 'C-001'."));
    }

    /// <summary>自己寫的訊息只有名稱與說明，照原文回傳。</summary>
    [Fact]
    public void OurOwnMessagesAreNotChanged() =>
        Assert.Equal("找不到表格: 'x'", EngineErrors.Shown(new OpException("找不到表格: 'x'", 404), SampleModel.Create()));

    /// <summary>模型讀不到時沒有名稱可以比對，引號裡的內容一律遮掉。</summary>
    [Fact]
    public void WithoutAModelEverythingInQuotesIsMasked() =>
        Assert.Equal("value '‹已遮蔽›'", EngineErrors.Shown(new InvalidOperationException("value 'C-001'"), null));
}
