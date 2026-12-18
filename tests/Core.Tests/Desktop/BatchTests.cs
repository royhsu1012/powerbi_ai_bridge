using Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PBIBridgeCSharp.Tests;

/// <summary>批次的順序與失敗處理。實機看到的問題：逐步存檔時一步被引擎拒絕，後面每一步都跟著失敗。</summary>
public class BatchTests {
    static BatchOp Op(string op, object args) => new(op, System.Text.Json.JsonSerializer.SerializeToElement(args));
    static BatchOp Measure(string name) => Op("upsert-measure", new { TableName = "Sales", MeasureName = name, Expression = "1" });
    static readonly BatchOp Missing = Op("delete-measure", new { TableName = "Sales", MeasureName = "no such measure" });

    /// <summary>假的引擎：模型裡有叫 bad 的量值就拒絕存檔，像真的引擎拒絕和資料行同名的量值。被拒絕的變更會留在模型裡。</summary>
    sealed class Engine {
        readonly Model _model;
        public int Saves, Undos;
        public readonly List<string> Applied = new();
        public Engine(Model model) => _model = model;
        public void Save() {
            Saves++;
            if (_model.Tables["Sales"].Measures.Find("bad") != null)
                throw new InvalidOperationException("Failed to save modifications to the server. Error returned: 'refused\r\n'.");
        }
        public void Undo() { Undos++; _model.Tables["Sales"].Measures.Remove("bad"); }
    }

    static (System.Text.Json.JsonElement Report, Engine Engine, Model Model) Run(BatchOp[] ops, bool stopOnError, bool savePerOp, bool dryRun = false) {
        var model = SampleModel.Create();
        var engine = new Engine(model);
        var report = BatchRunner.Run(model, ops, stopOnError, savePerOp, dryRun, engine.Save, engine.Undo, op => engine.Applied.Add(op.Op));
        return (System.Text.Json.JsonSerializer.SerializeToElement(report), engine, model);
    }

    static string[] Statuses(System.Text.Json.JsonElement report) =>
        report.GetProperty("Results").EnumerateArray().Select(r => r.GetProperty("Status").GetString()!).ToArray();

    [Fact]
    public void ARefusedSaveDoesNotBreakTheOperationsAfterIt() {
        var (report, engine, model) = Run(new[] { Measure("a"), Measure("bad"), Measure("b") }, stopOnError: false, savePerOp: true);
        Assert.Equal(new[] { "ok", "error", "ok" }, Statuses(report));
        Assert.Equal(1, engine.Undos);
        Assert.Equal(new[] { "a", "b" }, model.Tables["Sales"].Measures.Select(m => m.Name).Where(n => n is "a" or "b" or "bad").OrderBy(n => n));
    }

    /// <summary>改名之後要把保護等級釘回去，那只能對真的存進去的改名做。</summary>
    [Fact]
    public void OnlyOperationsThatWentThroughAreReportedAsApplied() {
        var (_, engine, _) = Run(new[] { Measure("a"), Measure("bad"), Measure("b") }, stopOnError: false, savePerOp: true);
        Assert.Equal(2, engine.Applied.Count);
    }

    /// <summary>最後才存檔時，前面成功的操作都還沒送出去：丟掉變更會連它們一起丟掉。</summary>
    [Fact]
    public void WithoutStepSavesNothingIsDiscarded() {
        var (report, engine, model) = Run(new[] { Measure("a"), Missing, Measure("b") }, stopOnError: false, savePerOp: false);
        Assert.Equal(new[] { "ok", "error", "ok" }, Statuses(report));
        Assert.Equal((0, 0), (engine.Saves, engine.Undos));
        Assert.NotNull(model.Tables["Sales"].Measures.Find("a"));
        Assert.NotNull(model.Tables["Sales"].Measures.Find("b"));
    }

    [Fact]
    public void StopOnErrorStopsAtTheFirstFailureAndSaysWhatWasAlreadyWritten() {
        var ex = Assert.Throws<OpException>(() => Run(new[] { Measure("a"), Measure("bad"), Measure("b") }, stopOnError: true, savePerOp: true));
        Assert.Contains("第 1 個操作", ex.Message);
        Assert.Contains("前 1 個操作已寫入", ex.Message);
    }

    [Fact]
    public void ADryRunNeverSaves() {
        var (report, engine, _) = Run(new[] { Measure("a"), Measure("b") }, stopOnError: true, savePerOp: true, dryRun: true);
        Assert.Equal(0, engine.Saves);
        Assert.True(report.GetProperty("DryRun").GetBoolean());
    }
}
