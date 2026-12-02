namespace Smajo.Epicor.POProcessor.Domain.Identity;

/// <summary>
/// The application roles. Ids and names are seeded into the database and must never change.
/// Registration assigns <see cref="Viewer"/>; only an Administrator can grant elevated roles.
/// </summary>
public static class Roles
{
    /// <summary>Manages users, roles, customers, rules and configuration; views, corrects, approves and rejects documents.</summary>
    public const string Administrator = "Administrator";

    /// <summary>Views, corrects, approves and rejects documents.</summary>
    public const string Approver = "Approver";

    /// <summary>Views documents and audit information only.</summary>
    public const string Viewer = "Viewer";

    public const short AdministratorId = 1;
    public const short ApproverId = 2;
    public const short ViewerId = 3;

    /// <summary>All roles with their seeded ids.</summary>
    public static IReadOnlyList<(short Id, string Name)> All { get; } =
    [
        (AdministratorId, Administrator),
        (ApproverId, Approver),
        (ViewerId, Viewer),
    ];
}
