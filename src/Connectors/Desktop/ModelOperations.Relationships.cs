using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

        // ── 關聯線 ────────────────────────────────────────────────────────────

        static SingleColumnRelationship? FindRelationship(Model model, string ft, string fc, string tt, string tc) =>
            model.Relationships.OfType<SingleColumnRelationship>().FirstOrDefault(r =>
                r.FromTable.Name  == ft && r.FromColumn.Name == fc &&
                r.ToTable.Name    == tt && r.ToColumn.Name   == tc);

        public static string OpUpsertRelationship(Model model, RelationshipRequest req) {
            var fromTable = FindTable(model, req.FromTable);
            var toTable   = FindTable(model, req.ToTable);
            var fromCol   = FindColumn(fromTable, req.FromColumn);
            var toCol     = FindColumn(toTable,   req.ToColumn);

            var fromCard = (req.FromCardinality ?? "many").ToLower() switch {
                "one" or "1"    => RelationshipEndCardinality.One,
                "many" or "*"   => RelationshipEndCardinality.Many,
                _ => throw new OpException($"❌ 不支援的 FromCardinality: {req.FromCardinality}（可用 one / many）")
            };
            var toCard = (req.ToCardinality ?? "one").ToLower() switch {
                "one" or "1"    => RelationshipEndCardinality.One,
                "many" or "*"   => RelationshipEndCardinality.Many,
                _ => throw new OpException($"❌ 不支援的 ToCardinality: {req.ToCardinality}（可用 one / many）")
            };
            var crossFilter = (req.CrossFilterDirection ?? "single").ToLower() switch {
                "single" or "onedirection" => CrossFilteringBehavior.OneDirection,
                "both" or "bothdirections" => CrossFilteringBehavior.BothDirections,
                "auto" or "automatic"      => CrossFilteringBehavior.Automatic,
                _ => throw new OpException($"❌ 不支援的 CrossFilterDirection: {req.CrossFilterDirection}（可用 single / both / auto）")
            };

            var existing = FindRelationship(model, req.FromTable, req.FromColumn, req.ToTable, req.ToColumn);
            if (existing != null) {
                existing.FromCardinality        = fromCard;
                existing.ToCardinality          = toCard;
                existing.CrossFilteringBehavior = crossFilter;
                existing.IsActive               = req.IsActive ?? existing.IsActive;
                return $"關聯已更新：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]";
            }

            model.Relationships.Add(new SingleColumnRelationship {
                Name                   = Guid.NewGuid().ToString(),
                FromColumn             = fromCol,
                ToColumn               = toCol,
                FromCardinality        = fromCard,
                ToCardinality          = toCard,
                CrossFilteringBehavior = crossFilter,
                IsActive               = req.IsActive ?? true
            });
            return $"關聯已建立：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]（{fromCard}→{toCard}, {crossFilter}）";
        }

        public static string OpDeleteRelationship(Model model, RelationshipRefRequest req) {
            var rel = FindRelationship(model, req.FromTable, req.FromColumn, req.ToTable, req.ToColumn)
                      ?? throw new OpException($"找不到關聯：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]", 404);
            model.Relationships.Remove(rel);
            return $"關聯已刪除：'{req.FromTable}'[{req.FromColumn}] → '{req.ToTable}'[{req.ToColumn}]";
        }
        }
}
