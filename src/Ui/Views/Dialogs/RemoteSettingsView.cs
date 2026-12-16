using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Messages;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// Settings ▸ Remote (brief-em3d-145 R-em3d145-8): the remote computers runs can be sent to, which kinds of work go to one, the
/// runs on the host selected, and that host's own limits. Everything it shows comes from <c>src/Design/Remote</c>, which the
/// <c>remote</c> verb reads too; every question to a host is asked off the UI thread, and an answer for a host no longer selected
/// is dropped.
/// </summary>
public sealed class RemoteSettingsView : UserControl
{
    /// <summary>What a host last said, kept for the session so the page does not empty each time it opens.</summary>
    private sealed class Seen
    {
        public HostStatus? Status;
        public string? Failure;
        public bool? Outlives;
        public IReadOnlyList<SolverReadiness>? Solvers;
        public (HostApp? App, string? Trouble)? App;
        public IReadOnlyList<RemoteRunRow>? Runs;
        public bool Testing;

        /// <summary>How far installing circuitRF there is, and what came of it.</summary>
        public string? Installing, NotInstalled;
    }

    /// <summary>The docs figure's host: what the page shows with one added and tested, with no connection made. Never set by the application.</summary>
    internal static (HostStatus Status, IReadOnlyList<SolverReadiness> Solvers, HostApp? App)? SampleForCapture { get; set; }

    private readonly RemoteHost? _sample = SampleForCapture?.Status.Host;

    private RemoteSettings Saved()
    {
        if (_sample is null) return RemoteSettings.Load();
        var s = new RemoteSettings();
        s.Add(_sample);
        foreach (var work in Enum.GetValues<RemoteWork>()) s.Choose(work, _sample);
        return s;
    }

    private static readonly Dictionary<string, Seen> Known = new(StringComparer.Ordinal);

    private readonly ListBox _hosts = new() { MaxHeight = 120, Margin = new(0, 6, 0, 0) };
    private readonly Button _test = Small("Test", "Connect, and look for circuitRF and the solvers there"), _remove = Small("Remove", "Forget this host");
    private readonly Grid _table = new() { ColumnDefinitions = new("110,*"), Margin = new(0, 8, 0, 0) };
    /// <summary>The kinds of work, each with the computer it runs on.</summary>
    private readonly (RemoteWork Work, string Name, ComboBox Choice)[] _kinds =
    [
        (RemoteWork.Circuit, "Circuit simulation", new() { FontSize = 11, MinWidth = 180 }),
        (RemoteWork.Planar, "Planar EM", new() { FontSize = 11, MinWidth = 180 }),
        (RemoteWork.Em3d, "3D EM (Palace, EMerge, openEMS)", new() { FontSize = 11, MinWidth = 180 }),
        (RemoteWork.Thermal, "Thermal", new() { FontSize = 11, MinWidth = 180 }),
    ];
    private readonly Border _runOn, _runs, _limits;
    private readonly TextBlock _runsTitle = Title(""), _limitsTitle = Title("");
    private readonly StackPanel _runsBody = new() { Spacing = 4 };
    private readonly Grid _limitsBody = new() { ColumnDefinitions = new("140,230,*") };
    private readonly SelectableTextBlock _limitsNote = Text("", 0.75);
    private bool _loading;

