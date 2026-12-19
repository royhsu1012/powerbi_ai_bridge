using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>
/// 批次的參數是 AI 自己寫的。寫錯名稱時不能悄悄略過再回報成功：
/// 格式沒套上只是難看，安全性規則的篩選條件沒套上就是資料外洩。
/// </summary>
public class ArgumentTests {
    static readonly string[] Ops = {
        "upsert-measure", "delete-measure", "move-measure", "add-column", "update-m", "upsert-relationship", "delete-relationship",
        "create-table", "delete-table", "delete-column", "set-column-props", "rename", "set-model-props", "upsert-calc-group",
        "upsert-calc-item", "delete-calc-item", "upsert-role", "delete-role", "upsert-expression", "delete-expression" };

    public static IEnumerable<object[]> EveryOp() => Ops.Select(o => new object[] { o });

    static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(text);

    [Theory]
    [InlineData("upsert-measure",      "{\"TableName\":\"Sales\",\"MeasureName\":\"m\",\"Expression\":\"1\",\"Format\":\"0.0\"}", "Format")]
    [InlineData("upsert-measure",      "{\"TableName\":\"Sales\",\"MeasureName\":\"m\",\"Expression\":\"1\",\"Hidden\":true}", "Hidden")]
    [InlineData("set-column-props",    "{\"TableName\":\"Sales\",\"ColumnName\":\"qty\",\"Folder\":\"f\"}", "Folder")]
    [InlineData("upsert-relationship", "{\"FromTable\":\"Sales\",\"FromColumn\":\"date\",\"ToTable\":\"Date\",\"ToColumn\":\"Date\",\"Active\":false}", "Active")]
    [InlineData("upsert-role",         "{\"RoleName\":\"r\",\"TablePermissions\":[{\"TableName\":\"Sales\",\"Filter\":\"[qty] > 1\"}]}", "TablePermissions[0].Filter")]
    [InlineData("create-table",        "{\"TableName\":\"T\",\"Kind\":\"m\",\"Expression\":\"1\",\"Columns\":[{\"Name\":\"k\",\"Type\":\"int\"}]}", "Columns[0].Type")]
    [InlineData("rename",              "{\"ObjectType\":\"measure\",\"TableName\":\"Sales\",\"OldName\":\"Total Sales Amount\",\"NewName\":\"x\",\"Preview\":true}", "Preview")]
    public void AMisspelledArgumentIsRefusedAndNothingChanges(string op, string args, string named) {
        var model = SampleModel.Create();
        string before = model.Snapshot();
        var ex = Assert.Throws<OpException>(() => model.Do(op, Json(args)));
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains(named, ex.Message);
        Assert.Equal(before, model.Snapshot());
    }

    /// <summary>錯誤訊息要列出正確的名稱，不用再查文件。</summary>
    [Fact]
    public void TheMessageListsTheValidNames() {
        var ex = Assert.Throws<OpException>(() => SampleModel.Create().Do("upsert-measure", Json("{\"Format\":\"0\"}")));
        Assert.Contains("FormatString", ex.Message);
    }

    [Fact]
    public void NamesAreNotCaseSensitive() {
        var model = SampleModel.Create();
        model.Do("upsert-measure", Json("{\"tablename\":\"Sales\",\"measureName\":\"m\",\"EXPRESSION\":\"1\"}"));
        Assert.Equal("1", model.Formula("m"));
    }

    /// <summary>少了必要的參數：要講清楚少了什麼，不能變成看不懂的內部錯誤，也不能動到模型。</summary>
    [Theory]
    [MemberData(nameof(EveryOp))]
    public void MissingArgumentsGiveAClearError(string op) {
        var model = SampleModel.Create();
        string before = model.Snapshot();
        var ex = Assert.Throws<OpException>(() => model.Do(op, Json("{}")));
        Assert.InRange(ex.StatusCode, 400, 404);
        Assert.Equal(before, model.Snapshot());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    public void ArgumentsMustBeAnObject(string args) =>
        Assert.Throws<OpException>(() => SampleModel.Create().Do("upsert-measure", Json(args)));
    /// <summary>整個 Args 沒寫時要講清楚少了什麼，不能變成一個看不出原因的 500。</summary>
    [Fact]
    public void Leaving_out_the_arguments_is_a_clear_error() {
        var ex = Assert.Throws<OpException>(() => ModelOperations.Args<UpsertMeasureRequest>(default));
        Assert.Contains("Args", ex.Message);
    }
}
