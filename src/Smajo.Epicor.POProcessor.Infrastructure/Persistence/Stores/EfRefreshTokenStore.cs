using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IRefreshTokenStore"/>. Revocations are immediate, conditional updates.</summary>
internal sealed class EfRefreshTokenStore : IRefreshTokenStore
{
    private readonly POProcessorDbContext _context;

    public EfRefreshTokenStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public void Add(RefreshTokenRecord token) =>
        _context.RefreshTokens.Add(new RefreshTokenEntity
        {
            Id = token.Id,
            UserId = token.UserId,
            TokenHash = token.TokenHash,
            FamilyId = token.FamilyId,
            CreatedAt = token.CreatedAt,
            ExpiresAt = token.ExpiresAt,
            RevokedAt = token.RevokedAt,
            RevokedReason = token.RevokedReason,
        });

    public Task<RefreshTokenRecord?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        _context.RefreshTokens.AsNoTracking()
            .Where(token => token.TokenHash == tokenHash)
            .Select(token => new RefreshTokenRecord(
                token.Id, token.UserId, token.TokenHash, token.FamilyId, token.CreatedAt, token.ExpiresAt, token.RevokedAt, token.RevokedReason))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> TryRevokeAsync(Guid tokenId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken) =>
        await _context.RefreshTokens
            .Where(token => token.Id == tokenId && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt).SetProperty(token => token.RevokedReason, reason), cancellationToken) == 1;

    public Task SetReplacedByAsync(Guid tokenId, Guid replacedById, CancellationToken cancellationToken) =>
        _context.RefreshTokens
            .Where(token => token.Id == tokenId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.ReplacedById, replacedById), cancellationToken);

    public Task<int> RevokeFamilyAsync(Guid familyId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken) =>
        _context.RefreshTokens
            .Where(token => token.FamilyId == familyId && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt).SetProperty(token => token.RevokedReason, reason), cancellationToken);

    public Task<int> RevokeAllForUserAsync(Guid userId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken) =>
        _context.RefreshTokens
            .Where(token => token.UserId == userId && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt).SetProperty(token => token.RevokedReason, reason), cancellationToken);
}
