using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>寫入動作：該改的有改、沒指定的不動、失敗時模型維持原狀。</summary>
public class WriteTests {
    static void RefusesAndChangesNothing(Model model, string op, object args) {
        string before = model.Snapshot();
        Assert.Throws<OpException>(() => model.Do(op, args));
        Assert.Equal(before, model.Snapshot());
    }

    [Fact]
    public void MeasureIsCreatedThenUpdatedWithoutLosingWhatWasNotGiven() {
        var model = SampleModel.Create();
        model.Do("upsert-measure", new { TableName = "Sales", MeasureName = "營收", Expression = "SUM(Sales[amount])", FormatString = "#,0", Description = "說明", DisplayFolder = "f" });
        model.Do("upsert-measure", new { TableName = "Sales", MeasureName = "營收", Expression = "1" });
        var m = model.Tables["Sales"].Measures["營收"];
        Assert.Equal(("1", "#,0", "說明", "f", false), (m.Expression, m.FormatString, m.Description, m.DisplayFolder, m.IsHidden));
    }

    [Fact]
    public void MeasurePropertiesCanBeCleared() {
        var model = SampleModel.Create();
        model.Do("upsert-measure", new { TableName = "Sales", MeasureName = "Total Sales Amount", FormatString = "", Description = "", DisplayFolder = "" });
        var m = model.Tables["Sales"].Measures["Total Sales Amount"];
        Assert.Equal(("SUM(Sales[amount])", ""), (m.Expression, m.FormatString));
    }

    [Fact]
    public void MovingAMeasureKeepsEverythingItHad() {
        var model = SampleModel.Create();
        var m = model.Tables["Sales"].Measures["Total Sales Amount"];
        m.Description = "d"; m.DisplayFolder = "f"; m.IsHidden = true;
        m.DetailRowsDefinition = new DetailRowsDefinition { Expression = "Sales" };
        m.KPI = new KPI { TargetExpression = "1", StatusExpression = "1" };
        m.Annotations.Add(new Annotation { Name = "note", Value = "v" });
        model.AddMeasure("dynamic", "1");
        model.Tables["Sales"].Measures["dynamic"].FormatStringDefinition = new FormatStringDefinition { Expression = "\"0\"" };

        model.Do("move-measure", new { FromTable = "Sales", MeasureName = "Total Sales Amount", ToTable = "量值" });
        model.Do("move-measure", new { FromTable = "Sales", MeasureName = "dynamic", ToTable = "量值" });

        Assert.Empty(model.Tables["Sales"].Measures);
        var moved = model.Tables["量值"].Measures["Total Sales Amount"];
        Assert.Equal(("SUM(Sales[amount])", "#,0", "d", "f", true), (moved.Expression, moved.FormatString, moved.Description, moved.DisplayFolder, moved.IsHidden));
        Assert.Equal("Sales", moved.DetailRowsDefinition?.Expression);
        Assert.Equal("1", moved.KPI?.TargetExpression);
        Assert.Equal("v", moved.Annotations.Find("note")?.Value);
        Assert.Equal("\"0\"", model.Tables["量值"].Measures["dynamic"].FormatStringDefinition?.Expression);
    }

    [Fact]
    public void ARefusedRoleChangeKeepsTheExistingRules() {
        var model = SampleModel.Create();
        model.Do("upsert-role", new { RoleName = "r", TablePermissions = new[] { new { TableName = "Sales", FilterExpression = "[qty] > 1" } } });
        RefusesAndChangesNothing(model, "upsert-role", new { RoleName = "r", ModelPermission = "refresh",
            TablePermissions = new[] { new { TableName = "Budget", FilterExpression = "TRUE()" }, new { TableName = "nope", FilterExpression = "TRUE()" } } });
        RefusesAndChangesNothing(model, "upsert-role", new { RoleName = "new", TablePermissions = new[] { new { TableName = "nope", FilterExpression = "TRUE()" } } });
    }

    [Fact]
    public void ARefusedColumnChangeIsNotHalfApplied() {
        var model = SampleModel.Create();
        RefusesAndChangesNothing(model, "set-column-props", new { TableName = "Sales", ColumnName = "amount", FormatString = "0.00", SummarizeBy = "nope" });
        RefusesAndChangesNothing(model, "set-column-props", new { TableName = "Sales", ColumnName = "amount", IsHidden = true, SortByColumn = "nope" });
        RefusesAndChangesNothing(model, "set-column-props", new { TableName = "Sales", ColumnName = "amount", IsHidden = true, DataType = "int" });
        model.Do("set-column-props", new { TableName = "Sales", ColumnName = "amount", FormatString = "0.00", SummarizeBy = "sum", SortByColumn = "qty", IsHidden = true });
        var c = model.Tables["Sales"].Columns["amount"];
        Assert.Equal(("0.00", AggregateFunction.Sum, "qty", true), (c.FormatString, c.SummarizeBy, c.SortByColumn.Name, c.IsHidden));
    }

