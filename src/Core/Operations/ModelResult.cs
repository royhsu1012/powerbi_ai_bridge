namespace PBIBridgeCSharp {

    public enum ResultKind { Ok, BadRequest, NotFound, Json, Problem }

    /// <summary>連接層的執行結果。工廠方法的名稱與 ASP.NET 的 Results 相同，由主機一對一轉成 HTTP 回應。</summary>
    public sealed record ModelResult(ResultKind Kind, object? Body, int StatusCode) {
        public static ModelResult Ok(object? body) => new(ResultKind.Ok, body, 200);
        public static ModelResult BadRequest(string message) => new(ResultKind.BadRequest, message, 400);
        public static ModelResult NotFound(string message) => new(ResultKind.NotFound, message, 404);
        public static ModelResult Json(object body, int statusCode) => new(ResultKind.Json, body, statusCode);
        public static ModelResult Problem(string detail, int statusCode) => new(ResultKind.Problem, detail, statusCode);
    }
}
