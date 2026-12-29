using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

/// <summary>Where a window's identity came from: the app itself, or its caption.</summary>
public enum WindowIdentitySource
{
    None,
    // Nothing but the window caption identified it, so a restore of it is a guess.
    Title,
    // The app exposed its own automation identity for the window.
    Automation
}

/// <summary>
/// What is known about a window's unsaved work. <see cref="Unreadable"/> and
/// <see cref="CleanNoSignal"/> are not <see cref="CleanChecked"/>: one is "it never
/// answered" and the other is "it answered nothing about documents". Only an app that
/// answered a document-state question may be reported as checked, and no probe
/// populates that today, because asking an arbitrary app whether it is saved would mean
/// reading its document.
/// </summary>
public enum WindowDocumentState
{
    Unreadable,
    Dirty,
    CleanNoSignal,
    CleanChecked
}

/// <summary>
/// The evidence behind a window's unsaved-work claim, kept so a guess can be told from a
/// fact. It records which app spoke and what it said, and never the window's text.
/// </summary>
public sealed record WindowEvidence
{
    public WindowIdentitySource Identity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutomationId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WindowClass { get; init; }

    public WindowDocumentState Document { get; init; }

    // The image name of the app that owns the window: the app whose claim this is.
    public string App { get; init; } = "";

    // Why this state was recorded, in words a person can check. Never holds window text.
    public string Basis { get; init; } = "";

    [JsonIgnore] public bool Guessed => Identity != WindowIdentitySource.Automation;

    /// <summary>One short tag for the capture review row, or empty when there is nothing to say.</summary>
    [JsonIgnore] public string Tag =>
        Document == WindowDocumentState.Unreadable ? "Unsaved state unknown" :
        Guessed ? "Title only, no app identity" : "";

    internal bool Valid() => Enum.IsDefined(typeof(WindowIdentitySource), Identity) &&
        Enum.IsDefined(typeof(WindowDocumentState), Document) &&
        App.Length <= 260 && Basis.Length <= 300 &&
        (AutomationId is null || AutomationId.Length <= 300) && (WindowClass is null || WindowClass.Length <= 300);
}
