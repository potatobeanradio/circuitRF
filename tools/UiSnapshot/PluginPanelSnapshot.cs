using Avalonia.VisualTree;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Plugins;
using CircuitRF.Ui.Plugins.Views;

/// <summary>
/// brief-plg-2 — a <c>panel</c> plugin's window, with the plugin really running (<c>--plugin-panel &lt;folder&gt;</c>).
/// <c>--plugin-state</c> picks what to show: <c>idle</c> (the first reply), <c>error</c> (the values
/// <c>--plugin-set</c> gives, from the start), <c>busy</c> (a second update that is never answered, with progress),
/// <c>stopped</c> (the process ended after its first reply) or <c>disabled</c> (a second reply that disables every
/// control). <c>--plugin-shift-check</c> measures every control before and after the disabling reply and fails if one
/// moved — gate 6. Only <c>busy</c>, <c>stopped</c> and <c>disabled</c> alter what the plugin said; each says how.
/// </summary>
static class PluginPanelSnapshot
{
    /// <summary>brief-plg-3: <paramref name="tab"/> selects that tab of the panel's tab strip;
    /// <paramref name="dragMarker"/> drops the first plot's bound marker 0 at that x (base SI) and
    /// <paramref name="dragHandle"/> drags the first layout's first grip that far along its axis (metres), each as the
    /// gesture's release does, and waits for the reply that follows — gate 3's drag, in the harness.</summary>
    public static int Run(string pluginDir, string state, IReadOnlyDictionary<string, string> sets, string? workspace,
                          bool shiftCheck, double? width, double? height, string output,
                          int? tab = null, double? dragMarker = null, double? dragHandle = null, string? action = null,
                          string? document = null, int? step = null, string? subWindow = null, (string Name, string Text)? typeInto = null, string? drag = null, int? subTab = null, string? picture = null)
    {
        var entry = PluginCatalog.Read(pluginDir, PluginSource.Linked);
        if (entry.Manifest is not { } manifest) { Console.Error.WriteLine(string.Join("\n", entry.Diagnostics)); return 1; }
        var (layout, diagnostics) = PluginLayoutReader.Read(manifest);
        if (layout is null) { Console.Error.WriteLine(string.Join("\n", diagnostics)); return 1; }
        if (shiftCheck) state = "disabled";

        string scratch = Path.Combine(Path.GetTempPath(), "crf-plg-snap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        // DOH-3: a plugin document opened in the panel, as File ▸ Open does it; --plugin-set changes it after.
        PluginDocumentContent? doc = null;
        if (document is not null)
        {
            var (read, why) = PluginDocument.Read(document);
            if (read is null) { Console.Error.WriteLine($"{document} {why}"); return 1; }
            doc = PluginDocument.Against(read, manifest);
            var merged = new Dictionary<string, string>(doc.Texts, StringComparer.Ordinal);
            foreach (var (k, v) in sets) merged[k] = v;
            sets = merged;
        }
        var controller = new PluginPanelController(manifest, () =>
        {
            var started = PluginSession.Start(entry, new PluginStartOptions
            {
                Trust = new PluginTrustStore([new KeyValuePair<string, bool>(entry.Directory, true)]),
                Policy = PluginPolicy.Resolve(null, null, _ => null),
                ScratchRoot = scratch, WorkspaceDir = workspace,
                Deadlines = new PluginDeadlines(TimeSpan.FromSeconds(20), Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan),
                Verbs = CircuitRF.Cli.PluginVerbs.Instance,      // brief-plg-4: host calls answered as the application answers them
            });
            if (!started.Ok) return PluginOutcome<IPluginPanelSession>.Fail(started.Failure!);
            var scripted = new Scripted(started.Value!, state, manifest);
            started.Value!.Progress += scripted.Raise;
            return PluginOutcome<IPluginPanelSession>.Of(scripted);
        }, new PluginPanelOptions
        {
            Context = new PluginParamContext(workspace),
            Initial = sets.Count > 0 ? sets : null,
            Post = a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background),
            InitialState = doc?.State,
            DocumentPath = document is null ? null : Path.GetFullPath(document),
        });

        var commands = manifest.Document is null ? null
            : new PluginDocumentCommands(() => Task.CompletedTask, () => Task.CompletedTask, () => Task.FromResult(false), () => Task.FromResult(false));
        var window = new PluginWindow(layout, controller, workspace, null, documents: commands);
        if (width is { } w) window.Width = w;
        if (height is { } h) window.Height = h;
        window.Show();
        controller.Open();
        // Text that cannot be sent is marked and never sent, so an error state may have no reply to wait for.
        Pump(window, () => controller.State.Reply is not null || controller.State.FieldErrors.Count > 0, "the first reply");

        if (tab is { } bt && window.ToolbarTabButtons is not null) window.ToolbarTab = bt;
        else if (tab is { } t)
            foreach (var strip in window.GetVisualDescendants().OfType<TabControl>().Take(1)) strip.SelectedIndex = t;
        if (step is { } st && window.StepLists.Count > 0) window.StepLists[0].SelectedIndex = st;
        Settle(window);
        if (subTab is { } sub && window.GetVisualDescendants().OfType<TabControl>().FirstOrDefault(c => c.IsEffectivelyVisible) is { } inner) { inner.SelectedIndex = sub; Settle(window); }
        // what Export… writes of the layout or image shown
        if (picture is not null)
        {
            var board = window.Views.Select(v => v.ViewControl).OfType<PluginLayoutViewControl>().First(v => v.IsEffectivelyVisible);
            var shown = board.Picture()!;
            var middle = board.Canvas.TranslatePoint(new Point(board.Canvas.Bounds.Width / 2, board.Canvas.Bounds.Height / 2), window)!.Value;
            window.MouseDown(middle, Avalonia.Input.MouseButton.Right); window.MouseUp(middle, Avalonia.Input.MouseButton.Right); Settle(window);
            Console.WriteLine("right-click menu: " + (board.Canvas.ContextMenu is { IsOpen: true } menu ? string.Join(", ", menu.Items.OfType<MenuItem>().Select(m => $"{m.Header}{(m.IsEnabled ? "" : " (off)")}")) : "not open"));
            var format = Path.GetExtension(picture) switch { ".pdf" => CircuitRF.Ui.Capture.WindowCaptureFormat.Pdf, ".png" => CircuitRF.Ui.Capture.WindowCaptureFormat.Bitmap, _ => CircuitRF.Ui.Capture.WindowCaptureFormat.Svg };
            File.WriteAllBytes(picture, CircuitRF.Ui.Capture.PictureCopy.Bytes(shown, format, CircuitRF.Ui.Capture.WindowCaptureSettings.Current())!);
        }
        if (drag is not null) DragSlider(window, controller, drag);
        if (typeInto is { } ti && !TypeIntoSlider(window, controller, ti.Name, ti.Text)) return 1;
        if (state == "marked")
        {
            // S2L-4: the legend dragged off its corner, a marker and a renamed trace on the first plot shown, and a second reply drawn over them.
            var view = window.Views.Select(v => v.ViewControl).OfType<PluginPlotViewControl>().First(v => v.PlotControl.Bounds.Width > 1 && TopLevel.GetTopLevel(v) is not null);
            var c = view.Display.Plots[0];
            var plot = view.Plot!;
            if (plot.PlotType == CircuitRF.Render.DataDisplay.PlotType.Rect) { c.LiftLegend(40, 60, default); c.EndBoxDrag(); }      // a Smith legend starts in its corner
            var trace = plot.Traces[^1];
            var tf = CircuitRF.Render.DataDisplay.PlotRenderer.BuildTransforms(plot, (view.PlotControl.Bounds.Width, view.PlotControl.Bounds.Height));
            var (px, py) = tf.PrimaryFromCanvas((float)view.PlotControl.Bounds.Width * 0.55f, (float)view.PlotControl.Bounds.Height * 0.5f);
            var near = trace.FindNearestTraceData(new System.Numerics.Vector2((float)px, (float)py), tf.XLog, tf)!.Value.NearestPoint;
            var spot = tf.ToCanvas(near.X, near.Y, false);
            var bound = plot.Traces.SelectMany(t => t.Markers).FirstOrDefault();
            view.PlotControl.HandleDoubleTapAt(new Point(spot.X, spot.Y));
            Settle(window);
            trace.Label = "renamed";
            // Clicked with the pointer, then stepped and let go from the keyboard, as a person does.
            var added = trace.Markers[^1];
            string Said() => $"{CircuitRF.Cli.PluginPlots.XOf(trace, added):R}, {(view.Display.MarkerInfoBoxes.Any(b => b.IsSelected) ? "selected" : "not selected")}";
            void Press(Key k) { window.KeyPress(k, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(k, RawInputModifiers.None, PhysicalKey.None, null); Settle(window); }
            void Click(Point at)
            {
                var p = view.PlotControl.TranslatePoint(at, window)!.Value;
                window.MouseMove(p, RawInputModifiers.None);
                window.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
                Settle(window);
            }
            Press(Key.Escape);
            Click(new Point(spot.X, spot.Y - 6));
            Console.Write($"keys: clicked {Said()}");
            Press(Key.Right); Press(Key.Right); Console.Write($"; right twice {Said()}");
            Press(Key.Left); Console.Write($"; left {Said()}");
            Press(Key.Escape); Console.Write($"; escape {Said()}");
            Press(Key.Right); Console.WriteLine($"; right again {Said()}");
            if (bound is not null && c.FindMarkerInfoBoxVm(bound) is { } readout)
            {
                // The plugin's own marker, bound to a parameter: a step on the keyboard sets it.
                var reply = controller.State.Reply;
                string Params() => string.Join(", ", manifest.Params.Select(p => $"{p.Name}={controller.Value(p.Name)}"));
                Console.WriteLine($"bound: {Params()}");
                readout.SelectOnly(); view.PlotControl.Focus(); Settle(window);
                Press(Key.Right);
                Pump(window, () => !ReferenceEquals(controller.State.Reply, reply) && !controller.State.InFlight, "the reply to the key");
                Console.WriteLine($"stepped: {Params()}");
            }
            Console.WriteLine($"before: legend {plot.Legend}, {view.Display.LegendBoxes.Count} legend box, {plot.Traces.Sum(t => t.Markers.Count)} markers, {view.Display.MarkerInfoBoxes.Count} readouts");
            var sent = controller.State.Reply;
            Change(window, controller, manifest);
            Pump(window, () => !ReferenceEquals(controller.State.Reply, sent) && !controller.State.InFlight, "the second reply");
            Settle(window);
            Console.WriteLine($"after:  legend {plot.Legend}, {view.Display.LegendBoxes.Count} legend box, {plot.Traces.Sum(t => t.Markers.Count)} markers, {view.Display.MarkerInfoBoxes.Count} readouts, labels {string.Join(", ", plot.Traces.Select(t => t.Label))}");
        }
        if (dragMarker is { } mx)
        {
            var plot = window.Views.Select(v => v.ViewControl).OfType<PluginPlotViewControl>().First();
            var sent = controller.State.Reply;
            if (!plot.DragBoundMarker(0, mx)) throw new InvalidOperationException("the plot has no bound marker 0");
            Pump(window, () => !ReferenceEquals(controller.State.Reply, sent) && !controller.State.InFlight, "the reply to the marker drag");
            var f0 = PluginViews.NumberOf(controller.State.ViewBodies.Values.First().Params[plot.Plot!.Traces[0].Markers[0].Name]);
            Console.WriteLine($"marker dropped at {mx:R}; the reply answered f0 = {f0:R}");
        }
        if (dragHandle is { } hd)
        {
            var lay = window.Views.Select(v => v.ViewControl).OfType<PluginLayoutViewControl>().First();
            var grip = lay.Overlay.Grips[0];
            double d = hd * lay.View!.Layout.DbuPerMicron * 1e6, r = grip.AxisDeg * Math.PI / 180;
            var sent = controller.State.Reply;
            if (!lay.Overlay.DragTo(0, grip.X + d * Math.Cos(r), grip.Y + d * Math.Sin(r))) throw new InvalidOperationException("the grip did not solve");
            Pump(window, () => !ReferenceEquals(controller.State.Reply, sent) && !controller.State.InFlight, "the reply to the handle drag");
            Console.WriteLine($"handle dragged {hd:R} m; {grip.Parameter} = {controller.Value(grip.Parameter)}");
        }

        if (action is not null)
        {
            // brief-plg-4: a button that makes host calls — the stub's "Simulate in circuitRF" — pressed, and its reply drawn.
            var sent = controller.State.Reply;
            controller.RunAction(action);
            if (state.StartsWith("running", StringComparison.Ordinal))
            {
                // --plugin-state running:0.3: the button's run part way, with the busy bar that far; nothing is kept
                double past = state.Split(':') is [_, var at] ? double.Parse(at, System.Globalization.CultureInfo.InvariantCulture) : 0;
                var said = new List<string>();
                Pump(window, () =>
                {
                    if (controller.State.Progress is { } p && $"{p.Fraction:0.000} {p.Text}" is var s && (said.Count == 0 || said[^1] != s)) said.Add(s);
                    return controller.State.Progress?.Fraction >= past || !ReferenceEquals(controller.State.Reply, sent);
                }, "the busy bar", 180);
                Console.Error.WriteLine(string.Join("\n", said));      // stdout is silent while a host call's verb runs
                if (!ReferenceEquals(controller.State.Reply, sent)) foreach (var m in controller.State.Reply!.Messages) Console.WriteLine($"{m.Severity}: {m.Text}");
                document = null;
            }
            else
            // DOH-6: an action may run simulations through host calls (an extraction), so it gets minutes, not seconds.
            Pump(window, () => !ReferenceEquals(controller.State.Reply, sent) && !controller.State.InFlight, $"the reply to {action}", 900);
            foreach (var m in controller.State.Reply!.Messages) Console.WriteLine($"{m.Severity}: {m.Text}");
            // The state it returned, kept in the document when one was opened, so later pictures need not repeat the run.
            if (document is not null && controller.DocumentState is { } kept)
            {
                var texts = PluginDocument.Read(document).Doc!.Texts.ToDictionary(kv => kv.Key, kv => sets.TryGetValue(kv.Key, out var v) ? v : kv.Value, StringComparer.Ordinal);
                foreach (var (k, v) in sets) texts[k] = v;
                PluginDocument.Write(document, manifest, texts, kept);
                Console.WriteLine($"state kept in {document}");
            }
        }

        Dictionary<string, Rect>? before = null;
        switch (state)
        {
            case "simulating":
            case "busy":
                Change(window, controller, manifest);
                Pump(window, () => controller.State.Busy && controller.State.Progress is not null, "the busy bar");
                break;
            case "stopped":
                Pump(window, () => controller.State.Host?.Kind == PluginHostLineKind.Stopped, "the stopped line");
                break;
            case "disabled":
                before = Measure(window);
                var first = controller.State.Reply;
                Change(window, controller, manifest);
                Pump(window, () => !ReferenceEquals(controller.State.Reply, first), "the disabling reply");
                break;
        }
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        // a further window of the panel's (ui.windows) in place of the panel
        Window shot = subWindow is null ? window : window.ShowWindow(subWindow) ?? throw new InvalidOperationException($"no window '{subWindow}'");
        Settle(shot);
        SnapshotSave.Save(shot, output);      // with --window-capture, as Copy Window copies it
        Console.WriteLine($"wrote {output}");

        int exit = 0;
        if (before is not null && shiftCheck)
        {
            var after = Measure(window);
            int disabled = window.ParamControls.Values.Count(c => !c.Editor.IsEnabled) + window.Buttons.Count(b => !b.IsEnabled);
            Console.WriteLine($"{disabled} controls disabled; {after.Count} measured");
            foreach (var (name, r) in before)
            {
                bool same = after.TryGetValue(name, out var a) && a == r;
                if (!same) exit = 1;
                Console.WriteLine($"  {(same ? "same " : "MOVED")} {name,-24} {r}{(same ? "" : $" -> {a}")}");
            }
        }
        _ = controller.CloseAsync();
        return exit;
    }

    /// <summary>A slider's value typed in place, with the pointer and the keyboard: double-clicked and left with Escape, taken with Enter, and
    /// taken by a click elsewhere. Says what each did, and false when one did not do what it should.</summary>
    private static bool TypeIntoSlider(PluginWindow window, PluginPanelController controller, string name, string text)
    {
        var control = window.ParamControls[name];
        control.Editor.BringIntoView();
        Settle(window);
        var entry = control.Trailing!.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == PluginParamControls.SliderEntryName);
        void Click(Point p, int times)
        {
            window.MouseMove(p, RawInputModifiers.None);
            for (int i = 0; i < times; i++) { window.MouseDown(p, MouseButton.Left, RawInputModifiers.None); window.MouseUp(p, MouseButton.Left, RawInputModifiers.None); }
            Settle(window);
        }
        bool Open(string typed)
        {
            Click(control.Trailing!.TranslatePoint(new Point(control.Trailing.Bounds.Width / 2, control.Trailing.Bounds.Height / 2), window)!.Value, 2);
            if (!entry.IsVisible) return false;
            window.KeyTextInput(typed);      // over the selection
            Settle(window);
            return true;
        }
        void Press(Key k) { window.KeyPress(k, RawInputModifiers.None, PhysicalKey.None, null); Settle(window); }

        string first = control.Read();
        var at = control.Trailing!.TranslatePoint(default, window);
        bool ok = Open(text);
        Press(Key.Escape);
        bool cancelled = ok && !entry.IsVisible && control.Read() == first;
        ok &= Open(text);
        SnapshotSave.Save(window, Path.Combine(Path.GetTempPath(), "crf-slider-entry.png"));
        Press(Key.Enter);
        string taken = control.Read();
        bool entered = ok && !entry.IsVisible && taken != first;
        ok &= Open(first.Length > 0 ? "" + (control.Editor as Slider)!.Maximum / PluginParamScale(control) : text);
        Click(new Point(window.Bounds.Width - 40, window.Bounds.Height - 40), 1);
        bool clicked = ok && !entry.IsVisible && control.Read() != taken;
        bool still = control.Trailing!.TranslatePoint(default, window) == at;
        Console.WriteLine($"{name}: {first}; Escape {(cancelled ? "kept it" : "FAILED")}; Enter {(entered ? $"took {taken}" : $"FAILED ({taken})")}; a click elsewhere {(clicked ? $"took {control.Read()}" : $"FAILED ({control.Read()})")}; {(still ? "nothing moved" : "MOVED")}");
        return cancelled && entered && clicked && still;
    }

