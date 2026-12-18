using Microsoft.AnalysisServices.Tabular;
using static PBIBridgeCSharp.ModelHelpers;

namespace PBIBridgeCSharp {

        public static partial class ModelOperations {

        // ── 資料列層級安全性 ──────────────────────────────────────────────────

        public static string OpUpsertRole(Model model, RoleRequest req) {
            if (string.IsNullOrWhiteSpace(req.RoleName)) throw new OpException("❌ RoleName 不可為空");
            var perm = (req.ModelPermission ?? "read").ToLower() switch {
                "none"          => ModelPermission.None,
                "read"          => ModelPermission.Read,
                "readrefresh"   => ModelPermission.ReadRefresh,
                "refresh"       => ModelPermission.Refresh,
                "administrator" => ModelPermission.Administrator,
                _ => throw new OpException($"❌ 不支援的 ModelPermission: {req.ModelPermission}")
            };

            // 先確認每一張表都在，再動現有的規則：批次設成「失敗也繼續」時，改到一半的內容會跟著存進去
            var rules = req.TablePermissions?.Select(tp => (Table: FindTable(model, tp.TableName), Filter: tp.FilterExpression ?? "")).ToList();

            var role = model.Roles.Find(req.RoleName);
            string verb;
            if (role == null) {
                role = new ModelRole { Name = req.RoleName };
                model.Roles.Add(role);
                verb = "已建立";
            } else verb = "已更新";
            role.ModelPermission = perm;

            if (rules != null) {
                // 整組取代：呼叫端送什麼就是最終狀態，避免殘留舊規則
                foreach (var existing in role.TablePermissions.ToList()) role.TablePermissions.Remove(existing);
                foreach (var rule in rules)
                    role.TablePermissions.Add(new TablePermission { Table = rule.Table, FilterExpression = rule.Filter });
            }
            return $"角色 [{req.RoleName}] {verb}（權限={perm}，資料表規則={role.TablePermissions.Count} 條）";
        }

        public static string OpDeleteRole(Model model, RoleRefRequest req) {
            if (string.IsNullOrWhiteSpace(req.RoleName)) throw new OpException("❌ RoleName 不可為空");
            var role = model.Roles.Find(req.RoleName) ?? throw new OpException($"找不到角色: {req.RoleName}", 404);
            model.Roles.Remove(role);
            return $"角色 [{req.RoleName}] 已刪除";
        }
        }
}
