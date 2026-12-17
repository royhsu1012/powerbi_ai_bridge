namespace PBIBridgeCSharp {

    /// <summary>可預期的操作失敗（找不到物件、參數不合法），對應 4xx 而非 500。</summary>
    public class OpException : Exception {
        public int StatusCode { get; }
        public OpException(string message, int statusCode = 400) : base(message) { StatusCode = statusCode; }
    }
}
