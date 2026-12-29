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
/// What is known about a window's unsaved work. There is deliberately no "checked clean"
/// state here. The only way to ask an arbitrary app whether its document is saved is to
/// read the document, and a recovery tool that reads document contents to answer a
/// question is worse than one that says it does not know. Do not add that state back
/// without a producer and a way for the person to turn it off: it would sit beside
/// <see cref="CleanNoSignal"/> and <see cref="Unreadable"/> looking like a third kind of
/// clean, and the first person to fill it in will not weigh what filling it costs. The
/// one thing that could populate it is a per-app probe (Word and Excel through their own
/// automation, a VS Code extension), which is its own feature with its own argument about
/// what it reads, not a branch added here.
/// </summary>
public enum WindowDocumentState
{
    // The window never answered, so nothing is known: this is not clean.
    Unreadable,
    // The app's own name or the window caption marks unsaved changes.
    Dirty,
    // The window answered and says nothing about its document: no signal, not saved.
    CleanNoSignal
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

    /// <summary>
    /// What the row says. The row answers "is my work safe" and nothing else, so it carries
    /// a safety state or nothing at all. How the window was measured is a different
    /// question and belongs in <see cref="Detail"/>: a caveat repeated on most rows is a
    /// caveat nobody reads by the time it matters.
    /// </summary>
    [JsonIgnore] public string Tag => Document == WindowDocumentState.Unreadable ? "Unsaved state unknown" : "";

    /// <summary>
    /// What the detail says: the evidence, including that a restore of a caption-only
    /// window would be a guess. This is what the restore row shows, so a restore that
    /// guessed says so where the person decides.
    /// </summary>
    [JsonIgnore] public string Detail => Guessed
        ? "Identified by its caption only: this app reports no identity for the window, so restoring it is a guess. " + Basis
        : Basis;

    internal bool Valid() => Enum.IsDefined(typeof(WindowIdentitySource), Identity) &&
        Enum.IsDefined(typeof(WindowDocumentState), Document) &&
        App.Length <= 260 && Basis.Length <= 300 &&
        (AutomationId is null || AutomationId.Length <= 300) && (WindowClass is null || WindowClass.Length <= 300);
}
