using Hera.Core.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Hera.Infrastructure.Services;

public interface ISecurityVersionProvider
{
    Task<long> GetAsync();

    /// <summary>Call after any change to roles, rules, or role assignments.</summary>
    Task BumpAsync();
}

/// <summary>
/// Reads and increments the counter that stamps every permission cache key.
///
/// The counter itself is cached briefly so that reading it does not cost a query per
/// request — which would cancel out the savings from caching permissions in the first
/// place. That short window is the price of the optimisation: on a single node a bump
/// evicts immediately, but with several nodes another node can keep serving a stale
/// decision until its own copy expires.
/// </summary>
public class SecurityVersionProvider : ISecurityVersionProvider
{
    /// <summary>
    /// Upper bound on how long a revoked permission can still be honoured on another node.
    /// Deliberately short: this is a security boundary, not a performance knob.
    /// </summary>
    private static readonly TimeSpan VersionCacheTtl = TimeSpan.FromSeconds(10);

    private const string CacheKey = "security-version";

    private readonly HeraDbContext _context;
    private readonly IMemoryCache _cache;

    public SecurityVersionProvider(HeraDbContext context, IMemoryCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<long> GetAsync()
    {
        if (_cache.TryGetValue(CacheKey, out long cached))
        {
            return cached;
        }

        var version = await ReadOrCreateAsync();
        _cache.Set(CacheKey, version, VersionCacheTtl);
        return version;
    }

    public async Task BumpAsync()
    {
        var row = await _context.SecurityVersions
            .FirstOrDefaultAsync(v => v.Id == SecurityVersion.SingletonId);

        if (row == null)
        {
            row = new SecurityVersion { Id = SecurityVersion.SingletonId, Version = 1 };
            _context.SecurityVersions.Add(row);
        }
        else
        {
            row.Version += 1;
        }

        row.ModifiedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        // Evict locally so this node reflects the change immediately rather than
        // waiting out the TTL.
        _cache.Remove(CacheKey);
    }

    private async Task<long> ReadOrCreateAsync()
    {
        var row = await _context.SecurityVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == SecurityVersion.SingletonId);

        if (row != null)
        {
            return row.Version;
        }

        _context.SecurityVersions.Add(new SecurityVersion
        {
            Id = SecurityVersion.SingletonId,
            Version = 1,
            ModifiedAt = DateTime.UtcNow
        });

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another request created the row first, which is fine.
        }

        return 1;
    }
}
