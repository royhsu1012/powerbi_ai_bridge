using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>還原是出事時的退路：改過的要回到原樣，回不去的一定要講。</summary>
public class RestoreTests {
    static readonly string[] Everything = { "measures", "columns", "relationships", "expressions", "mquery" };
    static readonly object SalesToDate = new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date" };

    static Model Start() {
        var model = SampleModel.Create();
        model.Do("upsert-relationship", SalesToDate);
        foreach (var t in model.Tables) {
            t.LineageTag = "t-" + t.Name;
            foreach (var c in t.Columns) c.LineageTag = "c-" + t.Name + c.Name;
            foreach (var m in t.Measures) m.LineageTag = "m-" + m.Name;
        }
        return model;
    }

    /// <summary>照端點的做法：先序列化成快照，改動之後再讀回來還原。</summary>
    static (Model Model, string Before, string Report) Restore(Action<Model> change, Action<Model>? setup = null, params string[] scope) {
        var model = Start();
        setup?.Invoke(model);
        string before = model.Snapshot();
        change(model);
        Assert.NotEqual(before, model.Snapshot());
        var snap = JsonSerializer.DeserializeDatabase(before).Model;
        var result = SnapshotRestore.Apply(snap, model, new HashSet<string>(scope.Length > 0 ? scope : Everything), false, "f.json").Report;
        return (model, before, System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    static void ComesBackExactly(Action<Model> change, Action<Model>? setup = null) {
        var (model, before, _) = Restore(change, setup);
        Assert.Equal(before, model.Snapshot());
    }

    [Fact] public void MeasureFormula()   => ComesBackExactly(m => m.Do("upsert-measure", new { TableName = "Sales", MeasureName = "Total Sales Amount", Expression = "1" }));
    [Fact] public void MeasureLook()      => ComesBackExactly(m => m.Do("upsert-measure", new { TableName = "Sales", MeasureName = "Total Sales Amount", Description = "x", DisplayFolder = "f", IsHidden = true }));
    [Fact] public void AddedMeasure()     => ComesBackExactly(m => m.AddMeasure("new", "1"));
    [Fact] public void MeasureRename()    => ComesBackExactly(m => m.Do("rename", new { ObjectType = "measure", TableName = "Sales", OldName = "Total Sales Amount", NewName = "Revenue" }));
    [Fact] public void ColumnRename()     => ComesBackExactly(m => m.Do("rename", new { ObjectType = "column", TableName = "Sales", OldName = "date", NewName = "day" }));
    [Fact] public void TableRename()      => ComesBackExactly(m => m.Do("rename", new { ObjectType = "table", OldName = "Sales", NewName = "Orders" }));
    [Fact] public void CalculatedColumn() => ComesBackExactly(m => m.Do("add-column", new { TableName = "Sales", ColumnName = "net", Expression = "1", DataType = "int" }));
    [Fact] public void ColumnLook()       => ComesBackExactly(m => m.Do("set-column-props", new { TableName = "Sales", ColumnName = "qty", IsHidden = true, FormatString = "0.0", SummarizeBy = "max", SortByColumn = "amount" }));
    [Fact] public void PowerQuery()       => ComesBackExactly(m => m.Do("update-m", new { TableName = "Sales", Expression = "let a = 2 in a" }));
    [Fact] public void Relationship()     => ComesBackExactly(m => m.Do("upsert-relationship", new { FromTable = "Sales", FromColumn = "date", ToTable = "Date", ToColumn = "Date", CrossFilterDirection = "both", IsActive = false }));
    [Fact] public void SharedExpression() => ComesBackExactly(
        m => { m.Do("upsert-expression", new { Name = "p", Expression = "2", Description = "y" }); m.Do("upsert-expression", new { Name = "q", Expression = "3" }); },
        m => m.Do("upsert-expression", new { Name = "p", Expression = "1", Description = "x" }));

    [Fact]
    public void MeasuresKeepTheirDynamicFormatAndKpi() {
        void Rich(Model m) {
            var x = m.Tables["Sales"].Measures["Total Sales Amount"];
            x.FormatStringDefinition = new FormatStringDefinition { Expression = "\"0\"" };
            x.DetailRowsDefinition   = new DetailRowsDefinition { Expression = "Sales" };
            x.KPI = new KPI { TargetExpression = "1", StatusExpression = "1" };
        }
        ComesBackExactly(m => {
            var x = m.Tables["Sales"].Measures["Total Sales Amount"];
            x.FormatStringDefinition.Expression = "\"1\""; x.DetailRowsDefinition = null; x.KPI = null;
        }, Rich);
        var (model, _, _) = Restore(m => m.Do("delete-measure", new { TableName = "Sales", MeasureName = "Total Sales Amount" }), Rich);
        var back = model.Tables["Sales"].Measures["Total Sales Amount"];
        Assert.Equal(("\"0\"", "Sales", "1"), (back.FormatStringDefinition?.Expression, back.DetailRowsDefinition?.Expression, back.KPI?.TargetExpression));
    }

    /// <summary>搬到新建的資料表之後還原：同一個名稱不能同時留在兩張表，否則引擎會拒絕整次還原。</summary>
    [Fact]
    public void AMovedMeasureGoesBackAndIsNotDuplicated() {
        var (model, _, _) = Restore(m => m.Do("move-measure", new { FromTable = "Sales", MeasureName = "Total Sales Amount", ToTable = "量值" }));
        Assert.Equal("Sales", Assert.Single(model.Tables.SelectMany(t => t.Measures), x => x.Name == "Total Sales Amount").Table.Name);
    }

    [Fact]
    public void DeletedRelationshipsComeBack() {
        var (model, _, _) = Restore(m => m.Do("delete-relationship", SalesToDate));
        Assert.Single(model.Relationships);
    }

    /// <summary>快照之後才有的資料表：它的關聯線不是還原該刪的東西。</summary>
    [Fact]
    public void RelationshipsOfNewTablesAreKeptAndReported() {
        var (model, _, report) = Restore(m => {
            m.Do("create-table", new { TableName = "New", Kind = "m", Expression = "1", Columns = new[] { new { Name = "k", DataType = "text" } } });
            m.Do("upsert-relationship", new { FromTable = "Sales", FromColumn = "customer_id", ToTable = "New", ToColumn = "k" });
        });
        Assert.Equal(2, model.Relationships.Count);
        Assert.Contains("\"New\"", report);
    }

    [Theory]
    [InlineData("upsert-role",        "{\"RoleName\":\"r\",\"TablePermissions\":[{\"TableName\":\"Sales\",\"FilterExpression\":\"[qty] > 9\"}]}", "角色 [r]")]
    [InlineData("delete-role",        "{\"RoleName\":\"r\"}", "角色 [r]")]
    [InlineData("upsert-role",        "{\"RoleName\":\"r2\"}", "角色 [r2]")]
    [InlineData("upsert-calc-item",   "{\"TableName\":\"Time\",\"ItemName\":\"i\",\"Expression\":\"2\"}", "'Time'")]
    [InlineData("add-column",         "{\"TableName\":\"Sales\",\"ColumnName\":\"extra\",\"Expression\":\"1\"}", "'Sales'[extra]")]
    [InlineData("delete-table",       "{\"TableName\":\"Budget\"}", "'Budget'")]
    [InlineData("create-table",       "{\"TableName\":\"T\",\"Kind\":\"calculated\",\"Expression\":\"{1}\"}", "'T'")]
    public void WhatIsNotRestoredIsReported(string op, string args, string expected) {
        var (_, _, report) = Restore(
            m => m.Do(op, System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(args)),
            m => {
                m.Do("upsert-role", new { RoleName = "r", TablePermissions = new[] { new { TableName = "Sales", FilterExpression = "[qty] > 1" } } });
                m.Do("upsert-calc-group", new { TableName = "Time", DiscourageImplicitMeasures = true });
                m.Do("upsert-calc-item", new { TableName = "Time", ItemName = "i", Expression = "1" });
            });
        string uncovered = report.Substring(report.IndexOf("\"Uncovered\"", StringComparison.Ordinal));
        Assert.Contains(expected, uncovered);
    }

    [Fact]
    public void AnUntouchedModelHasNothingToReport() {
        var model = Start();
        var snap = JsonSerializer.DeserializeDatabase(model.Snapshot()).Model;
        var r = System.Text.Json.JsonSerializer.SerializeToElement(SnapshotRestore.Apply(snap, model, new HashSet<string>(Everything), false, "f").Report);
        Assert.Equal(0, r.GetProperty("ChangeCount").GetInt32());
        Assert.DoesNotContain("⚠️", r.GetProperty("message").GetString());
    }

    [Fact]
    public void OnlyTheRequestedScopeIsTouched() {
        var (model, _, _) = Restore(m => {
            m.Do("upsert-measure", new { TableName = "Sales", MeasureName = "Total Sales Amount", Expression = "1" });
            m.Do("update-m", new { TableName = "Sales", Expression = "let a = 2 in a" });
        }, null, "measures");
        Assert.Equal("SUM(Sales[amount])", model.Formula("Total Sales Amount"));
        Assert.Equal("let a = 2 in a", ((MPartitionSource)model.Tables["Sales"].Partitions[0].Source).Expression);
    }
    /// <summary>快照只能從這個模型自己的資料夾拿。檔名要是單純的檔名，任何能指到別處的寫法都不收。</summary>
    [Theory]
    [InlineData("2026-12-18_101500_before-rename.json", true)]
    [InlineData("快照 1.json", true)]
    [InlineData("C:other.json", false)]            // 磁碟機相對路徑：三種斜線都沒有，卻不在快照資料夾裡
    [InlineData("snap.json:hidden", false)]
    [InlineData("..\\snap.json", false)]
    [InlineData("sub/snap.json", false)]
    [InlineData("sub\\snap.json", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_plain_file_name_is_accepted_as_a_snapshot(string? name, bool accepted) =>
        Assert.Equal(accepted, SnapshotRestore.IsPlainFileName(name));
}