    public RemoteSettingsView()
    {
        var add = Small("Add Host…", "A computer you sign in to with SSH");
        add.Click += (_, _) => _ = AddAsync();
        _test.Click += (_, _) => { if (Selected is { } h) _ = TestAsync(h); };
        _remove.Click += (_, _) => _ = RemoveAsync();
        _hosts.SelectionChanged += (_, _) => { if (!_loading) { ShowHost(); _ = AskAsync(); } };
        foreach (var (work, _, choice) in _kinds)
            choice.SelectionChanged += (_, _) => { if (!_loading && choice.SelectedItem is ComboBoxItem item) RemoteSettings.Update(s => s.Choose(work, item.Tag as RemoteHost)); };

        var refresh = new Button
        {
            Content = new MaterialIcon { Kind = MaterialIconKind.Refresh, Width = 14, Height = 14 }, Padding = new(5, 3),
            Background = Brushes.Transparent, BorderThickness = new(0), VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(refresh, "Ask the host again");
        refresh.Click += (_, _) => _ = AskAsync();
        var runsHead = new DockPanel { Margin = new(0, 0, 0, 4) };
        DockPanel.SetDock(refresh, Avalonia.Controls.Dock.Right);
        runsHead.Children.Add(refresh);
        runsHead.Children.Add(_runsTitle);

        var runOn = new Grid { ColumnDefinitions = new("Auto,Auto") };
        foreach (var (_, name, choice) in _kinds)
        {
            int at = runOn.RowDefinitions.Count;
            runOn.RowDefinitions.Add(new(GridLength.Auto));
            var what = Text(name);
            (what.FontSize, what.VerticalAlignment, what.Margin) = (12, VerticalAlignment.Center, new(0, 0, 10, 0));
            choice.Margin = new(0, 2);
            Grid.SetRow(what, at);
            Grid.SetRow(choice, at);
            Grid.SetColumn(choice, 1);
            runOn.Children.AddRange([what, choice]);
        }

        _runOn = Group(Title("Run on"), runOn);
        _runs = Group(runsHead, _runsBody);
        _limits = Group(_limitsTitle, _limitsBody, _limitsNote);
        Content = new StackPanel
        {
            Children =
            {
                Group(Title("Hosts"), Text("A remote computer you sign in to with SSH, running Linux or macOS. Runs are made there and their results come back to this computer.", 0.75), _hosts,
                      new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(0, 8, 0, 0), Children = { add, _test, _remove } }, _table),
                _runOn, _runs, _limits,
            },
        };
        if (SampleForCapture is { } sample)
            Known[sample.Status.Host.Destination] = new() { Status = sample.Status, Outlives = true, Solvers = sample.Solvers, App = (sample.App, null), Runs = [] };
        Load();
        Loaded += (_, _) => { if (!_asked && _sample is null) { _asked = true; _ = AskAsync(); } };
        AttachedToVisualTree += (_, _) => RemoteSettings.Changed += OnSettingsChanged;
        DetachedFromVisualTree += (_, _) => RemoteSettings.Changed -= OnSettingsChanged;
    }

    private bool _asked;

    private void OnSettingsChanged() => Dispatcher.UIThread.Post(Load);

    private RemoteHost? Selected => (_hosts.SelectedItem as ListBoxItem)?.Tag as RemoteHost;

    private static Seen Of(RemoteHost h) => Known.TryGetValue(h.Destination, out var s) ? s : Known[h.Destination] = new();

    // ── building blocks ──────────────────────────────────────────────────────────────────────

