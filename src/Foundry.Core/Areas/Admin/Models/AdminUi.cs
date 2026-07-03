using System;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>Semantic intent behind a status or action  -  drives the colour everywhere.</summary>
public enum UiIntent
{
    /// <summary>Good / done (green).</summary>
    Success,
    /// <summary>Failure / destructive (red).</summary>
    Danger,
    /// <summary>In progress / needs attention (yellow).</summary>
    Warning,
    /// <summary>Informational / navigational (blue . primary).</summary>
    Info,
    /// <summary>Neutral (gray).</summary>
    Neutral
}

/// <summary>
/// Single source of truth for admin badge/button colours and human-readable enum text.
/// Replaces the per-view ad-hoc status->colour mapping so "Queued" (etc.) looks the same
/// on every page. Colour rule: green=success, red=failure/destructive, yellow=in-progress,
/// blue=info/navigation, gray=neutral.
/// </summary>
public static class AdminUi
{
    // Checked in order; first match wins. "unpaid" must beat green's "paid", so it lives in Warning.
    private static readonly string[] WarningWords =
        { "queued", "building", "awaiting", "pending", "submitted", "processing", "coming", "blocked", "draining", "review", "hold", "unpaid", "partial" };
    private static readonly string[] DangerWords =
        { "failed", "fail", "cancel", "expired", "rejected", "banned", "error", "declined", "void", "offline", "refused", "locked" };
    private static readonly string[] SuccessWords =
        { "ready", "paid", "resolved", "active", "confirmed", "updated", "complete", "approved", "enabled", "settled", "success", "live", "online", "delivered" };

    /// <summary>Classify any status enum into a colour intent by its name.</summary>
    public static UiIntent IntentOf(Enum value)
    {
        var n = value.ToString().ToLowerInvariant();
        if (ContainsAny(n, WarningWords)) return UiIntent.Warning;
        if (ContainsAny(n, DangerWords)) return UiIntent.Danger;
        if (ContainsAny(n, SuccessWords)) return UiIntent.Success;
        return UiIntent.Info;
    }

    /// <summary>CSS class for a status badge, e.g. <c>badge badge-green</c>.</summary>
    public static string StatusBadge(Enum value) => "badge " + BadgeClass(IntentOf(value));

    public static string BadgeClass(UiIntent intent) => intent switch
    {
        UiIntent.Success => "badge-green",
        UiIntent.Danger => "badge-red",
        UiIntent.Warning => "badge-yellow",
        UiIntent.Info => "badge-cyan",
        _ => "badge-gray"
    };

    /// <summary>CSS class for an action button, e.g. <c>btn btn-sm btn-green</c>.</summary>
    public static string ButtonClass(UiIntent intent, string size = "btn-sm") => $"btn {size} " + intent switch
    {
        UiIntent.Success => "btn-green",
        UiIntent.Danger => "btn-red",
        UiIntent.Warning => "btn-yellow",
        UiIntent.Info => "btn-primary",
        _ => "btn-white dark:btn-accent"
    };

    /// <summary>
    /// Background utility for a small status "dot" (the <c>&lt;span class="size-2 rounded-full ..."&gt;</c>
    /// health indicators on FarmTelemetry / WorkerHealth / Notifications). Single source of truth so
    /// those views stop hand-rolling their own green/yellow/red <c>Health()</c> mapping.
    /// </summary>
    public static string HealthDot(UiIntent intent) => intent switch
    {
        UiIntent.Success => "bg-green-500",
        UiIntent.Danger => "bg-red-500",
        UiIntent.Warning => "bg-yellow-500",
        UiIntent.Info => "bg-primary-500",
        _ => "bg-secondary/40 dark:bg-accent/40"
    };

    /// <summary>Classify a status enum and return its health-dot background utility in one call.</summary>
    public static string HealthDot(Enum value) => HealthDot(IntentOf(value));

    /// <summary>"AwaitingCustomer" -> "Awaiting customer"; "UpToDate" -> "Up to date".</summary>
    public static string Humanize(this Enum value) => HumanizeName(value.ToString());

    /// <summary>Split a PascalCase / camelCase identifier into a sentence-cased phrase.</summary>
    public static string HumanizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var sb = new System.Text.StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '_' || c == '-') { sb.Append(' '); continue; }
            bool boundary = i > 0 && char.IsUpper(c) &&
                (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (boundary) sb.Append(' ');
            sb.Append(c);
        }
        var words = sb.ToString().Trim();
        if (words.Length == 0) return words;
        // Sentence case: first letter upper, the rest lower (keeps all-caps acronym words intact).
        var parts = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            bool acronym = p.Length > 1 && p.ToUpperInvariant() == p; // e.g. "BTC", "API"
            if (acronym) continue;
            parts[i] = (i == 0)
                ? char.ToUpperInvariant(p[0]) + p.Substring(1).ToLowerInvariant()
                : p.ToLowerInvariant();
        }
        return string.Join(' ', parts);
    }

    private static bool ContainsAny(string haystack, string[] needles)
    {
        foreach (var w in needles)
            if (haystack.Contains(w, StringComparison.Ordinal)) return true;
        return false;
    }
}
