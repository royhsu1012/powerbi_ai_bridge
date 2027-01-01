using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

    // 呼叫連接層的外殼：從請求取出目標，把連接層的結果轉成 HTTP 回應。
    partial class Program {

        static string? TargetOf(HttpContext ctx) => ctx.Request.Headers["X-PBI-Target"].FirstOrDefault();

        static PbiInstance ResolveInstance(HttpContext ctx) => InstanceDiscovery.Resolve(TargetOf(ctx));

        static IResult ToHttp(ModelResult r) => r.Kind switch {
            ResultKind.Ok         => Results.Ok(r.Body),
            ResultKind.BadRequest => Results.BadRequest((string)r.Body!),
            ResultKind.NotFound   => Results.NotFound((string)r.Body!),
            ResultKind.Json       => Results.Json(r.Body, statusCode: r.StatusCode),
            _                     => Results.Problem(detail: (string)r.Body!, statusCode: r.StatusCode)
        };

        /// <summary>changesDefinition：false 給只動資料、不改模型定義的寫入（重新整理），不用先留快照。</summary>
        static IResult RunModel(HttpContext ctx, string label, Func<Model, PbiInstance, object> action, bool save,
                                Func<object, long, object>? afterSave = null, bool? exclusive = null, bool changesDefinition = true) =>
            ((exclusive ?? save) && changesDefinition ? SnapshotBeforeWrite(ctx) : null)
            ?? ToHttp(ModelSession.RunModel(TargetOf(ctx), label, action, save, afterSave, exclusive));

        static IResult RunAdomd(HttpContext ctx, string query, int? maxRowsIn, int? timeoutIn, string label,
                                bool isDax = false, int? approvedRows = null, string? approvedFingerprint = null,
                                GuardOutcome? outcome = null) =>
            ToHttp(QueryRunner.RunAdomd(TargetOf(ctx), query, maxRowsIn, timeoutIn, label, ProtectionFor,
                                        isDax, approvedRows, approvedFingerprint, outcome));

        /// <summary>這份模型的逐欄設定。設定檔只有主機能讀寫，連接層拿到的是結果。</summary>
        static QueryProtection ProtectionFor(IModelTarget target, DataGuard.Derivations derived) {
            var settings = ProtectionStore.Find((PbiInstance)target, derived);
            return settings.Problem != null
                ? new QueryProtection(null, false, settings.Problem)
                : new QueryProtection(ProtectionStore.LevelsOf(settings.Entries(), derived, null, settings.TagsOnly), settings.AllOpen, null);
        }
    }
}