    private static TextBlock Title(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private static SelectableTextBlock Text(string text, double opacity = 1)
        => new() { Text = text, FontSize = 11, Opacity = opacity, TextWrapping = TextWrapping.Wrap };

    private static Button Small(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 11, Padding = new(8, 3) };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static Border Group(params Control[] children)
    {
        var body = new StackPanel { Spacing = 2 };
        body.Children.AddRange(children);
        var b = new Border { BorderThickness = new(1), CornerRadius = new(6), Padding = new(10, 8), Margin = new(0, 0, 0, 8), Child = body };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("SystemChromeMediumLowColor", c => c is Color v ? new SolidColorBrush(v) : c));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("CrfTileBorderBrush"));
        return b;
    }

    // ── hosts ────────────────────────────────────────────────────────────────────────────────

    private void Load()
    {
        _loading = true;
        try
        {
            var settings = Saved();
            string? keep = Selected?.Destination ?? _kinds.Select(k => settings.HostFor(k.Work)).FirstOrDefault(h => h is not null)?.Destination;
            _hosts.Items.Clear();
            foreach (var h in settings.Hosts)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                row.Children.Add(new TextBlock { Text = h.Display, FontSize = 12 });
                if (h.Display != h.Destination) row.Children.Add(new TextBlock { Text = h.Destination, FontSize = 11, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
                _hosts.Items.Add(new ListBoxItem { Content = row, Tag = h, Padding = new(8, 4) });
            }
            _hosts.SelectedIndex = settings.Hosts.Count == 0 ? -1 : Math.Max(0, settings.Hosts.FindIndex(h => h.Destination == keep));
            foreach (var (work, _, choice) in _kinds)
            {
                choice.Items.Clear();
                choice.Items.Add(new ComboBoxItem { Content = "This computer" });
                foreach (var h in settings.Hosts) choice.Items.Add(new ComboBoxItem { Content = h.Display, Tag = h });
                var on = settings.HostFor(work);
                choice.SelectedIndex = on is null ? 0 : 1 + settings.Hosts.FindIndex(h => h.Destination == on.Destination);
            }
        }
        finally { _loading = false; }
        ShowHost();
    }

    private async Task AddAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await new AddRemoteHostDialog().ShowDialog<RemoteHost?>(owner) is not { } host) return;
        Load();
        _hosts.SelectedItem = _hosts.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as RemoteHost)?.Destination == host.Destination);
        await TestAsync(host);
    }

    private async Task RemoveAsync()
    {
        if (Selected is not { } host || TopLevel.GetTopLevel(this) is not Window owner) return;
        var saved = RemoteSettings.Load();
        var used = _kinds.Where(k => saved.HostFor(k.Work)?.Destination == host.Destination).Select(k => k.Name).ToList();
        int left = RemoteRunRecord.All().Count(r => r.Host.Destination == host.Destination && r.Debt == RemoteDebt.None);
        string text = $"Forget {host.Display}?" + (used.Count == 0 ? "" : $" {string.Join(" and ", used)} run{(used.Count == 1 ? "s" : "")} on it now, and go{(used.Count == 1 ? "es" : "")} back to this computer.") +
                      (left == 0 ? "" : $" {left} run{(left == 1 ? "" : "s")} started from this computer {(left == 1 ? "is" : "are")} still there. {(left == 1 ? "It is" : "They are")} collected when the workspace is next opened.");
        if (await new SaveChangesDialog(text, saveLabel: "Remove", dontSaveLabel: null, cancelLabel: "Cancel", title: "Remove Host", destructive: true)
                .ShowDialog<SaveChangesResult>(owner) != SaveChangesResult.Save) return;
        Known.Remove(host.Destination);
        RemoteSettings.Update(s => s.Remove(host));
    }

    /// <summary>R-em3d145-8 — connects, reads the computer, and looks for each solver.</summary>
    private async Task TestAsync(RemoteHost host)
    {
        var seen = Of(host);
        if (seen.Testing) return;
        seen.Testing = true;
        (seen.Failure, seen.Solvers, seen.App, seen.Status, seen.NotInstalled) = (null, null, null, null, null);
        ShowHost();
        try
        {
            var session = new SshSession(host);
            var test = await Task.Run(() => RemoteTest.Run(session));
            (seen.Status, seen.Outlives, seen.Failure) = (test.Status, test.Outlives, test.Refusal);
            if (test.Refusal is null)
            {
                ShowHost();
                seen.App = await Task.Run(() => HostApp.Check(session));
                ShowHost();
                seen.Solvers = await Task.Run(() => Em3dHostSolvers.Check(session));
                CircuitRF.Ui.Layout.Em.Em3dSolverInstallState.SetOnHost(host, await Task.Run(() => Em3dHostSolvers.ForRuns(seen.Solvers)));
                seen.Runs = await Task.Run(() => RemoteRuns.List(session, test.Status!, out _));
            }
        }
        finally { seen.Testing = false; }
        ShowHost();
    }

    /// <summary>R-em3d146-30 — this circuitRF's own release, put in the account on <paramref name="host"/>.</summary>
    private async Task InstallAppAsync(RemoteHost host, HostStatus status)
    {
        var seen = Of(host);
        if (seen.Installing is not null || seen.Testing) return;
        void Say(string text) => Dispatcher.UIThread.Post(() =>
        {
            if (seen.Installing is null) return;
            seen.Installing = text;
            if (Selected?.Destination == host.Destination) ShowHost();
        });
        (seen.Installing, seen.NotInstalled) = ("Looking…", null);
        ShowHost();
        try { seen.NotInstalled = await Updates.HostAppRelease.InstallAsync(new SshSession(host), status, Say); }
        catch (Exception e) when (e is not OperationCanceledException) { seen.NotInstalled = e.Message; }
        finally { seen.Installing = null; }
        if (seen.NotInstalled is null) await TestAsync(host); else if (Selected?.Destination == host.Destination) ShowHost();
    }

    /// <summary>The selected host's state and runs, asked again.</summary>
    private async Task AskAsync()
    {
        if (Selected is not { } host || Of(host).Testing) return;
        var seen = Of(host);
        var (status, runs, failure) = await Task.Run(() =>
        {
            var session = new SshSession(host);
            if (session.Status(out var bad) is not { } s) return (null, null, bad!.Sentence);
            var list = RemoteRuns.List(session, s, out bad);
            return ((HostStatus?)s, list, bad?.Sentence);
        });
        if (seen.Testing) return;
        (seen.Failure, seen.Runs) = (failure ?? status?.Unusable, runs ?? seen.Runs);
        if (status is not null) seen.Status = status;
        if (Selected?.Destination == host.Destination) ShowHost();
    }

    // ── what the selected host shows ─────────────────────────────────────────────────────────

    private void ShowHost()
    {
        var host = Selected;
        bool any = host is not null;
        _hosts.IsVisible = _test.IsVisible = _remove.IsVisible = _table.IsVisible = _runOn.IsVisible = _runs.IsVisible = _limits.IsVisible = any;
        if (host is null) return;
        var seen = Of(host);
        _test.IsEnabled = !seen.Testing;
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        string wait = seen.Testing ? "…" : seen.Failure is not null ? "—" : "Not tested yet";
        Row("Connection", seen.Failure ?? (seen.Status is not null ? "Connected" + (seen.Outlives == false ? ". " + RemoteTest.EndsAtLogout(host) : "") : seen.Testing ? "Connecting…" : "Not tested yet"));
        Row("Computer", seen.Status is { MemoryBytes: > 0 } s ? HostReport.Machine(s) : wait);
        const string Circuits = "circuitRF";
        if (seen.App is not { } app) Row(Circuits, seen.Testing && seen.Failure is null ? "Looking…" : wait);
        else if (seen.Installing is { } step) Row(Circuits, step);
        else if (seen.NotInstalled is { } why) Row(Circuits, why, link: "How to…");
        else if (app.App is not { } there) Row(Circuits, "Not found", link: "Install…", install: Offer());
        else Row(Circuits, $"{there.Version}, {(there.Against == "matches" ? "matches this computer" : $"{there.Against} than this computer's {HostApp.Here}")}" + (app.Trouble is { } trouble ? ". " + trouble : ""),
                 install: there.Against == "matches" ? null : Offer());
        Action? Offer() => _sample is null && seen.Status is { } on && HostAppInstall.Processor(on) is not null ? () => _ = InstallAppAsync(host, on) : null;
        foreach (var tool in Em3dHostSolvers.Tools)
        {
            var r = seen.Solvers?.FirstOrDefault(x => x.Tool == tool);
            string name = SolverDiscovery.For(tool).Name;
            if (r is null) Row(name, seen.Testing && seen.Failure is null ? "Looking…" : wait);
            else if (r.Installation is not { } i) Row(name, "Not found", link: "Install…");
            else Row(name, i.DescribeVersion() + (r.Refusal is { } why ? ". " + why : ""));
        }
        ShowRuns(host, seen);
        ShowLimits(host, seen);
    }

    private void Row(string name, string value, string? link = null, Action? install = null)
    {
        int at = _table.RowDefinitions.Count;
        _table.RowDefinitions.Add(new(GridLength.Auto));
        var label = Text(name, 0.75);
        label.Margin = new(0, 2);
        Grid.SetRow(label, at);
        _table.Children.Add(label);
        Control cell = Text(value);
        if (install is not null)
        {
            // R-em3d146-30: in this account there, by this computer; the host's own installation is not touched.
            var put = Small($"Install {HostApp.Here} on {Selected!.Display}", $"Downloads circuitRF {HostApp.Here} to this computer, checks it, and puts it in your account on {Selected.Display}. It needs no administrator there.");
            put.Click += (_, _) => install();
            cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cell, put } };
        }
        else if (link is not null)
        {
            var open = new Button { Content = link, FontSize = 11, Padding = new(4, 0), Background = Brushes.Transparent, BorderThickness = new(0) };
            open.Bind(ForegroundProperty, open.GetResourceObservable("SystemControlHyperlinkTextBrush"));
            ToolTip.SetTip(open, $"How to install {name}. It is installed on that computer, by you or whoever looks after it.");
            open.Click += (_, _) => DocLauncher.Open(Diagnostics.DocAnchors.HostSolver.Page, Diagnostics.DocAnchors.HostSolver.Anchor);
            cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { cell, open } };
        }
        cell.Margin = new(0, 2);
        Grid.SetRow(cell, at);
        Grid.SetColumn(cell, 1);
        _table.Children.Add(cell);
    }

    private void ShowRuns(RemoteHost host, Seen seen)
    {
        _runsTitle.Text = $"Runs on {host.Display}";
        _runsBody.Children.Clear();
        if (seen.Status is not { } s) { _runsBody.Children.Add(Text(seen.Testing ? "…" : seen.Failure is null ? "Asking…" : "Not known: the host did not answer.", 0.75)); return; }
        _runsBody.Children.Add(Text(HostReport.Queue(s)));
        foreach (string job in HostReport.Jobs(s)) _runsBody.Children.Add(Text(job, 0.75));
        if (seen.Runs is not { } runs) return;
        var head = Text(runs.Count == 0 ? "None of them was started from this computer." : "Started from this computer:");
        if (runs.Count == 0 && s.Jobs.Count == 0) return;
        head.Margin = new(0, 6, 0, 0);
        _runsBody.Children.Add(head);
        foreach (var run in runs) _runsBody.Children.Add(RunRow(run));
    }

    /// <summary>By run, so a row drawn again keeps what its buttons know.</summary>
    private readonly Dictionary<string, RunMeshButtons> _meshButtons = new(StringComparer.Ordinal);

    internal Control RunRow(RemoteRunRow run)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto,Auto,Auto") };
        var text = Text($"{run.Record.Title}, started {run.Record.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}: {run.Words}");
        text.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(text);
        bool going = run.State is RemoteRunState.Running or RemoteRunState.Waiting;
        // The same two a run has in Messages. Their answers are posted there too.
        {
            string key = run.Record.Key;
            if (!_meshButtons.TryGetValue(key, out var pair))
            {
                pair = new(run.Record.Host.Display, () => RemoteRunRecord.Load(key), () => WorkspaceLocator.For(this)?.Messages,
                           () => WorkspaceLocator.For(this)?.ShowMeshOfAsync(run.Record) ?? Task.CompletedTask, a => Avalonia.Threading.Dispatcher.UIThread.Post(a));
                _meshButtons[key] = pair;
                var dirs = HostMesh.RunDirectories(run.Record);
                if (run.Record.Work == RemoteWork.Circuit) pair.Mesh.Tip = "A circuit has no mesh";
                // A planar mesh and an FDTD grid are made here when asked for; any other is here only if it came from this run.
                else if (dirs.Count == 0 || dirs.Select(d => Path.Combine(d, GmshGeoWriter.MeshFile)).Any(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) > run.Record.Started.UtcDateTime))
                    pair.Here();
            }
            _ = pair.LookAsync();
            int at = 1;
            foreach (var button in pair.All)
            {
                var b = Small(button.Label, button.Tip ?? "");
                (b.Margin, b.MinWidth, b.HorizontalContentAlignment, b.DataContext) = (new(6, 0, 0, 0), button.MinWidth + 12, HorizontalAlignment.Center, button);
                b.Bind(ContentControl.ContentProperty, new Avalonia.Data.Binding(nameof(button.Label)));
                b.Bind(IsEnabledProperty, new Avalonia.Data.Binding(nameof(button.IsEnabled)));
                b.Bind(ToolTip.TipProperty, new Avalonia.Data.Binding(nameof(button.Tip)));
                ToolTip.SetShowOnDisabled(b, true);
                b.Click += async (_, _) => { await button.Invoke(); if (button == pair.Status) await AskAsync(); };
                Grid.SetColumn(b, at++);
                grid.Children.Add(b);
            }
        }
        void Act(int column, string label, string tip, bool enabled, Func<Task> act)
        {
            var b = Small(label, tip);
            (b.Margin, b.IsEnabled) = (new(6, 0, 0, 0), enabled);
            ToolTip.SetShowOnDisabled(b, true);
            b.Click += async (_, _) => { b.IsEnabled = false; await act(); await AskAsync(); };
            Grid.SetColumn(b, column);
            grid.Children.Add(b);
        }
        Act(3, "Collect", run.Followed ? "This run is being followed now, and its results come back by themselves." : "Follow this run and bring its results back",
            run.CanCollect, () =>
            {
                if (WorkspaceLocator.For(this) is { } workspace) _ = workspace.CollectRemoteRunAsync(run.Record);
                return Task.Delay(500);
            });
        Act(4, "Move Back", "Put this run behind the others waiting there", run.State == RemoteRunState.Waiting, () => Task.Run(() => RemoteRuns.Later(run.Record)));
        Act(5, going ? "Stop" : "Remove", going ? "End this run and remove it from the host" : "Remove this run and its results from the host", true,
            () => Task.Run(() => RemoteRuns.Remove(run.Record)));
        return grid;
    }

    private void ShowLimits(RemoteHost host, Seen seen)
    {
        _limitsTitle.Text = $"Host Configuration ({host.Display})";
        // An edit in progress is not thrown away by an answer that arrives meanwhile.
        if (_limitsBody.Children.OfType<TextBox>().Any(b => b.IsFocused)) return;
        _limitsBody.Children.Clear();
        _limitsBody.RowDefinitions.Clear();
        if (seen.Status?.Conf is not { } conf) { _limitsNote.Text = seen.Failure is null ? "Asking…" : "Not known: the host did not answer."; return; }
        _limitsNote.Text = conf.Problems.Count > 0 ? string.Join(" ", conf.Problems) : $"Kept on that computer, in {conf.UserPath}. They hold for every run sent there from any computer.";
        foreach (var key in HostConf.Keys)
        {
            int at = _limitsBody.RowDefinitions.Count;
            _limitsBody.RowDefinitions.Add(new(GridLength.Auto));
            bool locked = conf.Locked(key.Name);
            var label = Text(key.Name);
            label.VerticalAlignment = VerticalAlignment.Center;
            string set = conf.Admin.GetValueOrDefault(key.Name) ?? conf.User.GetValueOrDefault(key.Name) ?? "";
            Control box;
            if (key.YesNo)
            {
                var choice = new ComboBox { FontSize = 11, ItemsSource = new[] { "yes", "no" }, SelectedItem = conf.Value(key.Name), HorizontalAlignment = HorizontalAlignment.Stretch };
                choice.SelectionChanged += (_, _) => _ = SetLimitAsync(host, key.Name, (string?)choice.SelectedItem ?? "");
                box = choice;
            }
            else
            {
                var text = new TextBox { Text = set, PlaceholderText = key.Shown, FontSize = 11 };
                void Commit() { if ((text.Text ?? "").Trim() != set) _ = SetLimitAsync(host, key.Name, (text.Text ?? "").Trim()); }
                text.LostFocus += (_, _) => Commit();
                text.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null); e.Handled = true; } };
                box = text;
            }
            box.IsEnabled = !locked;
            box.Margin = new(0, 2, 10, 2);
            var meaning = Text(locked ? $"Set by that computer's administrator. {key.Meaning}" : key.Meaning, 0.75);
            meaning.VerticalAlignment = VerticalAlignment.Center;
            Control[] cells = [label, box, meaning];
            for (int c = 0; c < cells.Length; c++)
            {
                Grid.SetRow(cells[c], at);
                Grid.SetColumn(cells[c], c);
                _limitsBody.Children.Add(cells[c]);
            }
        }
    }

    private async Task SetLimitAsync(RemoteHost host, string key, string value)
    {
        if (Of(host).Status is not { } s) return;
        string? refusal = await Task.Run(() => s.Conf.Change(new SshSession(host), [new(key, value)]));
        await AskAsync();
        if (refusal is not null) _limitsNote.Text = refusal;
    }

    /// <summary>Shows what a host said, with no host asked: for a picture of the page.</summary>
    internal static void Show(RemoteHost host, HostStatus status, IReadOnlyList<SolverReadiness> solvers, IReadOnlyList<RemoteRunRow> runs)
        => Known[host.Destination] = new() { Status = status, Solvers = solvers, Runs = runs, Outlives = true };
}

