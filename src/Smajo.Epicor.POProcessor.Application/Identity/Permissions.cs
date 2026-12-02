using Smajo.Epicor.POProcessor.Domain.Identity;

namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>
/// Backend permissions and their roles. Endpoints require permissions, never role names, so the role matrix lives in
/// one place. Administrator: everything. Approver: view, upload, correct, approve, reject. Viewer: view documents and
/// audit information only.
/// </summary>
public static class Permissions
{
    public const string DocumentsRead = "documents.read";
    public const string DocumentsUpload = "documents.upload";

    /// <summary>The stateless extraction endpoints (<c>extract-text</c>, <c>extract-purchase-order</c>).</summary>
    public const string DocumentsExtract = "documents.extract";

    public const string DocumentsCorrect = "documents.correct";
    public const string DocumentsApprove = "documents.approve";
    public const string DocumentsReject = "documents.reject";
    public const string AuditRead = "audit.read";
    public const string DashboardRead = "dashboard.read";
    public const string IntegrationRead = "integration.read";
    public const string IntegrationRetry = "integration.retry";
    public const string UsersManage = "users.manage";
    public const string CustomersManage = "customers.manage";
    public const string RulesManage = "rules.manage";
    public const string ConfigurationManage = "configuration.manage";

    private static readonly string[] AllRoles = [Roles.Administrator, Roles.Approver, Roles.Viewer];
    private static readonly string[] Reviewers = [Roles.Administrator, Roles.Approver];
    private static readonly string[] AdministratorsOnly = [Roles.Administrator];

    /// <summary>The roles that hold each permission.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> RolesByPermission { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [DocumentsRead] = AllRoles,
            [AuditRead] = AllRoles,
            [DashboardRead] = AllRoles,
            [IntegrationRead] = AllRoles,
            [DocumentsUpload] = Reviewers,
            [DocumentsExtract] = Reviewers,
            [DocumentsCorrect] = Reviewers,
            [DocumentsApprove] = Reviewers,
            [DocumentsReject] = Reviewers,
            [IntegrationRetry] = AdministratorsOnly,
            [UsersManage] = AdministratorsOnly,
            [CustomersManage] = AdministratorsOnly,
            [RulesManage] = AdministratorsOnly,
            [ConfigurationManage] = AdministratorsOnly,
        };

    /// <summary>The permissions granted by a set of roles, sorted.</summary>
    public static IReadOnlyList<string> ForRoles(IEnumerable<string> roles)
    {
        var roleSet = roles.ToHashSet(StringComparer.Ordinal);
        return RolesByPermission
            .Where(entry => entry.Value.Any(roleSet.Contains))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
