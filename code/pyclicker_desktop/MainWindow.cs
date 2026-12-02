using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using PyClickerRecorder.Workflow;
using Flow = PyClickerRecorder.Workflow.Workflow;

namespace PyClickerRecorder;

internal sealed class MainWindow : Window
{
    private const string AppName = "PyClicker - Free";
    private readonly DesktopInput _desktop;
    private readonly Player _player;
    private readonly Recorder _recorder;
    private readonly WorkflowEngine _engine;
    private readonly MacroDraft _draft = new();
    private readonly List<SavedMacro> _macros = [];
    private readonly List<Flow> _flows = [];
    private readonly Dictionary<SavedMacro, (CancellationTokenSource Token, bool ScheduledRange)> _macroRuns = [];
    private readonly HashSet<string> _flowRuns = [];
    private readonly Dictionary<object, DateTime> _lastRun = [];
    private readonly HashSet<SavedMacro> _pausedRanges = [];
    private readonly DispatcherTimer _scheduler = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _previousCheck = DateTime.Now;
    private Preferences _preferences = new();
    private readonly ListBox _actions = new(), _macroList = new(), _flowList = new();
    private readonly TextBlock _status = Dialogs.Text("Ready"), _inputStatus = Dialogs.Text("");
    private readonly TabControl _tabs = new();
    private readonly Button _record, _play, _runMacro, _runFlow;
    private readonly TrayIcon _tray;
    private SavedMacro? _editing;
    private bool _shuttingDown, _readyToClose, _startup = true;
    private bool _macrosReadable = true, _flowsReadable = true;