/// <summary>Settings ▸ Remote ▸ Add Host…: what would be typed after <c>ssh</c>, and an optional name to show instead.</summary>
public sealed class AddRemoteHostDialog : Window
{
    private readonly TextBox _destination = new() { PlaceholderText = "you@lab-box", FontSize = 12 }, _name = new() { FontSize = 12, PlaceholderText = "optional" };
    private readonly TextBlock _why = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, MinHeight = 30 };

    public AddRemoteHostDialog()
    {
        (Title, Width, SizeToContent, WindowStartupLocation, CanResize) = ("Add Host", 420, SizeToContent.Height, WindowStartupLocation.CenterOwner, false);
        var grid = new Grid { ColumnDefinitions = new("90,*"), RowDefinitions = new("Auto,Auto") };
        void Put(Control c, int row, int column) { Grid.SetRow(c, row); Grid.SetColumn(c, column); c.Margin = new(0, 3); grid.Children.Add(c); }
        Put(new TextBlock { Text = "ssh", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, 0, 0);
        Put(_destination, 0, 1);
        Put(new TextBlock { Text = "Show as", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, 1, 0);
        Put(_name, 1, 1);
        var add = new Button { Content = "Add", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        add.Click += OnAdd;
        cancel.Click += (_, _) => Close(null);
        Content = new StackPanel
        {
            Margin = new(16), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Type what you would type after ssh. You sign in there with your own account and key.", FontSize = 12, TextWrapping = TextWrapping.Wrap },
                grid, _why,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, add } },
            },
        };
        Opened += (_, _) => _destination.Focus();
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        var host = RemoteHost.Parse(_destination.Text, _name.Text, out string? why);
        if (host is not null) RemoteSettings.Update(s => why = s.Add(host));
        if (why is null) Close(host);
        else _why.Text = why;
    }
}
