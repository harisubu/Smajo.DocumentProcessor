namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

// Persistence models (EF Core). They hold no business rules; Application use cases reach them through ports.
// All timestamps are UTC. Concurrency tokens map to PostgreSQL's xmin system column.

/// <summary>An application user (table <c>users</c>).</summary>
public sealed class UserEntity
{
    public Guid Id { get; set; }

    public string UserName { get; set; } = string.Empty;

    /// <summary>Upper-invariant <see cref="UserName"/>; unique.</summary>
    public string NormalizedUserName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    /// <summary>Upper-invariant <see cref="Email"/>; unique.</summary>
    public string NormalizedEmail { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Salted password hash in the hasher's versioned format; never the password.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Changes on password, role or activation changes; embedded in tokens to invalidate them.</summary>
    public Guid SecurityStamp { get; set; }

    public int FailedLoginCount { get; set; }

    public DateTimeOffset? LockoutEndAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The administrator who created the user, or null for self-registration and bootstrap.</summary>
    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>A seeded role (table <c>roles</c>): Administrator, Approver, Viewer.</summary>
public sealed class RoleEntity
{
    public short Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>A role assignment (table <c>user_roles</c>).</summary>
public sealed class UserRoleEntity
{
    public Guid UserId { get; set; }

    public short RoleId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    /// <summary>The administrator who assigned the role, or null for registration defaults and bootstrap.</summary>
    public Guid? AssignedBy { get; set; }
}

/// <summary>A rotating refresh token (table <c>refresh_tokens</c>). Only the SHA-256 hash of the token is stored.</summary>
public sealed class RefreshTokenEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Lower-case hex SHA-256 of the token value; unique.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>All tokens of one login share a family; reuse of a rotated token revokes the family.</summary>
    public Guid FamilyId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevokedReason { get; set; }

    public Guid? ReplacedById { get; set; }
}
