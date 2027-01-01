#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private DesktopPreferences? _preferences;
    private CaptureHistoryRow[] _allRows = [];
    private TextBox? _filter;
    private ComboBox? _view;
    private Button? _organize;
    private Grid? _tools;
    private Button? _drill;
    private bool _editing;

    private void ConfigureOrganizer(StackPanel actions)
    {
        ConfigureSchedule(actions);
        var tools = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // "Check" could mean four things on this screen. It checks which captured items are still
        // available and how they differ from the capture before, without opening anything.
        _drill = new Button { Content = L("Check availability", "تحقق من التوفر"), IsEnabled = false };
        AutomationProperties.SetName(_drill, L("Check which captured items are available now, without opening anything", "تحقق من العناصر المتاحة الآن دون فتح أي منها"));
        AutomationProperties.SetAutomationId(_drill, "DesktopDrill");
        _drill.Click += RunDrill;
        Grid.SetColumn(_drill, 1);
        tools.Children.Add(_drill);
        // The search box lives in the history card it filters, so it gets that card's width in
        // every language instead of a star column that clipped its placeholder to "...or work".
        _filter = new TextBox { PlaceholderText = L("Search history, notes or workspaces", "البحث في السجل والملاحظات ومساحات العمل"),
            MaxLength = 240, MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(_filter, _filter.PlaceholderText);
        _view = new ComboBox { ItemsSource = new[] { L("All", "الكل"), L("Pinned", "المثبتة"), L("Workspaces", "مساحات العمل") },
            SelectedIndex = 0, MinWidth = 96 };
        AutomationProperties.SetName(_view, L("Filter history", "تصفية السجل"));
        _organize = new Button { Content = L("Settings", "الإعدادات") };
        AutomationProperties.SetAutomationId(_organize, "DesktopOrganize");
        _filter.TextChanged += (_, _) => ApplyHistoryFilter();
        _view.SelectionChanged += (_, _) => ApplyHistoryFilter();
        _organize.Click += EditPreferences;
        Grid.SetColumn(_organize, 0);
        // The filter changes what the list shows, so it lives with the list, next to the search box,
        // and not in the row of buttons that act on a selected snapshot.
        Grid.SetColumn(_view, 0);
        Grid.SetColumn(_filter, 1);
        HistorySearch.Children.Add(_view);
        HistorySearch.Children.Add(_filter);
        tools.Children.Add(_organize);
        _tools = tools;
        actions.Children.Insert(1, tools);
    }

    private static string? RowKey(CaptureHistoryRow? row) =>
        row is { CanRestore: true, Digest: { } digest } ? DesktopPreferences.Key(row.Id, digest) : null;

    private void ApplyHistoryFilter()
    {
        if (_filter is null || _view is null || !_visiblePage || _phase != Phase.History) return;
        var query = _filter.Text.Trim();
        var visible = new List<CaptureHistoryRow>();
        foreach (var row in _allRows)
        {
            var entry = _preferences?.Items.GetValueOrDefault(RowKey(row) ?? "");
            if (_view.SelectedIndex == 1 && entry?.Pinned != true) continue;
            if (_view.SelectedIndex == 2 && string.IsNullOrEmpty(entry?.Workspace)) continue;
            var title = entry is { Workspace.Length: > 0 } ? entry.Workspace + " · " + row.Title : row.Title;
            if (entry?.Pinned == true) title = L("Pinned · ", "مثبتة · ") + title;
            var details = entry is { Note.Length: > 0 } ? row.Details + " · " + entry.Note : row.Details;
            var shown = row with { Title = title, Details = details };
            if (shown.AccessibleName.Contains(query, StringComparison.CurrentCultureIgnoreCase)) visible.Add(shown);
        }
        var selected=RowKey(History.SelectedItem as CaptureHistoryRow);
        History.ItemsSource = visible.ToArray();
        History.SelectedItem=visible.FirstOrDefault(r=>r.CanRestore && RowKey(r)==selected)
            ?? visible.FirstOrDefault(r=>r.CanRestore);
        UpdateOrganizer();
    }

    private void UpdateOrganizer()
    {
        if (_tools is null || _organize is null) return;
        ShowScheduleControls();
        _tools.Visibility = MayReviewDesktopReport ? Visibility.Visible : Visibility.Collapsed;
        // The quick panel owns the history card's right corner on the dashboard, so the search
        // box stands down there rather than overlapping it.
        HistorySearch.Visibility = MayReviewDesktopReport && QuickPanel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        if (_drill is not null) _drill.IsEnabled = History.SelectedItem is CaptureHistoryRow { CanRestore: true };
        _organize.IsEnabled = _preferences is not null && !_editing;
        _organize.Content = RowKey(History.SelectedItem as CaptureHistoryRow) is null
            ? L("Settings", "الإعدادات") : L("Edit capture", "تعديل اللقطة");
    }

    private async void RunDrill(object sender, RoutedEventArgs args)
    {
        if (!MayReviewDesktopReport || History.SelectedItem is not CaptureHistoryRow { CanRestore: true, Digest: { } digest } row)
            return;
        int index = Array.FindIndex(_allRows, r => r.Id == row.Id && r.Digest == digest);
        if (index < 0) return;
        var previous = _allRows.Skip(index + 1).FirstOrDefault(r => r.CanRestore);
        using var request = StartRequest();
        Status.Text = L("Checking without opening anything…", "جارٍ التحقق دون فتح أي عنصر…");
        try
        {
            var result = await Task.Run(() => DesktopDrill.Evaluate(LocalCaptureStore.OpenProfile(_profile),
                row.Id, digest, previous?.Id, previous?.Digest, request.Token), request.Token);
            if (!Current(request) || !ReferenceEquals(row, History.SelectedItem) || !MayReviewDesktopReport) return;
            Status.Text = L($"Available now: {result.Available}/{result.Checked}. No launches.",
                $"المتاح الآن: {result.Available}/{result.Checked}. لم يُفتح أي عنصر.") +
                L($" Excluded by current settings: {result.ExcludedNow}.", $" مستبعد حاليًا: {result.ExcludedNow}.") +
                (result.Added is int added && result.Removed is int removed
                    ? L($" Compared with the previous readable capture: {added} added, {removed} removed.",
                        $" بالمقارنة مع اللقطة المقروءة السابقة: {added} أُضيفت، {removed} أُزيلت.") : "");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidDataException)
        {
            if (Current(request) && ReferenceEquals(row, History.SelectedItem))
                Status.Text = L("Could not verify the selected captures. [D01]", "تعذّر التحقق من اللقطات المحددة. [D01]");
        }
        finally { Complete(request); }
    }

    private void ShowOrganizedRows(CaptureHistoryRow[] rows)
    {
        if (_tools is null) return;
        _allRows = rows;
        try { _preferences = DesktopPreferenceStore.ForCurrentUser().Read(); }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidDataException)
        {
            _preferences = null;
            Status.Text = L("Settings unavailable. Captures are unchanged. [S01]", "الإعدادات غير متاحة. لم تتغير اللقطات. [S01]");
        }
        ApplyPalette(_preferences);
        ApplyHistoryFilter();
        UpdateDashboard();
        _=RefreshScoreAsync();
    }

    private async void EditPreferences(object sender, RoutedEventArgs args)
    {
        if (!MayReviewDesktopReport || _editing || _preferences is not { } prefs || XamlRoot is not { } root) return;
        bool onlyExclusions=sender is "Exclusions";
        bool global=onlyExclusions || sender is "Settings";
        var key = global?null:RowKey(History.SelectedItem as CaptureHistoryRow);
        var old = prefs.Items.GetValueOrDefault(key ?? "") ?? new DesktopAnnotation(false, "", "");
        var theme = new ComboBox { Header = L("Capture appearance", "مظهر الالتقاط"),
            ItemsSource = new[] { L("System", "النظام"), L("Light", "فاتح"), L("Dark", "داكن") }, SelectedIndex = prefs.Theme };
        var note = new TextBox { Header = L("Note", "ملاحظة"), Text = old.Note, MaxLength = 500 };
        var name = new TextBox { Header = L("Workspace name", "اسم مساحة العمل"), Text = old.Workspace, MaxLength = 64 };
        var pin = new CheckBox { Content = L("Pin this capture", "تثبيت هذه اللقطة"), IsChecked = old.Pinned };
        var panel = new StackPanel { Spacing = 10 };
        if (key is not null)
        {
            panel.Children.Add(name);
            panel.Children.Add(note);
            panel.Children.Add(pin);
            if(History.SelectedItem is CaptureHistoryRow {Digest:{ } savedHash} selectedRecord && sender is not "NewWorkspace")
            {
                var clearName=new Button {Content="Remove workspace name on Save"};
                clearName.Click+=(_,_)=>name.Text="";
                var clearNote=new Button {Content="Remove note on Save"};
                clearNote.Click+=(_,_)=>note.Text="";
                panel.Children.Add(clearName);
                panel.Children.Add(clearNote);
                var archive=new Button {Content="Archive snapshot…",IsEnabled=!old.Pinned && prefs.UndoKey!=key};
                archive.Click+=async (_,_)=>await MoveHistoryAsync(archive,LocalCaptureStore.OpenProfile(_profile),selectedRecord.Id,savedHash,false);
                panel.Children.Add(archive);
            }
        }
        panel.Children.Add(theme);
        var palette = ProtectionChoice(L("Colour palette","لوحة الألوان"),PaletteNames);
        palette.SelectedIndex=prefs.Palette;
        panel.Children.Add(palette);
        var language = ProtectionChoice(L("Language after restart","اللغة بعد إعادة التشغيل"),NativeLanguage.Names);
        language.SelectedIndex=prefs.Language;
        panel.Children.Add(language);
        var exclusions = new TextBox
        {
            Header = L("Capture exclusions", "استثناءات الالتقاط"),
            PlaceholderText = L("One app.exe or full folder path per line", "اسم تطبيق بصيغة exe أو مسار مجلد كامل في كل سطر"),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 78, MaxHeight = 150,
            Text = string.Join("\r", prefs.Exclusions)
        };
        AutomationProperties.SetAutomationId(exclusions, "DesktopExclusions");
        var sites = new TextBox { Header=L("Excluded domains or exact web addresses","المواقع المستبعدة"),
            PlaceholderText="example.org", Text=string.Join("\r",prefs.Protection.BlockedSites),
            AcceptsReturn=true, TextWrapping=TextWrapping.Wrap,MinHeight=96 };
        AutomationProperties.SetAutomationId(sites,"StudioExcludedSites");
        if(onlyExclusions) panel.Children.Clear();
        if(global && !onlyExclusions)
        {
            var protect=new Button {Content=L("Snapshot timing, restore, browser and storage settings","إعدادات الحماية والاستعادة")};
            protect.Click+=(_,_)=>OpenSection("Protection");
            panel.Children.Insert(0,protect);
            var defaults=new Button {Content="Reset appearance and language"};
            defaults.Click+=(_,_)=>{theme.SelectedIndex=palette.SelectedIndex=language.SelectedIndex=0;};
            panel.Children.Add(defaults);
            var shortcut=new Button {Content="Add desktop shortcut now"};
            shortcut.Click+=(_,_)=>{
                try
                {
                    const string name="Session Recovery Studio 5.3.lnk";
                    string menu=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    string desk=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if(menu.Length==0 || desk.Length==0) throw new IOException();
                    string source=Path.Combine(menu,name);
                    var check=Type.GetTypeFromProgID("WScript.Shell")??throw new IOException();
                    dynamic shell=Activator.CreateInstance(check)??throw new IOException();
                    if(!File.Exists(source) || !File.Exists(Environment.ProcessPath)) throw new IOException();
                    dynamic target=shell.CreateShortcut(source);
                    if(!string.Equals((string)target.TargetPath,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) ||
                        !string.IsNullOrEmpty((string)target.Arguments)) throw new IOException();
                    File.Copy(source,Path.Combine(desk,name),false);
                    PageHint.Text="Desktop shortcut created. It stays until you remove it.";
                }
                catch(Exception ex) when(ex is not OutOfMemoryException) {PageHint.Text="Shortcut unavailable or already present [S06]. No replacement made.";}
            };
            panel.Children.Add(shortcut);
            LocalFiles(panel);
            panel.Children.Insert(1,ReportText("Save edits before switching pages. Unsaved changes will be discarded."));
        }
        panel.Children.Add(exclusions);
        if(onlyExclusions)
        {
            panel.Children.Add(sites);
            panel.Children.Add(ReportText("One domain or exact web address per line, without queries or fragments. Site exclusions require Smart or Captured mode for browser recovery."));
        }
        panel.Children.Add(ReportText(L("Hide matching app names and everything under listed folders from future manual and periodic captures. Use up to 64 lines. Existing history stays unchanged.",
            "استبعد أسماء التطبيقات المطابقة وكل ما بداخل المجلدات المحددة من عمليات الالتقاط اليدوية والدورية القادمة. الحد الأقصى 64 سطرًا. لن يتغير السجل الحالي.")));
        panel.Children.Add(ReportText(L("Saved for this Windows account only. Earlier protected revisions are retained.",
            "تُحفظ لهذا الحساب فقط مع الاحتفاظ بالإصدارات السابقة المحمية.")));
        if(sender is "NewWorkspace")
        {
            panel.Children.Clear();
            panel.Children.Add(ReportText("Your snapshot is saved. Give it a unique name to keep it under Workspaces. Cancel leaves it in Snapshots."));
            panel.Children.Add(name);
            panel.Children.Add(note);
            panel.Children.Add(pin);
        }
        var dialog = new ContentDialog { XamlRoot = root, Title = sender is "NewWorkspace"?"Name this workspace":onlyExclusions?"Exclusions":global?"Settings":_organize?.Content,
            Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
            PrimaryButtonText = L("Save", "حفظ"), CloseButtonText = L("Cancel", "إلغاء"),
            DefaultButton = ContentDialogButton.Close, FlowDirection = this.FlowDirection };
        _editing = true;
        try
        {
            if (await ShowPageAsync(dialog) != ContentDialogResult.Primary || !MayReviewDesktopReport ||
                !ReferenceEquals(_preferences, prefs) || (!global && key != RowKey(History.SelectedItem as CaptureHistoryRow))) return;
            if(sender is "NewWorkspace" && string.IsNullOrWhiteSpace(name.Text))
            {
                Status.Text=L("Snapshot saved without a name. Use Snapshots → Edit capture to name it.","حُفظت اللقطة بلا اسم. استخدم اللقطات ← تعديل اللقطة لتسميتها.");
                return;
            }
            var entry = new DesktopAnnotation(pin.IsChecked == true, name.Text.Trim(), note.Text.Trim());
            var rules = exclusions.Text.Replace('\r', '\n').Split('\n',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Length > 3 && line.EndsWith('\\') ? line[..^1] : line)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var updated = prefs.Edit(onlyExclusions?prefs.Theme:theme.SelectedIndex, key, entry, rules) with {Palette=onlyExclusions?prefs.Palette:palette.SelectedIndex,Language=onlyExclusions?prefs.Language:language.SelectedIndex};
            if(onlyExclusions)
            {
                var domains=sites.Text.Replace('\r','\n').Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(domains.Length>0 && prefs.Protection.Browser==3)
                {
                    Status.Text=L("Switch Native browser recovery to Smart before adding site rules. No changes saved. [S04]","بدّل استعادة المتصفح الأصلية إلى الذكي قبل إضافة قواعد المواقع. لم يُحفظ شيء. [S04]");
                    return;
                }
                updated=updated with {Protection=prefs.Protection with {BlockedSites=domains}};
            }
            using (var lease = LocalCaptureStore.OpenProfile(_profile).CreateCheckpointWriteLease().TryAcquire()
                ?? throw new IOException())
                DesktopPreferenceStore.ForCurrentUser().Write(updated);
            _preferences = updated;
            ApplyPalette(updated);
            ApplyHistoryFilter();
            Status.Text = L("Saved locally.", "تم الحفظ محليًا.");
        }
        catch (InvalidDataException)
        {
            Status.Text = L("Check the exclusion rules and use a unique workspace name. [S02]", "تحقق من الاستثناءات واستخدم اسمًا فريدًا. [S02]");
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Status.Text = L("Could not save. Reopen history and try again. [S03]", "تعذر الحفظ. أعد فتح السجل وحاول مجددًا. [S03]");
        }
        finally
        {
            _editing=false;
            if(sender is "NewWorkspace" && _view!=null && _section=="Workspaces") _view.SelectedIndex=2;
            UpdateOrganizer();
        }
    }
}
#endif
