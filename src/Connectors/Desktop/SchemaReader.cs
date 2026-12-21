using Microsoft.AnalysisServices.Tabular;

namespace PBIBridgeCSharp {

        public static class SchemaReader {

        public static object ExtractSchema(PbiInstance inst) {
            using (var server = new Server()) {
                server.Connect($"Data Source=localhost:{inst.Port};");
                var model = server.Databases[0].Model;

                var visibleTables = model.Tables
                    .Where(t => !t.Name.StartsWith("LocalDateTable_") && !t.Name.StartsWith("DateTableTemplate_"))
                    .OrderBy(t => t.Name)
                    .Select(t => new {
                        Name = t.Name,
                        IsHidden = t.IsHidden,
                        IsCalculationGroup = t.CalculationGroup != null,
                        Columns = t.Columns.Where(c => c.Type != ColumnType.RowNumber).Select(c => new {
                            Name = c.Name,
                            DataType = c.DataType.ToString(),
                            IsHidden = c.IsHidden,
                            Kind = c.Type.ToString(),
                            DisplayFolder = c.DisplayFolder,
                            FormatString = c.FormatString,
                            SortByColumn = c.SortByColumn?.Name,
                            Expression = (c as CalculatedColumn)?.Expression
                        }).OrderBy(c => c.Name).ToList(),
                        Measures = t.Measures.Select(m => new {
                            Name = m.Name,
                            Expression = m.Expression,
                            FormatString = m.FormatString,
                            Description = m.Description,
                            DisplayFolder = m.DisplayFolder,
                            IsHidden = m.IsHidden
                        }).OrderBy(m => m.Name).ToList(),
                        CalculationItems = t.CalculationGroup == null
                            ? null
                            : t.CalculationGroup.CalculationItems
                                 .OrderBy(ci => ci.Ordinal)
                                 .Select(ci => new { ci.Name, ci.Expression, ci.Ordinal })
                                 .ToList<object>(),
                        Expression = t.Partitions.Select(p => p.Source).OfType<CalculatedPartitionSource>().FirstOrDefault()?.Expression,   // 計算表的 DAX
                        MQuery = t.Partitions.OfType<Partition>().Select(p => p.Source as MPartitionSource).FirstOrDefault(m => m != null && !string.IsNullOrWhiteSpace(m.Expression))?.Expression
                    }).ToList();

                return new {
                    ExportTime  = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    SourceFile  = inst.FileName,
                    SourcePath  = inst.FilePath,
                    Port        = inst.Port,
                    TotalTables = visibleTables.Count,
                    Tables      = visibleTables
                };
            }
        }
        }
}
