using Hera.Core.Metadata;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Something a module does as a consequence of a transition succeeding.
///
/// The companion to <see cref="ITransitionGuard"/>: a guard decides whether a transition may
/// happen, an effect is part of what happening means. Submitting a sales invoice is not just a
/// state change — it is the moment the sale enters the books, and the ledger entry is not a
/// side effect of that so much as the point of it.
///
/// Effects run inside the transition's transaction. If one throws, the transition is rolled
/// back with it, because an invoice marked submitted with no corresponding ledger entry is
/// worse than one that failed outright.
/// </summary>
public interface ITransitionEffect
{
    bool AppliesTo(EntityDefinition entity, string action);

    Task ApplyAsync(EntityDefinition entity, Guid recordId);
}
