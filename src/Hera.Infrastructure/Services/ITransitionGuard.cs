using Hera.Core.Metadata;

namespace Hera.Infrastructure.Services;

/// <summary>
/// A check a module can insist on before a workflow transition is allowed.
///
/// This exists because the platform had started to know things it should not. The generic
/// data API contained <c>if (entityDef.Name == "gl_entry")</c> — the engine reaching into a
/// specific module's business rules. That is how a module stops being separable: not in one
/// dramatic step, but one hardcoded name at a time.
///
/// The engine now offers a seam and modules fill it. The platform knows that guards exist; it
/// does not know what any of them are for.
///
/// Guards run before the transition and can only refuse it. They are not a place to perform
/// side effects — a transition that half-happened because a guard wrote something is worse
/// than one that was simply refused.
/// </summary>
public interface ITransitionGuard
{
    /// <summary>
    /// Whether this guard has anything to say about the transition being attempted.
    /// Matching on the entity's name is fine here; the point is that the *engine* does not.
    /// </summary>
    bool AppliesTo(EntityDefinition entity, string action);

    /// <summary>
    /// Problems that prevent the transition, or empty to allow it. Every problem is returned
    /// rather than just the first, so someone fixing an entry sees the whole list at once.
    /// </summary>
    Task<IReadOnlyList<string>> CheckAsync(EntityDefinition entity, Guid recordId);
}