    [Fact]
    public void UnknownDataTypesAreRefusedInsteadOfBecomingText() {
        var model = SampleModel.Create();
        RefusesAndChangesNothing(model, "add-column", new { TableName = "Sales", ColumnName = "c", SourceColumn = "c", DataType = "number" });
        RefusesAndChangesNothing(model, "create-table", new { TableName = "T", Kind = "m", Expression = "1", Columns = new[] { new { Name = "c", DataType = "number" } } });
        model.Do("add-column", new { TableName = "Sales", ColumnName = "c", SourceColumn = "c", DataType = "Currency" });
        Assert.Equal(DataType.Decimal, model.Tables["Sales"].Columns["c"].DataType);
    }

    [Fact]
    public void ColumnsAndTablesInUseCannotBeDeleted() {
        var model = SampleModel.Create();
        var rel = new { FromTable = "Sales", FromColumn = "customer_id", ToTable = "Customer's", ToColumn = "customer_id" };
        model.Do("upsert-relationship", rel);
        RefusesAndChangesNothing(model, "delete-column", new { TableName = "Sales", ColumnName = "customer_id" });
        RefusesAndChangesNothing(model, "delete-table", new { TableName = "Customer's" });
        model.Do("delete-relationship", rel);
        model.Do("delete-column", new { TableName = "Sales", ColumnName = "customer_id" });
        model.Do("delete-table", new { TableName = "Customer's" });
        Assert.Null(model.Tables.Find("Customer's"));
        Assert.Null(model.Tables["Sales"].Columns.Find("customer_id"));
    }

