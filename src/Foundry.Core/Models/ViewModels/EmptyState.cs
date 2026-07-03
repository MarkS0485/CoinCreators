namespace Foundry.Core.Models.ViewModels;

/// <summary>
/// View model for the shared <c>_EmptyState</c> partial  -  the "you have no X yet -> do Y" card
/// shown on the Coins, Orders and Support list pages when the list is empty. One card style,
/// one CTA convention, everywhere.
/// </summary>
public sealed class EmptyState
{
    /// <summary>The empty-state message (e.g. "You haven't submitted any coins yet.").</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The call-to-action link text (e.g. "Submit your first one.").</summary>
    public string CtaText { get; init; } = string.Empty;

    /// <summary>The call-to-action href.</summary>
    public string CtaHref { get; init; } = "#";
}