    /// <summary>The slider dragged a pixel at a time across its track (<c>--plugin-drag f</c>): the values it stopped on, and how many moves each held.</summary>
    private static void DragSlider(PluginWindow window, PluginPanelController controller, string name)
    {
        // paced as a hand moves, so what a drag shows is measured: the frames drawn on the way, the longest a move held the UI thread, and
        // whether Stop lit
        int replies = 0; string lit = "never"; double longest = 0;
        object? last = controller.State.Reply;
        var slider = (PluginSlider)window.ParamControls[name].Editor;
        double from = slider.XOf(slider.Minimum)!.Value, to = slider.XOf(slider.Maximum)!.Value, y = slider.Bounds.Height / 2;
        Point At(double x) => slider.TranslatePoint(new Point(x, y), window)!.Value;
        window.MouseMove(At(from), RawInputModifiers.None);
        window.MouseDown(At(from), MouseButton.Left, RawInputModifiers.None);
        var held = new List<(double Value, int Moves)>();
        for (double x = from; x <= to; x++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            window.MouseMove(At(x), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            longest = Math.Max(longest, clock.Elapsed.TotalMilliseconds);
            if (!ReferenceEquals(controller.State.Reply, last)) { last = controller.State.Reply; replies++; }
            if (controller.State.Busy && lit == "never") lit = $"at {x - from:0} px, after {replies} answers";
            Thread.Sleep(Math.Max(1, 16 - (int)clock.ElapsedMilliseconds));
            if (held.Count > 0 && held[^1].Value == slider.Value) held[^1] = (slider.Value, held[^1].Moves + 1); else held.Add((slider.Value, 1));
        }
        window.MouseUp(At(to), MouseButton.Left, RawInputModifiers.None);
        var end = System.Diagnostics.Stopwatch.StartNew();
        Pump(window, () => !controller.State.InFlight && end.ElapsedMilliseconds > 40, "the drag's last answer");
        Console.WriteLine($"{replies} answers drawn during the drag; longest move {longest:0} ms on the UI thread; last answer {end.Elapsed.TotalMilliseconds:0} ms after release; busy shown: {lit}");
        Console.WriteLine($"{name}: {slider.Minimum:G9} to {slider.Maximum:G9} over {to - from:0} px; held longest at {string.Join(", ", held.OrderByDescending(h => h.Moves).Take(4).Select(h => $"{h.Value:G10} ({h.Moves} px)"))}; {held.Count} values");
    }

    /// <summary>The scale of the unit a slider's value is typed in.</summary>
    private static double PluginParamScale(PluginParamControl c)
        => c.Param.Kind == PluginParamKind.Quantity ? CircuitRF.Core.Expressions.Units.SuffixScale(PluginParamControls.ShownUnit(c.Param)) : 1;

    /// <summary>Changes the first quantity (or int) by retyping it — what a user does — so a second update goes out.</summary>
    private static void Change(PluginWindow window, PluginPanelController controller, PluginManifest manifest)
    {
        var p = manifest.Params.First(x => x.Kind is PluginParamKind.Quantity or PluginParamKind.Int);
        string text = controller.Value(p.Name) + " ";      // the same value, a different text: a change, and still valid
        window.ParamControls[p.Name].Write(text);
        controller.SetValue(p.Name, text);
    }

    /// <summary>Every parameter control, its trailing piece, every button and Stop, in window coordinates.</summary>
    private static Dictionary<string, Rect> Measure(PluginWindow window)
    {
        for (int k = 0; k < 3; k++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        var m = new Dictionary<string, Rect>();
        void Put(string name, Control c)
        {
            if (c.TranslatePoint(new Point(0, 0), window) is { } at) m[name] = new Rect(at, c.Bounds.Size);
        }
        foreach (var (name, c) in window.ParamControls)
        {
            Put(name, c.Editor);
            if (c.Trailing is not null) Put(name + ".unit", c.Trailing);
        }
        for (int i = 0; i < window.Buttons.Count; i++) Put($"button[{i}]", window.Buttons[i]);
        Put("stop", window.StopButton);
        return m;
    }

    private static void Settle(Window window)
    {
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    }

    /// <summary>
    /// brief-plg-3 gate 6's image view: a one-view panel whose plugin is scripted here — it stages
    /// <paramref name="image"/> and answers every update with it as a clickable <c>image</c> view.
    /// <paramref name="click"/> clicks the picture at that fraction of the frame and prints the event it sent.
    /// </summary>
    public static int RunImage(string image, double? width, double? height, string output, (double X, double Y)? click)
    {
        var manifest = PluginManifestReader.Read("""
            { "apiVersion": 1, "id": "snapshot.image", "name": "Image View", "version": "1",
              "run": { "python": { "entry": "none.py" } }, "kind": "panel",
              "params": [ { "name": "n", "label": "Points", "kind": "int", "default": 64 } ],
              "ui": { "title": "Image View", "size": [760, 520], "layout": { "split": "horizontal", "sizes": [1, 3], "children": [
                { "column": [ { "param": "n" }, { "messages": true } ] },
                { "view": "chart", "kind": "image" } ] } } }
            """).Manifest!;
        var (layout, _) = PluginLayoutReader.Read(manifest);
        string staging = Path.Combine(Path.GetTempPath(), "crf-plg-img-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(staging);
        File.Copy(image, Path.Combine(staging, Path.GetFileName(image)));
        var session = new ImageSession(staging, Path.GetFileName(image));
        var controller = new PluginPanelController(manifest, () => PluginOutcome<IPluginPanelSession>.Of(session),
            new PluginPanelOptions { Post = a => Dispatcher.UIThread.Post(a) });
        var window = new PluginWindow(layout!, controller, null, null);
        if (width is { } w) window.Width = w;
        if (height is { } h) window.Height = h;
        window.Show();
        controller.Open();
        Pump(window, () => controller.State.Reply is not null, "the first reply");
        Settle(window);
        if (click is { } c)
        {
            var img = window.Views.Select(v => v.ViewControl).OfType<PluginImageViewControl>().First();
            var at = new Point(img.Bounds.Width * c.X, img.Bounds.Height * c.Y);
            Console.WriteLine(img.Click(at) ? $"clicked; the plugin was sent {session.LastEvent}" : "the click was not on the picture");
            Pump(window, () => session.Events > 0 && !controller.State.InFlight, "the click's reply");
            Settle(window);
        }
        SnapshotSave.Save(window, output);      // with --window-capture, as Copy Window copies it
        Console.WriteLine($"wrote {output}");
        _ = controller.CloseAsync();
        return 0;
    }

    /// <summary>The image panel's plugin, played here.</summary>
    private sealed class ImageSession(string staging, string file) : IPluginPanelSession
    {
        public int Events;
        public string LastEvent = "";
        public event Action<PluginProgress>? Progress { add { } remove { } }
        public event Action<PluginFailure>? Ended { add { } remove { } }
        public PluginFailure? Fatal => null;
        public string StagingDirectory => staging;
        public Task<PluginOutcome<PluginHello>> HelloAsync(CancellationToken ct = default) => Task.FromResult(PluginOutcome<PluginHello>.Of(new PluginHello(1)));
        private Task<PluginOutcome<PluginReply>> Reply(string? note) => Task.FromResult(PluginOutcome<PluginReply>.Of(new PluginReply(
            new JsonObject(), new JsonObject { ["chart"] = new JsonObject { ["file"] = file, ["clickable"] = true } },
            note is null ? [] : [new PluginMessage("info", note)], new JsonObject(), null)));
        public Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject parameters, CancellationToken ct = default) => Reply(null);
        public Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject parameters, CancellationToken ct = default) => Reply(null);
        public Task<PluginOutcome<PluginReply>> EventAsync(string view, string kind, JsonObject fields, JsonObject parameters, CancellationToken ct = default)
        {
            Events++;
            LastEvent = $"event {{view: {view}, kind: {kind}, x: {fields["x"]}, y: {fields["y"]}}}";
            return Reply($"Clicked at ({fields["x"]}, {fields["y"]}) in the picture's pixels.");
        }
        public Task<PluginOutcome<PluginPlaced>> CommitAsync(JsonObject parameters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SettledAsync(TimeSpan within) => Task.FromResult(true);
        public Task ByeAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static void Pump(Window window, Func<bool> done, string what, double seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"timed out waiting for {what}");
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>The real session, with the one alteration a state needs after the first reply.</summary>
    private sealed class Scripted(PluginSession inner, string state, PluginManifest manifest) : IPluginPanelSession
    {
        private int _updates;
        private PluginFailure? _fatal;

        public event Action<PluginProgress>? Progress;
        public event Action<PluginFailure>? Ended;
        public PluginFailure? Fatal => _fatal ?? inner.Fatal;

        public Task<PluginOutcome<PluginHello>> HelloAsync(CancellationToken ct = default) => inner.HelloAsync(ct);

        /// <summary>The real session's progress — a host call's busy text among it — passed on.</summary>
        public void Raise(PluginProgress p) => Progress?.Invoke(p);

        public async Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject parameters, CancellationToken ct = default)
        {
            int n = Interlocked.Increment(ref _updates);
            if (n == 1)
            {
                var first = await inner.UpdateAsync(parameters, ct);
                if (state == "stopped")
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(100);
                        _fatal = new PluginFailure(PluginFailureKind.Exited, "The plugin exited (exit code 1) before it answered.", ["Traceback (most recent call last):", "ZeroDivisionError: float division by zero"]);
                        Ended?.Invoke(_fatal);
                    });
                return first;
            }
            if (state is "busy" or "simulating")
            {
                // "simulating" is the bar a simulate host call shows (brief-plg-4), its text the session's own.
                Progress?.Invoke(state == "busy" ? new PluginProgress(n, 0.4, "Solving section 2 of 5…")
                                                 : new PluginProgress(n, null, PluginHostServices.SimulatingText));
                await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { });
                return PluginOutcome<PluginReply>.Fail(new PluginFailure(PluginFailureKind.Cancelled, "Stopped.", []));
            }
            var reply = await inner.UpdateAsync(parameters, ct);
            if (state == "disabled" && reply.Value is { } r)
            {
                var enabled = new JsonObject();
                foreach (var p in manifest.Params) enabled[p.Name] = false;
                enabled["commit"] = false;
                return PluginOutcome<PluginReply>.Of(r with { Enabled = enabled });
            }
            return reply;
        }