    [Fact]
    public void RelationshipsAreCreatedThenUpdated() {
        var model = SampleModel.Create();
        model.Do("upsert-relationship", new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date" });
        model.Do("upsert-relationship", new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date", CrossFilterDirection = "both", IsActive = false });
        var r = Assert.Single(model.Relationships.OfType<SingleColumnRelationship>());
        Assert.Equal((RelationshipEndCardinality.Many, RelationshipEndCardinality.One, CrossFilteringBehavior.BothDirections, false),
                     (r.FromCardinality, r.ToCardinality, r.CrossFilteringBehavior, r.IsActive));
        RefusesAndChangesNothing(model, "upsert-relationship", new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date", ToCardinality = "few" });
    }

    [Fact]
    public void TablesOfEveryKindCanBeCreated() {
        var model = SampleModel.Create();
        model.Do("create-table", new { TableName = "calc", Kind = "calculated", Expression = "{1}" });
        model.Do("create-table", new { TableName = "m", Kind = "m", Expression = "let x = 1 in x", Columns = new[] { new { Name = "c", DataType = "int" } } });
        model.Do("create-table", new { TableName = "holder", Kind = "measureHolder" });
        Assert.IsType<CalculatedPartitionSource>(model.Tables["calc"].Partitions[0].Source);
        Assert.Equal(("c", DataType.Int64), (((DataColumn)model.Tables["m"].Columns["c"]).SourceColumn, model.Tables["m"].Columns["c"].DataType));
        Assert.True(model.Tables["holder"].Columns["_dummy"].IsHidden);
        // #table 的資料列是 {{0}}：少一層大括號，引擎會在重新整理時報錯
        Assert.Contains("{{0}}", ((MPartitionSource)model.Tables["holder"].Partitions[0].Source).Expression);
        RefusesAndChangesNothing(model, "create-table", new { TableName = "calc", Kind = "calculated", Expression = "{1}" });
        RefusesAndChangesNothing(model, "create-table", new { TableName = "x", Kind = "m", Expression = "1" });
    }

    // 端點靠這個決定要不要回報列數（計算表建立時一併計算，P-047）：和 OpCreateTable 認得的種類要一致
    [Theory]
    [InlineData(null, true)]
    [InlineData("calculated", true)]
    [InlineData("DAX", true)]
    [InlineData("m", false)]
    [InlineData("measureHolder", false)]
    public void CalculatedKindMatchesWhatCreateTableBuilds(string? kind, bool calculated) {
        Assert.Equal(calculated, ModelOperations.IsCalculatedKind(kind));
        var model = SampleModel.Create();
        model.Do("create-table", new { TableName = "t", Kind = kind, Expression = kind == "m" ? "let x = 1 in x" : "{1}",
                                       Columns = kind == "m" ? new[] { new { Name = "c", DataType = "int" } } : null });
        Assert.Equal(calculated, model.Tables["t"].Partitions[0].Source is CalculatedPartitionSource);
    }

    [Fact]
    public void CalculatedTableFormulaIsChangedInPlaceAndOnlyForCalculatedTables() {
        var model = SampleModel.Create();
        model.Do("create-table", new { TableName = "calc", Kind = "calculated", Expression = "{1}" });
        model.Do("add-column", new { TableName = "calc", ColumnName = "x2", Expression = "[Value] * 2", DataType = "int" });
        model.Do("set-table-expression", new { TableName = "calc", Expression = "{2}" });
        Assert.Equal("{2}", ((CalculatedPartitionSource)model.Tables["calc"].Partitions[0].Source).Expression);
        Assert.NotNull(model.Tables["calc"].Columns.Find("x2"));   // 計算資料行沒有因為改公式而消失
        model.Do("create-table", new { TableName = "m", Kind = "m", Expression = "let x = 1 in x", Columns = new[] { new { Name = "c", DataType = "int" } } });
        RefusesAndChangesNothing(model, "set-table-expression", new { TableName = "m", Expression = "{1}" });
        RefusesAndChangesNothing(model, "set-table-expression", new { TableName = "calc", Expression = " " });
        RefusesAndChangesNothing(model, "set-table-expression", new { TableName = "nope", Expression = "{1}" });
    }

    [Fact]
    public void CalculationGroupsNeedTheSettingThatTheEngineRequires() {
        var model = SampleModel.Create();
        RefusesAndChangesNothing(model, "upsert-calc-group", new { TableName = "Time" });
        model.Do("upsert-calc-group", new { TableName = "Time", DiscourageImplicitMeasures = true, Precedence = 5 });
        model.Do("upsert-calc-item", new { TableName = "Time", ItemName = "a", Expression = "SELECTEDMEASURE()" });
        model.Do("upsert-calc-item", new { TableName = "Time", ItemName = "b", Expression = "1", FormatStringExpression = "\"0\"" });
        Assert.True(model.DiscourageImplicitMeasures);
        Assert.Equal(new[] { ("a", 0), ("b", 1) }, model.Tables["Time"].CalculationGroup.CalculationItems.Select(i => (i.Name, i.Ordinal)));
        model.Do("delete-calc-item", new { TableName = "Time", ItemName = "a" });
        Assert.Single(model.Tables["Time"].CalculationGroup.CalculationItems);
    }

    [Fact]
    public void PowerQueryIsReplacedOnlyWhereThereIsSome() {
        var model = SampleModel.Create();
        model.Do("update-m", new { TableName = "Sales", Expression = "let a = 2 in a" });
        Assert.Equal("let a = 2 in a", ((MPartitionSource)model.Tables["Sales"].Partitions[0].Source).Expression);
        RefusesAndChangesNothing(model, "update-m", new { TableName = "Date", Expression = "let a = 2 in a" });
        model.Do("upsert-expression", new { Name = "p", Expression = "1", Description = "d" });
        model.Do("upsert-expression", new { Name = "p", Expression = "2" });
        Assert.Equal(("2", "d"), (model.Expressions["p"].Expression, model.Expressions["p"].Description));
        model.Do("delete-expression", new { Name = "p" });
        Assert.Empty(model.Expressions);
    }

    [Theory]
    [InlineData("nope", "{}")]
    [InlineData("upsert-measure", "{\"TableName\":\"missing\",\"MeasureName\":\"m\",\"Expression\":\"1\"}")]
    [InlineData("upsert-measure", "{\"TableName\":\"Sales\",\"MeasureName\":\"m\"}")]
    [InlineData("upsert-measure", "{\"TableName\":5}")]
    [InlineData("delete-measure", "{\"TableName\":\"Sales\",\"MeasureName\":\"missing\"}")]
    [InlineData("set-model-props", "{}")]
    public void BadRequestsAreRefused(string op, string args) =>
        RefusesAndChangesNothing(SampleModel.Create(), op, System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(args));
}
