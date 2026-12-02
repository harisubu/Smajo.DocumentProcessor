using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Domain.Identity;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IUserStore"/>. Role ids map to the seeded <see cref="Roles"/>.</summary>
internal sealed class EfUserStore : IUserStore
{
    private readonly POProcessorDbContext _context;
    private readonly TimeProvider _timeProvider;

    public EfUserStore(POProcessorDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var entity = await _context.Users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        return entity is null ? null : await ToAccountAsync(entity, cancellationToken);
    }

    public async Task<UserAccount?> FindByLoginAsync(string normalizedLogin, CancellationToken cancellationToken)
    {
        var entity = await _context.Users.FirstOrDefaultAsync(
            user => user.NormalizedUserName == normalizedLogin || user.NormalizedEmail == normalizedLogin, cancellationToken);
        return entity is null ? null : await ToAccountAsync(entity, cancellationToken);
    }

    public Task<bool> ExistsAsync(string normalizedUserName, string normalizedEmail, CancellationToken cancellationToken) =>
        _context.Users.AnyAsync(
            user => user.NormalizedUserName == normalizedUserName || user.NormalizedEmail == normalizedEmail
                || user.NormalizedUserName == normalizedEmail || user.NormalizedEmail == normalizedUserName,
            cancellationToken);

    public async Task<PagedResult<UserAccount>> SearchAsync(UserSearch search, CancellationToken cancellationToken)
    {
        var query = _context.Users.AsNoTracking();
        if (search.Text is { } text)
        {
            var pattern = "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(user => EF.Functions.ILike(user.UserName, pattern, "\\")
                || EF.Functions.ILike(user.Email, pattern, "\\")
                || EF.Functions.ILike(user.DisplayName, pattern, "\\"));
        }

        if (search.IsActive is { } isActive)
        {
            query = query.Where(user => user.IsActive == isActive);
        }

        if (search.Role is { } role)
        {
            var roleId = RoleId(role);
            query = query.Where(user => _context.UserRoles.Any(userRole => userRole.UserId == user.Id && userRole.RoleId == roleId));
        }

        var total = await query.CountAsync(cancellationToken);
        var entities = await query
            .OrderBy(user => user.UserName)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .ToListAsync(cancellationToken);

        var ids = entities.Select(user => user.Id).ToList();
        var roleRows = await _context.UserRoles.AsNoTracking().Where(userRole => ids.Contains(userRole.UserId)).ToListAsync(cancellationToken);
        var rolesByUser = roleRows.ToLookup(userRole => userRole.UserId, userRole => userRole.RoleId);
        var items = entities.Select(entity => ToAccount(entity, rolesByUser[entity.Id])).ToList();
        return new PagedResult<UserAccount>(items, search.Page, search.PageSize, total);
    }

    public Task<int> CountActiveUsersInRoleAsync(string role, CancellationToken cancellationToken)
    {
        var roleId = RoleId(role);
        return _context.Users.CountAsync(
            user => user.IsActive && _context.UserRoles.Any(userRole => userRole.UserId == user.Id && userRole.RoleId == roleId),
            cancellationToken);
    }

    public void Add(UserAccount user)
    {
        _context.Users.Add(new UserEntity
        {
            Id = user.Id,
            UserName = user.UserName,
            NormalizedUserName = user.UserName.ToUpperInvariant(),
            Email = user.Email,
            NormalizedEmail = user.Email.ToUpperInvariant(),
            DisplayName = user.DisplayName,
            PasswordHash = user.PasswordHash,
            IsActive = user.IsActive,
            SecurityStamp = user.SecurityStamp,
            FailedLoginCount = user.FailedLoginCount,
            LockoutEndAt = user.LockoutEndAt,
            CreatedAt = user.CreatedAt,
            CreatedBy = user.CreatedBy,
        });

        foreach (var role in user.Roles)
        {
            _context.UserRoles.Add(new UserRoleEntity { UserId = user.Id, RoleId = RoleId(role), AssignedAt = user.CreatedAt, AssignedBy = user.CreatedBy });
        }
    }

    public void Update(UserAccount user, Guid? changedBy = null)
    {
        var entity = _context.Users.Local.FirstOrDefault(candidate => candidate.Id == user.Id)
            ?? throw new InvalidOperationException("Update requires a user read through this store in the same scope.");

        // Optimistic concurrency: the commit fails if the row changed since the caller's read.
        _context.Entry(entity).Property(candidate => candidate.Version).OriginalValue = user.Version;
        entity.Email = user.Email;
        entity.NormalizedEmail = user.Email.ToUpperInvariant();
        entity.DisplayName = user.DisplayName;
        entity.PasswordHash = user.PasswordHash;
        entity.IsActive = user.IsActive;
        entity.SecurityStamp = user.SecurityStamp;
        entity.FailedLoginCount = user.FailedLoginCount;
        entity.LockoutEndAt = user.LockoutEndAt;
        entity.UpdatedAt = user.UpdatedAt;

        var wanted = user.Roles.Select(RoleId).ToHashSet();
        var current = _context.UserRoles.Local.Where(userRole => userRole.UserId == user.Id).ToList();
        foreach (var removed in current.Where(userRole => !wanted.Contains(userRole.RoleId)))
        {
            _context.UserRoles.Remove(removed);
        }

        var assignedAt = user.UpdatedAt ?? _timeProvider.GetUtcNow();
        foreach (var added in wanted.Where(roleId => current.All(userRole => userRole.RoleId != roleId)))
        {
            _context.UserRoles.Add(new UserRoleEntity { UserId = user.Id, RoleId = added, AssignedAt = assignedAt, AssignedBy = changedBy });
        }
    }

    private async Task<UserAccount> ToAccountAsync(UserEntity entity, CancellationToken cancellationToken)
    {
        // Tracked, so Update can diff the role set.
        var roleRows = await _context.UserRoles.Where(userRole => userRole.UserId == entity.Id).ToListAsync(cancellationToken);
        return ToAccount(entity, roleRows.Select(userRole => userRole.RoleId));
    }

    private static UserAccount ToAccount(UserEntity entity, IEnumerable<short> roleIds) => new()
    {
        Id = entity.Id,
        UserName = entity.UserName,
        Email = entity.Email,
        DisplayName = entity.DisplayName,
        PasswordHash = entity.PasswordHash,
        IsActive = entity.IsActive,
        SecurityStamp = entity.SecurityStamp,
        FailedLoginCount = entity.FailedLoginCount,
        LockoutEndAt = entity.LockoutEndAt,
        Roles = Roles.All.Where(role => roleIds.Contains(role.Id)).Select(role => role.Name).Order(StringComparer.Ordinal).ToList(),
        CreatedAt = entity.CreatedAt,
        CreatedBy = entity.CreatedBy,
        UpdatedAt = entity.UpdatedAt,
        Version = entity.Version,
    };

    private static short RoleId(string role)
    {
        foreach (var (id, name) in Roles.All)
        {
            if (name == role)
            {
                return id;
            }
        }

        throw new ArgumentException("Unknown role.", nameof(role));
    }
}
