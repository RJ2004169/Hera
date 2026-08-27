namespace Hera.Modules.Accounting;

/// <summary>
/// What a fiscal period in a given state will accept.
///
/// The three states are a sequence, not a switch. <c>Open</c> is ordinary trading.
/// <c>SoftClosed</c> is the gap between the month ending and the accounts being signed off:
/// day-to-day entries must stop so the figures hold still, but the corrections found while
/// reviewing them still have to land somewhere, and forcing those into the next month misstates
/// both months. <c>Closed</c> is after sign-off, when the figures have been reported and nothing
/// may move — a correction then is a reversing entry in a later period, never an edit to this one.
///
/// Which entries count as adjustments is controlled by who may write <c>is_adjustment</c>, using
/// the field-level permissions the platform already has, rather than by a role name hardcoded
/// here.
///
/// Kept separate from <see cref="GlPostingService"/> so the rule can be tested without a
/// database standing in the way — the same reason <see cref="StatementBuilder"/> is separate.
/// </summary>
public static class PeriodPolicy
{
    public const string Open = "Open";
    public const string SoftClosed = "SoftClosed";
    public const string Closed = "Closed";

    /// <summary>
    /// Reasons this entry may not post into a period in this state. Empty means it may.
    /// </summary>
    public static IEnumerable<string> Refusals(string status, bool isAdjustment)
    {
        if (string.Equals(status, Open, StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        if (string.Equals(status, SoftClosed, StringComparison.OrdinalIgnoreCase))
        {
            if (!isAdjustment)
            {
                yield return
                    "The fiscal period is soft-closed, so it accepts adjustments only. Mark this "
                    + "entry as an adjustment if it is a correction to the period being reviewed, "
                    + "or post it to an open period.";
            }

            yield break;
        }

        // Closed, and anything unrecognised. An unknown status is treated as refusing rather
        // than permitting: a typo in a period's state should stop the books, not open them.
        yield return $"The fiscal period is {status}, so nothing can be posted into it.";
    }
}
