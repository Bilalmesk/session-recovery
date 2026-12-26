using System.Globalization;

namespace SessionRecovery.Presentation;

public enum PreviewDepartureChoice { KeepEditing, Save, Discard }

// UI-thread state belonging to exactly one protection editor. The checkbox
// is compared to its saved baseline, not to the last click. The owner supplies
// the existing save/close path and completes only after its acceptance gate.
public sealed class PreviewDepartureGuard(bool savedPreview)
{
    public sealed class Request
    {
        internal Request(string? destination) => Destination=destination;
        public string? Destination { get; }
    }
    private Request? _pending;
    private Request? _resolving;
    private bool _closed;
    private string? _destination;

    public bool CloseFailed { get; private set; }
    public bool IsPrompting => _pending!=null || _resolving!=null;
    public bool NeedsConfirmation(bool currentPreview) => !_closed && savedPreview!=currentPreview;

    public Request? Begin(bool currentPreview,string? destination) =>
        NeedsConfirmation(currentPreview) && !IsPrompting ? _pending=new Request(destination) : null;

    public bool Resolve(Request request,PreviewDepartureChoice choice,Func<PreviewDepartureChoice,string?,bool> close)
    {
        if(_closed || _pending is null || !ReferenceEquals(_pending,request)) return false;
        _pending=null;
        if(choice is not (PreviewDepartureChoice.Save or PreviewDepartureChoice.Discard)) return false;
        _resolving=request;
        try { return close(choice,request.Destination); }
        finally { _resolving=null; }
    }

    public void Complete(string? destination,bool viewClosed=true)
    {
        if(_closed) return;
        _closed=true;
        CloseFailed=!viewClosed;
        _pending=null;
        // Only a single explicitly resolved request may route away. Normal
        // Save, Cancel and forced teardown complete with no destination.
        _destination=viewClosed && _resolving!=null && destination==_resolving.Destination?destination:null;
    }

    public string? TakeDestination(bool navigationAllowed=true)
    {
        var destination=_destination;
        _destination=null;
        return navigationAllowed?destination:null;
    }
}

public sealed record PreviewDepartureCopy(string Title,string Body,string Save,string Discard,string Keep,string Hint)
{
    public static PreviewDepartureCopy ForCulture(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName=="ar"
        ? new("حفظ تغييرات معاينات النوافذ؟",
            "لقد غيّرت خيار معاينات النوافذ اليدوية. الحفظ يطبّق جميع تعديلات الحماية في هذه الصفحة. التجاهل يلغي التعديلات غير المحفوظة فقط؛ الإجراءات الفورية لا تتأثر. إيقاف المعاينات يخفي المعاينات المحفوظة ولا يحذفها.",
            "حفظ التغييرات","تجاهل التغييرات","متابعة التحرير",
            "ينتظر الالتقاط التلقائي انتهاء التحرير. تغييرات المعاينات لا تُطبّق إلا بعد الحفظ. احفظ قبل تبديل الصفحات.")
        : new("Save changes to window previews?",
            "You changed the manual window-preview option. Saving applies all protection edits on this page. Discard only drops unsaved edits; immediate actions are unaffected. Turning previews off hides saved previews; it does not delete them.",
            "Save changes","Discard changes","Keep editing",
            "Automatic capture waits while you edit. Preview changes take effect only after Save. Save before switching pages.");
}