    public MainWindow(DesktopInput desktop)
    {
        _desktop = desktop;
        _player = new Player(desktop);
        _recorder = new Recorder(desktop);
        _engine = new WorkflowEngine(_player, ReadClipboard, desktop.ActiveWindowTitle);
        _engine.WorkflowStatusChanged += (_, e) =>
        {
            if (e.Status == WorkflowStatus.Failed) Report(e.Exception?.Message ?? "Workflow failed.");
        };
        desktop.Hotkey += key =>
        {
            if (_shuttingDown) return;
            // Process recording boundaries in input order, including events in the same X11 batch.
            if (key == KeyCodes.F6) ToggleRecording();
            if (key == KeyCodes.F7) Dispatcher.UIThread.Post(() => { if (!_shuttingDown) _ = TogglePlayback(); });
        };

        Title = AppName;
        Width = 820;
        Height = 570;
        MinWidth = 540;
        MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using var icon = AssetLoader.Open(new Uri("avares://PyClicker/Assets/icon.png"));
        Icon = new WindowIcon(icon);

        _record = Dialogs.Button("Start Recording (F6)", ToggleRecording);
        _play = Dialogs.AsyncButton("Start Playback (F7)", TogglePlayback);
        _runMacro = Dialogs.AsyncButton("Run", RunSelectedMacro);
        _runFlow = Dialogs.AsyncButton("Run", RunSelectedFlow);
        _tabs.Items.Add(Tab("Record & Play", _actions, _record, _play,
            Dialogs.AsyncButton("Save Macro", SaveDraft), Dialogs.AsyncButton("Settings", () => MacroSettings(_draft.Macro))));
        _tabs.Items.Add(Tab("Saved Macros", _macroList,
            Dialogs.Button("New", NewMacro), Dialogs.Button("Edit", EditMacro),
            Dialogs.AsyncButton("Delete", DeleteMacro), Dialogs.AsyncButton("Rename", RenameMacro), _runMacro,
            Dialogs.AsyncButton("Settings", () => SelectedMacro is { } macro ? MacroSettings(macro) : Task.CompletedTask),
            Dialogs.Button("Enable / Disable", ToggleMacroEnabled)));
        _tabs.Items.Add(Tab("Workflows", _flowList,
            Dialogs.AsyncButton("New", () => EditFlow(null)), Dialogs.AsyncButton("Edit", () => SelectedFlow is { } flow ? EditFlow(flow) : Task.CompletedTask),
            Dialogs.AsyncButton("Delete", DeleteFlow), Dialogs.AsyncButton("Rename", RenameFlow), _runFlow,
            Dialogs.AsyncButton("Schedule", FlowSchedule), Dialogs.Button("Enable / Disable", ToggleFlowEnabled),
            Dialogs.AsyncButton("Import", ImportFlow), Dialogs.AsyncButton("Export", ExportFlow)));
        _macrosReadable = Protect(() => _macros.AddRange(DesktopFiles.Read<List<SavedMacro>>(DesktopFiles.Macros) ?? []));
        _flowsReadable = Protect(() => _flows.AddRange(DesktopFiles.Read<List<Flow>>(DesktopFiles.Workflows) ?? []));
        Protect(() => _preferences = DesktopFiles.Read<Preferences>(DesktopFiles.Preferences) ?? new());
        _tabs.Items.Add(new TabItem { Header = "User Settings", Content = BuildPreferences() });

        var menu = new Menu { ItemsSource = new[] { new MenuItem { Header = "_File", ItemsSource = new[]
        {
            MenuAction("_Load…", () => FileOperation(LoadMacro)),
            MenuAction("Save _As…", SaveDraftAs),
            MenuAction("_Export Macro…", () => FileOperation(ExportMacro))
        } } } };
        var footer = new StackPanel { Margin = new Thickness(12, 4), Spacing = 3, Children = { _inputStatus, _status } };
        DockPanel.SetDock(menu, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        Content = new DockPanel { Children = { menu, footer, _tabs } };
        _inputStatus.IsVisible = false;

        var show = new NativeMenuItem("Show");
        show.Click += (_, _) => ShowWindow();
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => Close();
        _tray = new TrayIcon { Icon = Icon, ToolTipText = AppName, Menu = new NativeMenu { Items = { show, exit } } };
        _tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && _preferences.MinimizeToTray && TrayAvailable())
                Hide();
        };
        Opened += (_, _) =>
        {
            ConnectInput();
            _scheduler.Start();
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _scheduler.Stop();
            _tray.Dispose();
            desktop.Dispose();
        };
        _scheduler.Tick += (_, _) => CheckSchedules();
        _macroList.SelectionChanged += (_, _) => UpdateRunButtons();
        _flowList.SelectionChanged += (_, _) => UpdateRunButtons();
        RefreshMacros();
        RefreshFlows();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_readyToClose) return;
        e.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        _scheduler.Stop();
        if (_recorder.IsRecording) _recorder.Stop();
        foreach (var run in _macroRuns.Values.ToArray()) run.Token.Cancel();
        foreach (string id in _flowRuns.ToArray()) _engine.StopWorkflow(id);
        while (_macroRuns.Count != 0 || _flowRuns.Count != 0) await Task.Delay(20);
        _readyToClose = true;
        // Finish the closing event that was canceled before asking Avalonia to close again.
        Dispatcher.UIThread.Post(Close);
    }

    private static TabItem Tab(string header, Control content, params Button[] buttons)
    {
        var toolbar = Dialogs.Buttons(buttons);
        DockPanel.SetDock(toolbar, Dock.Top);
        return new TabItem { Header = header, Content = new DockPanel { Margin = new Thickness(12), Children = { toolbar, content } } };
    }

    private static MenuItem MenuAction(string title, Func<Task> click)
    {
        var item = new MenuItem { Header = title };
        item.Click += async (_, _) => await click();
        return item;
    }

    private Control BuildPreferences()
    {
        var dark = Dialogs.Check("Dark Mode", _preferences.DarkMode);
        void ApplyTheme() => Application.Current!.RequestedThemeVariant = _preferences.DarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
        ApplyTheme();
        dark.IsCheckedChanged += (_, _) =>
        {
            _preferences = _preferences with { DarkMode = dark.IsChecked == true };
            ApplyTheme();
            Protect(() => DesktopFiles.Write(DesktopFiles.Preferences, _preferences));
        };
        var tray = Dialogs.Check("Minimize to tray", _preferences.MinimizeToTray);
        tray.IsCheckedChanged += (_, _) =>
        {
            _preferences = _preferences with { MinimizeToTray = tray.IsChecked == true };
            Protect(() => DesktopFiles.Write(DesktopFiles.Preferences, _preferences));
        };
        var login = Dialogs.Check("Start at login", DesktopFiles.StartsAtLogin);
        bool applying = false;
        login.IsCheckedChanged += (_, _) =>
        {
            if (applying || Protect(() => DesktopFiles.SetStartAtLogin(login.IsChecked == true))) return;
            applying = true;
            login.IsChecked = DesktopFiles.StartsAtLogin;
            applying = false;
        };
        return new StackPanel { Margin = new Thickness(16), Spacing = 10,
            Children = { dark, tray, login, Dialogs.Button("Reconnect global input", ConnectInput) } };
    }

    private void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private static bool TrayAvailable()
    {
        if (OperatingSystem.IsMacOS()) return true;
        try
        {
            using var query = Process.Start(new ProcessStartInfo("gdbus")
            {
                ArgumentList = { "call", "--session", "--dest", "org.kde.StatusNotifierWatcher", "--object-path", "/StatusNotifierWatcher",
                    "--method", "org.freedesktop.DBus.Properties.Get", "org.kde.StatusNotifierWatcher", "IsStatusNotifierHostRegistered", "--timeout", "1" },
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            });
            return query != null && query.WaitForExit(150) && query.ExitCode == 0 && query.StandardOutput.ReadToEnd().Contains("true", StringComparison.Ordinal);
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private void ConnectInput()
    {
        try
        {
            _desktop.StartListening();
            _inputStatus.IsVisible = false;
        }
        catch (Exception ex)
        {
            _inputStatus.Text = ex.Message;
            _inputStatus.IsVisible = true;
        }
    }

    private async Task<string> ReadClipboard() => Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() ?? "" : "";
    private void Report(string message) => _status.Text = message;

    private bool Protect(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) { Report(ex.Message); return false; }
    }

    private async Task FileOperation(Func<Task> operation)
    {
        try { await operation(); }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void ToggleRecording()
    {
        if (_recorder.IsRecording)
        {
            _draft.ReplaceActions(_recorder.Stop());
            RefreshActions();
            _record.Content = "Start Recording (F6)";
            Report("Recording stopped.");
        }
        else if (_macroRuns.Count == 0 && _flowRuns.Count == 0 && Protect(_recorder.Start))
        {
            _record.Content = "Stop Recording (F6)";
            Report("Recording…");
        }
    }

    private async Task TogglePlayback()
    {
        if (_macroRuns.Count != 0 || _flowRuns.Count != 0)
        {
            foreach (var (macro, run) in _macroRuns.ToArray())
            {
                if (run.ScheduledRange) _pausedRanges.Add(macro);
                run.Token.Cancel();
            }
            foreach (string id in _flowRuns.ToArray()) _engine.StopWorkflow(id);
            return;
        }
        await RunMacro(_draft.Macro);
    }

    private async Task RunMacro(SavedMacro macro, bool range = false)
    {
        if (_recorder.IsRecording || _shuttingDown || _macroRuns.ContainsKey(macro)) return;
        if (macro.Actions.Count == 0)
        {
            Report("No actions to play.");
            return;
        }
        using var token = new CancellationTokenSource();
        _macroRuns.Add(macro, (token, range));
        Report($"Playing {MacroName(macro)}…");
        UpdateRunButtons();
        try
        {
            await _player.Play(macro.Actions, range || macro.InfiniteLoop ? 0 : macro.LoopCount, macro.SpeedFactor, token.Token);
            Report($"Finished playing {MacroName(macro)}.");
        }
        catch (OperationCanceledException) { Report($"Stopped {MacroName(macro)}."); }
        catch (Exception ex) { Report(ex.Message); }
        finally
        {
            _macroRuns.Remove(macro);
            UpdateRunButtons();
        }
    }

    private static string MacroName(SavedMacro macro) => macro.Name == MacroDraft.RuntimeName ? "current macro" : macro.Name;

    private async Task RunSelectedMacro()
    {
        if (SelectedMacro is not { } macro) return;
        if (_macroRuns.TryGetValue(macro, out var run))
        {
            if (run.ScheduledRange) _pausedRanges.Add(macro);
            run.Token.Cancel();
        }
        else await RunMacro(macro);
    }

    private void RefreshActions() => _actions.ItemsSource = _draft.Macro.Actions.Select(action => action switch
    {
        MouseMoveAction move => $"Mouse Move to {move.Position.X}, {move.Position.Y}",
        MouseClickAction click => $"Mouse {click.Button} {click.State} at {click.Position.X}, {click.Position.Y}",
        MouseScrollAction scroll => $"Mouse Scroll {scroll.Amount} at {scroll.Position.X}, {scroll.Position.Y}",
        KeyAction key => $"Key {key.State}: {string.Join(" + ", key.Modifiers.Append(KeyCodes.Name(key.Key)))}",
        DelayAction delay => $"Delay for {delay.Duration:F3}s",
        _ => action.GetType().Name
    }).ToArray();

    private async Task LoadMacro()
    {
        if (await Dialogs.ReadJson(this, "Load Macro") is not { } json) return;
        var actions = DesktopFiles.Deserialize<List<RecordedAction>>(json) ?? throw new InvalidDataException("The file contains no macro actions.");
        _draft.ReplaceActions(actions);
        _editing = null;
        RefreshActions();
        _tabs.SelectedIndex = 0;
        Report("Macro loaded.");
    }

    private async Task ExportMacro()
    {
        if (await Dialogs.WriteJson(this, "Export Macro", _editing?.Name ?? "macro", DesktopFiles.Serialize(_draft.Macro.Actions)))
            Report("Macro exported.");
    }

    private SavedMacro? SelectedMacro => (_macroList.SelectedItem as ListEntry<SavedMacro>)?.Value;
    private Flow? SelectedFlow => (_flowList.SelectedItem as ListEntry<Flow>)?.Value;

    private void RefreshMacros(SavedMacro? selection = null)
    {
        selection ??= SelectedMacro;
        var rows = _macros.Select(macro => new ListEntry<SavedMacro>(macro,
            $"{macro.Name}   ·   {(macro.IsEnabled ? "Enabled" : "Disabled")}   ·   {new Schedule(macro)}   ·   {macro.Actions.Count} actions")).ToArray();
        _macroList.ItemsSource = rows;
        _macroList.SelectedItem = rows.FirstOrDefault(row => row.Value == selection);
    }

    private void RefreshFlows(Flow? selection = null)
    {
        selection ??= SelectedFlow;
        var rows = _flows.Select(flow => new ListEntry<Flow>(flow,
            $"{flow.Name}   ·   {(flow.IsEnabled ? "Enabled" : "Disabled")}   ·   {new Schedule(flow)}   ·   {flow.Blocks.Count} blocks")).ToArray();
        _flowList.ItemsSource = rows;
        _flowList.SelectedItem = rows.FirstOrDefault(row => row.Value == selection);
    }

    private void UpdateRunButtons()
    {
        _play.Content = _macroRuns.Count != 0 || _flowRuns.Count != 0 ? "Stop Playback (F7)" : "Start Playback (F7)";
        _runMacro.Content = SelectedMacro is { } macro && _macroRuns.ContainsKey(macro) ? "Stop" : "Run";
        _runFlow.Content = SelectedFlow is { } flow && _flowRuns.Contains(flow.Id) ? "Stop" : "Run";
    }

    private bool SaveMacros() => Protect(() =>
    {
        if (!_macrosReadable) throw new InvalidOperationException($"Restore the unreadable file before saving: {DesktopFiles.Macros}");
        DesktopFiles.Write(DesktopFiles.Macros, _macros);
    });

    private bool SaveFlows() => Protect(() =>
    {
        if (!_flowsReadable) throw new InvalidOperationException($"Restore the unreadable file before saving: {DesktopFiles.Workflows}");
        DesktopFiles.Write(DesktopFiles.Workflows, _flows);
    });

    private async Task SaveDraft()
    {
        if (_editing is not { } macro) { await SaveDraftAs(); return; }
        if (await Dialogs.Confirm(this, "Overwrite Macro", $"Overwrite “{macro.Name}”?", "Overwrite")) ApplyDraft(macro);
    }

    private async Task SaveDraftAs()
    {
        if (await Dialogs.Name(this, "Save Macro As", _editing?.Name ?? "") is not { } name) return;
        var macro = _macros.Find(item => item.Name == name);
        if (macro != null && !await Dialogs.Confirm(this, "Overwrite Macro", $"Overwrite “{name}”?", "Overwrite")) return;
        if (macro == null)
        {
            macro = new SavedMacro { Name = name, IsEnabled = true };
            _macros.Add(macro);
        }
        ApplyDraft(macro);
    }

    private void ApplyDraft(SavedMacro macro)
    {
        _draft.CopyTo(macro);
        _editing = macro;
        if (SaveMacros()) Report($"Saved {macro.Name}.");
        RefreshMacros(macro);
    }

    private void NewMacro()
    {
        var macro = new SavedMacro { Name = UniqueName("New Macro", _macros.Select(m => m.Name)) };
        _macros.Add(macro);
        SaveMacros();
        RefreshMacros(macro);
    }

    private void EditMacro()
    {
        if (SelectedMacro is not { } macro) return;
        _editing = macro;
        _draft.Load(macro);
        RefreshActions();
        _tabs.SelectedIndex = 0;
        Report($"Editing {macro.Name}.");
    }

    private async Task RenameMacro()
    {
        if (SelectedMacro is not { } macro || await Dialogs.Name(this, "Rename Macro", macro.Name) is not { } name) return;
        if (_macros.Any(other => other != macro && other.Name == name)) { Report("A macro already has that name."); return; }
        macro.Name = name;
        SaveMacros();
        RefreshMacros(macro);
    }

    private async Task DeleteMacro()
    {
        if (SelectedMacro is not { } macro || !await Dialogs.Confirm(this, "Delete Macro", $"Delete “{macro.Name}”?", "Delete")) return;
        if (_macroRuns.TryGetValue(macro, out var run)) run.Token.Cancel();
        _macros.Remove(macro);
        _lastRun.Remove(macro);
        _pausedRanges.Remove(macro);
        if (_editing == macro) _editing = null;
        SaveMacros();
        RefreshMacros();
    }

    private void ToggleMacroEnabled()
    {
        if (SelectedMacro is not { } macro) return;
        macro.IsEnabled = !macro.IsEnabled;
        SaveMacros();
        RefreshMacros(macro);
    }

    private async Task MacroSettings(SavedMacro macro)
    {
        var dialog = Dialogs.Window($"Macro Settings — {MacroName(macro)}", height: 610);
        var fields = new StackPanel { Spacing = 8 };
        var loops = Dialogs.Number(macro.LoopCount, 1, 9999);
        var speed = Dialogs.Number((decimal)macro.SpeedFactor, 0.1m, 5, 0.1m);
        var infinite = Dialogs.Check("Infinite Loop", macro.InfiniteLoop);
        loops.IsEnabled = !macro.InfiniteLoop;
        infinite.IsCheckedChanged += (_, _) => loops.IsEnabled = infinite.IsChecked != true;
        Dialogs.Field(fields, "Loop count", loops);
        fields.Children.Add(infinite);
        Dialogs.Field(fields, "Playback speed (×)", speed);
        var schedule = new ScheduleFields(fields, new Schedule(macro));
        Dialogs.Form(dialog, fields, () =>
        {
            var value = schedule.Value();
            macro.LoopCount = (int)(loops.Value ?? 1);
            macro.SpeedFactor = (double)(speed.Value ?? 1);
            macro.InfiniteLoop = infinite.IsChecked == true;
            value.Apply(macro);
        });
        if (await dialog.ShowDialog<bool>(this) && macro != _draft.Macro)
        {
            _lastRun.Remove(macro);
            _pausedRanges.Remove(macro);
            SaveMacros();
            RefreshMacros(macro);
        }
    }

    private async Task EditFlow(Flow? existing)
    {
        var draft = existing == null ? new Flow { Name = UniqueName("New Workflow", _flows.Select(flow => flow.Name)), ScheduleMode = MacroScheduleMode.None }
            : DesktopFiles.Copy(existing);
        var designer = new FlowDesigner(draft, _macros, _desktop, RunTestFlow, _engine.StopWorkflow);
        if (!await designer.ShowDialog<bool>(this)) return;
        draft.ModifiedDate = DateTime.Now;
        if (existing == null) _flows.Add(draft);
        else _flows[_flows.IndexOf(existing)] = draft;
        SaveFlows();
        RefreshFlows(draft);
    }

    private Task RunTestFlow(Flow draft)
    {
        var copy = DesktopFiles.Copy(draft);
        copy.Id = FlowDesigner.TestRunId;
        return RunFlow(copy);
    }

    private async Task RunSelectedFlow()
    {
        if (SelectedFlow is not { } flow) return;
        if (_flowRuns.Contains(flow.Id)) _engine.StopWorkflow(flow.Id);
        else await RunFlow(flow);
    }

    private async Task RunFlow(Flow flow)
    {
        if (_recorder.IsRecording || _shuttingDown || !_flowRuns.Add(flow.Id)) return;
        UpdateRunButtons();
        WorkflowStatus? state = null;
        void Track(object? sender, WorkflowStatusEventArgs e) { if (e.WorkflowId == flow.Id) state = e.Status; }
        _engine.WorkflowStatusChanged += Track;
        try
        {
            FlowDesigner.Validate(flow);
            Report($"Running {flow.Name}…");
            await _engine.ExecuteWorkflowAsync(DesktopFiles.Copy(flow));
            if (state == WorkflowStatus.Completed) Report($"Finished {flow.Name}.");
            if (state == WorkflowStatus.Cancelled) Report($"Stopped {flow.Name}.");
        }
        catch (Exception ex) { Report(ex.Message); }
        finally
        {
            _engine.WorkflowStatusChanged -= Track;
            _flowRuns.Remove(flow.Id);
            UpdateRunButtons();
        }
    }

    private async Task RenameFlow()
    {
        if (SelectedFlow is not { } flow || await Dialogs.Name(this, "Rename Workflow", flow.Name) is not { } name) return;
        flow.Name = name;
        flow.ModifiedDate = DateTime.Now;
        SaveFlows();
        RefreshFlows(flow);
    }

    private async Task DeleteFlow()
    {
        if (SelectedFlow is not { } flow || !await Dialogs.Confirm(this, "Delete Workflow", $"Delete “{flow.Name}”?", "Delete")) return;
        _engine.StopWorkflow(flow.Id);
        _flows.Remove(flow);
        _lastRun.Remove(flow.Id);
        SaveFlows();
        RefreshFlows();
    }

    private async Task FlowSchedule()
    {
        if (SelectedFlow is not { } flow) return;
        var dialog = Dialogs.Window($"Schedule Workflow — {flow.Name}", height: 435);
        var fields = new StackPanel { Spacing = 8 };
        var schedule = new ScheduleFields(fields, new Schedule(flow));
        Dialogs.Form(dialog, fields, () => schedule.Value().Apply(flow));
        if (!await dialog.ShowDialog<bool>(this)) return;
        flow.IsEnabled = true;
        _lastRun.Remove(flow.Id);
        SaveFlows();
        RefreshFlows(flow);
    }

    private void ToggleFlowEnabled()
    {
        if (SelectedFlow is not { } flow) return;
        flow.IsEnabled = !flow.IsEnabled;
        SaveFlows();
        RefreshFlows(flow);
    }

    private Task ImportFlow() => FileOperation(async () =>
    {
        if (await Dialogs.ReadJson(this, "Import Workflow") is not { } json) return;
        var flow = DesktopFiles.Deserialize<Flow>(json) ?? throw new InvalidDataException("The file contains no workflow.");
        FlowDesigner.Validate(flow);
        flow.Id = Guid.NewGuid().ToString();
        flow.CreatedDate = flow.ModifiedDate = DateTime.Now;
        _flows.Add(flow);
        SaveFlows();
        RefreshFlows(flow);
    });

    private Task ExportFlow() => FileOperation(async () =>
    {
        if (SelectedFlow is { } flow && await Dialogs.WriteJson(this, "Export Workflow", flow.Name, DesktopFiles.Serialize(flow)))
            Report("Workflow exported.");
    });

    private void CheckSchedules()
    {
        if (_recorder.IsRecording || _shuttingDown) return;
        DateTime now = DateTime.Now;
        foreach (var macro in _macros)
        {
            var schedule = new Schedule(macro);
            bool inRange = macro.IsEnabled && schedule.Mode == MacroScheduleMode.TimeRange && schedule.InRange(now);
            if (!inRange)
            {
                _pausedRanges.Remove(macro);
                if (_macroRuns.TryGetValue(macro, out var running) && running.ScheduledRange) running.Token.Cancel();
            }
            if (!macro.IsEnabled || macro.Actions.Count == 0 || _macroRuns.ContainsKey(macro)) continue;
            if (inRange && !_pausedRanges.Contains(macro)) _ = RunMacro(macro, range: true);
            if (Due(schedule, macro, now))
            {
                _lastRun[macro] = now;
                if (schedule.Mode == MacroScheduleMode.SpecificTime && !schedule.Daily)
                {
                    macro.IsEnabled = false;
                    SaveMacros();
                    RefreshMacros();
                }
                _ = RunMacro(macro);
            }
        }
        foreach (var flow in _flows)
        {
            if (!flow.IsEnabled || _flowRuns.Contains(flow.Id)) continue;
            var schedule = new Schedule(flow);
            if (!Due(schedule, flow.Id, now) && (schedule.Mode != MacroScheduleMode.TimeRange || !schedule.InRange(now))) continue;
            _lastRun[flow.Id] = now;
            if (!schedule.Daily && schedule.Mode is MacroScheduleMode.SpecificTime or MacroScheduleMode.TimeRange)
            {
                flow.IsEnabled = false;
                SaveFlows();
                RefreshFlows();
            }
            _ = RunFlow(flow);
        }
        _startup = false;
        _previousCheck = now;
    }

    private bool Due(Schedule schedule, object item, DateTime now)
    {
        if (schedule.Mode == MacroScheduleMode.OnWindowsStartup) return _startup;
        return schedule.Mode == MacroScheduleMode.SpecificTime && schedule.IsDue(now, _previousCheck,
            _lastRun.TryGetValue(item, out var last) ? last : null);
    }

    private static string UniqueName(string prefix, IEnumerable<string> names)
    {
        var existing = names.ToHashSet();
        int number = 1;
        while (existing.Contains($"{prefix} {number}")) number++;
        return $"{prefix} {number}";
    }

    private sealed record ListEntry<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }
}
