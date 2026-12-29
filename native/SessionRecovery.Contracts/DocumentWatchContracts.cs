using SessionRecovery.Core;

// The hook is the signal; this rule is the decision. These checks are the rate assertion:
// a window that announces itself a thousand times without changing what it says about
// unsaved work must produce one signal, not a thousand.
internal static class DocumentWatchContracts
{
    internal static void Run(Action<bool, string> check)
    {
        var rule = new DocumentWatchRule();
        var window = (nint)0x1234;
        int signals = 0;
        for (int i = 0; i < 1000; i++)
            if (rule.Observe(window, false) != DocumentSignal.None) signals++;
        check(signals == 1,
            "a thousand name changes with no transition signal once, when the window is first seen");
        check(rule.Count == 1, "a churning title does not grow the observed set");

        check(rule.Observe(window, true) == DocumentSignal.BecameDirty,
            "clean to dirty is the moment work becomes unsaved, so it signals");
        check(rule.Observe(window, true) == DocumentSignal.None,
            "the same transition does not signal twice");
        check(rule.Observe(window, false) == DocumentSignal.None,
            "dirty to clean is recorded but is not a checkpoint");
        check(rule.Observe(window, true) == DocumentSignal.BecameDirty,
            "a later clean to dirty is a new transition, not a repeat");

        check(rule.Observe((nint)0x2222, false) == DocumentSignal.SetChanged,
            "a window joining the desktop changes the set of open documents");
        check(rule.Forget(window) == DocumentSignal.SetChanged && rule.Forget(window) == DocumentSignal.None,
            "a window leaving the desktop changes the set once");

        var burst = new DocumentWatchRule();
        int opened = 0;
        for (int i = 0; i < 50; i++)
            if (burst.Observe((nint)(0x3000 + i), false) != DocumentSignal.None) opened++;
        check(opened == 50 && burst.Count == 50,
            "fifty windows opening are fifty set changes for the coordinator to coalesce, not one lost event");
    }
}
