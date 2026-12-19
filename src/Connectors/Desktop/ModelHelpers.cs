using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

        public static class ModelHelpers {

        public static Table FindTable(Model m, string name) {
            if (string.IsNullOrWhiteSpace(name)) throw new OpException("❌ TableName 不可為空");
            return m.Tables.Find(name) ?? throw new OpException($"找不到表格: {name}", 404);
        }

        public static Column FindColumn(Table t, string name) {
            if (string.IsNullOrWhiteSpace(name)) throw new OpException("❌ ColumnName 不可為空");
            return t.Columns.Find(name) ?? throw new OpException($"找不到資料行: '{t.Name}'[{name}]", 404);
        }

        public static DataType ParseDataType(string s) => (s ?? "").ToLower() switch {
            "text" or "string"    => DataType.String,
            "int" or "integer" or "int64" => DataType.Int64,
            "decimal" or "double" => DataType.Double,
            "currency" or "money" => DataType.Decimal,
            "bool" or "boolean"   => DataType.Boolean,
            "date" or "datetime"  => DataType.DateTime,
            "binary"              => DataType.Binary,
            ""                    => DataType.String,
            _ => throw new OpException($"❌ 不支援的資料類型: {s}（可用 text / int / decimal / currency / bool / date / binary）")
        };
        }
}
