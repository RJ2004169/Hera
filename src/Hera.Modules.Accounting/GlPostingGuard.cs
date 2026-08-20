using Hera.Core.Metadata;
using Hera.Infrastructure.Services;

namespace Hera.Modules.Accounting;

/// <summary>
/// Refuses to post a journal entry that would corrupt the books.
///
/// These are the two rules the expression grammar cannot reach, because both depend on a
/// property of a *linked* record: the account must not be a group, and the period must accept
/// postings. Everything else about the ledger is ordinary metadata.
///
/// Registered as a guard rather than wired into the data API, so the engine stays unaware
/// that accounting exists.
/// </summary>
public class GlPostingGuard : ITransitionGuard
{
    private readonly GlPostingService _posting;

    public GlPostingGuard(GlPostingService posting)
    {
        _posting = posting;
    }

    public bool AppliesTo(EntityDefinition entity, string action) =>
        entity.Name == AccountingModule.JournalEntry
        && string.Equals(action, "submit", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checked at submit rather than at save, because that is the moment a draft becomes part
    /// of the books. A draft is allowed to be wrong while someone is still working on it.
    /// </summary>
    public async Task<IReadOnlyList<string>> CheckAsync(EntityDefinition entity, Guid recordId) =>
        await _posting.CheckPostableAsync(recordId);
}
