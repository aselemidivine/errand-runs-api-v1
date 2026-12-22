using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace ErrandRuns.Api;

public static class AdminPermissions
{
    public const string DashboardRead = "admin.dashboard.read";
    public const string UsersRead = "admin.users.read";
    public const string ErrandsRead = "admin.errands.read";
    public const string ErrandsCancel = "admin.errands.cancel";
    public const string RunnerReview = "admin.runners.review";
    public const string VendorReview = "admin.vendors.review";
    public const string DisputesManage = "admin.disputes.manage";
    public const string StaffManage = "admin.staff.manage";
    public const string SecurityRead = "admin.security.read";
    public const string AuditRead = "admin.audit.read";

    public static readonly string[] All =
    [
        DashboardRead, UsersRead, ErrandsRead, ErrandsCancel, RunnerReview,
        VendorReview, DisputesManage, StaffManage, SecurityRead, AuditRead
    ];

    public static readonly IReadOnlyDictionary<string, string[]> StaffRolePermissions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Admin"] = All,
            ["OperationsAdmin"] = [DashboardRead, ErrandsRead, ErrandsCancel, RunnerReview, VendorReview, DisputesManage],
            ["SupportAdmin"] = [DashboardRead, UsersRead, ErrandsRead, DisputesManage],
            ["ComplianceAdmin"] = [DashboardRead, UsersRead, RunnerReview, VendorReview, DisputesManage, SecurityRead, AuditRead],
            ["SecurityAdmin"] = [DashboardRead, StaffManage, SecurityRead, AuditRead],
            ["AnalystAdmin"] = [DashboardRead, UsersRead, ErrandsRead]
        };

    public static async Task SeedRoles(RoleManager<IdentityRole<Guid>> roles)
    {
        foreach (var (roleName, permissions) in StaffRolePermissions)
        {
            var role = await roles.FindByNameAsync(roleName);
            if (role is null)
            {
                var created = await roles.CreateAsync(new IdentityRole<Guid>(roleName));
                if (!created.Succeeded) throw new InvalidOperationException($"Could not provision IAM role {roleName}.");
                role = await roles.FindByNameAsync(roleName)
                    ?? throw new InvalidOperationException($"IAM role {roleName} was not created.");
            }

            var existing = await roles.GetClaimsAsync(role);
            foreach (var permission in permissions.Where(value =>
                         !existing.Any(claim => claim.Type == "permission" && claim.Value == value)))
            {
                var added = await roles.AddClaimAsync(role, new Claim("permission", permission));
                if (!added.Succeeded) throw new InvalidOperationException($"Could not grant {permission} to {roleName}.");
            }
        }
    }
}
