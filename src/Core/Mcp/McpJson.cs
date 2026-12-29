using System.Text.Json;

namespace PBIBridgeCSharp {

    /// <summary>讀 JSON 的小工具：沒有的屬性、null、型別不對都當成「沒有」，不丟例外。</summary>
    static class McpJson {
        public static JsonElement Get(this JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

        public static string? Text(this JsonElement e, string name) {
            var v = e.Get(name);
            return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        public static bool True(this JsonElement e, string name) => e.Get(name).ValueKind == JsonValueKind.True;

        public static int Int(this JsonElement e, string name) =>
            e.Get(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int n) ? n : 0;

        public static List<JsonElement> Items(this JsonElement e, string name) =>
            e.Get(name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray().ToList() : new List<JsonElement>();
    }
}
