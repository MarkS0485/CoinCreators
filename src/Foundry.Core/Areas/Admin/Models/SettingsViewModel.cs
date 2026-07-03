using Foundry.Core.Services.Settings;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// One displayed setting on the Settings page. SECRETS ARE NEVER SENT AS PLAINTEXT: for a secret the
/// <see cref="Value"/> is empty and <see cref="HasValue"/> tells the view to render a masked placeholder.
/// The <see cref="Kind"/> drives the control: text box, on/off toggle, or fixed-choice dropdown  -  the
/// value shown is the EFFECTIVE one (DB overlay over <c>appsettings</c>/env), so it always matches what
/// the app actually uses.
/// </summary>
public sealed class SettingItemViewModel
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public bool IsSecret { get; init; }

    /// <summary>How this field renders/edits (text, bool toggle, or select).</summary>
    public SettingKind Kind { get; init; } = SettingKind.Text;

    /// <summary>Allowed values when <see cref="Kind"/> is <see cref="SettingKind.Select"/>.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>True when a value is set (for secrets, only this is exposed  -  never the plaintext).</summary>
    public bool HasValue { get; init; }

    /// <summary>The current value for NON-secret fields. Always empty for secrets.</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>Optional inline guidance shown under the field.</summary>
    public string? HelpText { get; init; }

    /// <summary>The effective value parsed as a bool  -  meaningful only when <see cref="Kind"/> is Bool.</summary>
    public bool BoolValue => bool.TryParse(Value, out var b) && b;

    public string? Placeholder { get; init; }

    /// <summary>Masked display string for a secret: bullets when set, empty when not.</summary>
    public string MaskedDisplay => IsSecret ? (HasValue ? "--------" : string.Empty) : Value;
}

/// <summary>A group of settings rendered as one themed card (Email, GitHub, ...).</summary>
public sealed class SettingsGroupViewModel
{
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<SettingItemViewModel> Items { get; init; } = [];
}

/// <summary>The Settings index: settings grouped into cards.</summary>
public sealed class SettingsViewModel
{
    public IReadOnlyList<SettingsGroupViewModel> Groups { get; init; } = [];
}

/// <summary>
/// One posted field on Save. For secrets the convention is "empty = leave unchanged; non-empty =
/// replace"; the protected blob is NEVER round-tripped through the form. An explicit
/// <see cref="Clear"/> flag lets the operator unset a secret.
/// </summary>
public sealed class SettingInput
{
    public string Key { get; set; } = string.Empty;
    public string? NewValue { get; set; }
    public bool IsSecret { get; set; }
    public bool Clear { get; set; }
}

/// <summary>The write-only POST model for the Settings form.</summary>
public sealed class SettingsSaveModel
{
    public List<SettingInput> Items { get; set; } = [];
}
