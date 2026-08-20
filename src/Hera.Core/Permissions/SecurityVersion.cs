namespace Hera.Core.Permissions;

/// <summary>
/// A single-row counter bumped whenever anything affecting permissions changes —
/// a rule edited, a role granted or revoked.
///
/// Resolved permissions are expensive enough to be worth caching (they join roles,
/// rules, and fields), but caching security decisions is only safe if revocation takes
/// effect promptly. Rather than tracking which cache entries a change invalidates, the
/// version is part of every cache key: bumping it strands every existing entry at once.
/// </summary>
public class SecurityVersion
{
    /// <summary>Fixed key — this table holds exactly one row.</summary>
    public static readonly Guid SingletonId = new("00000000-0000-0000-0000-000000000001");

    public Guid Id { get; set; } = SingletonId;

    public long Version { get; set; } = 1;

    public DateTime ModifiedAt { get; set; }
}
