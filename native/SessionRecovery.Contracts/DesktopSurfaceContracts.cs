using SessionRecovery.Core;

/// <summary>
/// The desktop surface the old product also had: media resume and open documents.
/// Both are pure decisions here, so they can be proved without a window.
/// </summary>
internal static class DesktopSurfaceContracts
{
    internal static void Run(Action<bool, string> check)
    {
        // ---- VLC resume ---------------------------------------------------
        VlcSample Sample(int pid, long start, string file, int saved, double cpu, long tick, int position) =>
            new(pid, start, file, saved, cpu, tick, position);

        var first = Sample(100, 1, @"C:\Media\Film.mkv", 600, 1000, 100_000, 600);
        check(VlcPlayback.Estimate(null, first, true) == 600,
            "a first VLC sample reports the position the player itself saved");
        check(VlcPlayback.Estimate(null, first, false) == 0,
            "without auto resume a first VLC sample reports no position");

        var later = Sample(100, 1, @"C:\Media\Film.mkv", 600, 5200, 130_000, 600);
        check(VlcPlayback.Estimate(first, later, true) == 630,
            "a playing VLC adds the elapsed seconds to the saved position");
        check(VlcPlayback.Estimate(first, later, false) == 0,
            "without auto resume a playing VLC still reports no position");

        var paused = Sample(100, 1, @"C:\Media\Film.mkv", 600, 1000, 130_000, 600);
        check(VlcPlayback.Estimate(first, paused, true) == 600,
            "a paused VLC holds the saved position instead of drifting with the clock");

        check(VlcPlayback.Estimate(first, later with { ProcessId = 101 }, true) == 600 &&
            VlcPlayback.Estimate(first, later with { File = @"C:\Media\Other.mkv" }, true) == 600 &&
            VlcPlayback.Estimate(first, later with { Start = 2 }, true) == 600 &&
            VlcPlayback.Estimate(first, later with { Saved = 900 }, true) == 900,
            "a different VLC session falls back to the saved position");

        check(VlcPlayback.Estimate(first, later with { Tick = 99_000 }, true) == 600 &&
            VlcPlayback.Estimate(first, later with { Tick = 130_000 + 31 * 60 * 1000 }, true) == 600 &&
            VlcPlayback.Estimate(first, later with { CpuMs = 900 }, true) == 600,
            "a backwards clock, a long gap or a falling CPU time never becomes an estimate");

        check(VlcPlayback.Estimate(first with { Position = 0 }, later with { Position = 0 }, true) == 0,
            "a player that never reported a position is not given one");

        var nearEnd = Sample(100, 1, @"C:\Media\Film.mkv", 600, 1000, 0, 2_147_400);
        check(VlcPlayback.Estimate(nearEnd, nearEnd with { CpuMs = 5000, Tick = 120_000 }, true) == 2_147_484,
            "the VLC estimate is capped instead of overflowing the player's range");

        // ---- open documents -----------------------------------------------
        check(WorkspaceFiles.Recognized("notepad++.exe") && WorkspaceFiles.Recognized("sublime_text.exe") &&
            WorkspaceFiles.Recognized("code.exe") && WorkspaceFiles.Recognized("cursor.exe") &&
            WorkspaceFiles.Recognized("windowsterminal.exe") && WorkspaceFiles.Recognized("idea64.exe") &&
            !WorkspaceFiles.Recognized("notepad.exe") && !WorkspaceFiles.Recognized("explorer.exe"),
            "only the editors and terminals the old product reopened are recognized");

        check(WorkspaceFiles.Format("notepad++.exe", @"C:\Work\Draft.txt") &&
            WorkspaceFiles.Format("sublime_text.exe", @"C:\Work\Notes.md") &&
            WorkspaceFiles.Format("idea64.exe", @"C:\Work\Project") &&
            !WorkspaceFiles.Format("notepad++.exe", @"relative\Draft.txt") &&
            !WorkspaceFiles.Format("notepad++.exe", @"C:\") &&
            !WorkspaceFiles.Format("notepad++.exe", "C:\\Work\\Bad\u202e.txt") &&
            !WorkspaceFiles.Format("notepad.exe", @"C:\Work\Draft.txt"),
            "a document is accepted only as an ordinary local path for a known editor");

        check(WorkspaceFiles.Format("vlc.exe", @"C:\Media\Film.mkv") &&
            WorkspaceFiles.Format("vlc.exe", @"C:\Media\Track.flac") &&
            !WorkspaceFiles.Format("vlc.exe", @"C:\Media\Notes.txt"),
            "VLC carries media files, not arbitrary documents");

        check(WorkspaceFiles.Format("windowsterminal.exe", @"C:\Windows\System32") &&
            !WorkspaceFiles.Format("windowsterminal.exe", @"C:\Windows\System32;whoami"),
            "a terminal entry cannot smuggle a command through the document path");

        var terminalLines = string.Join('\n', Enumerable.Range(0, 20).Select(i => $@"C:\Work\Tab{i}"));
        check(new AppContextData(null, false, 0, terminalLines, 0).Valid("windowsterminal.exe") &&
            !new AppContextData(null, false, 0, terminalLines + "\n" + @"C:\Work\Tab20", 0).Valid("windowsterminal.exe"),
            "a terminal keeps at most twenty tabs and refuses the twenty-first");
        check(!new AppContextData(null, false, 0, @"C:\Work;whoami", 0).Valid("windowsterminal.exe") &&
            new AppContextData(null, false, 0, @"C:\Work\Tab", 0).Valid("windowsterminal.exe"),
            "a terminal entry is a folder, never a command line");

        check(!WorkspaceFiles.Accessible("notepad++.exe", @"C:\Work\Draft.txt") || OperatingSystem.IsWindows(),
            "the accessibility check is Windows-only and never claims a file off Windows");
    }
}