        public Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject parameters, CancellationToken ct = default) => inner.ActionAsync(name, parameters, ct);
        // DOH-3: a document's state reaches the plugin in the states that do not script the reply.
        public Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject parameters, JsonNode? docState, CancellationToken ct = default)
            => state == "idle" || state.StartsWith("running", StringComparison.Ordinal) ? inner.UpdateAsync(parameters, docState, ct) : UpdateAsync(parameters, ct);
        public Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject parameters, JsonNode? docState, CancellationToken ct = default) => inner.ActionAsync(name, parameters, docState, ct);
        public Task<PluginOutcome<PluginReply>> EventAsync(string view, string kind, JsonObject fields, JsonObject parameters, JsonNode? docState, CancellationToken ct = default) => inner.EventAsync(view, kind, fields, parameters, docState, ct);
        public Task<PluginOutcome<PluginReply>> EventAsync(string view, string kind, JsonObject fields, JsonObject parameters, CancellationToken ct = default) => inner.EventAsync(view, kind, fields, parameters, ct);
        public string StagingDirectory => inner.StagingDirectory;
        public Task<PluginOutcome<PluginPlaced>> CommitAsync(JsonObject parameters, CancellationToken ct = default) => inner.CommitAsync(parameters, ct);
        public Task<bool> SettledAsync(TimeSpan within) => inner.SettledAsync(within);
        public Task ByeAsync() => inner.ByeAsync();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
