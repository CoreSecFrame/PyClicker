using Avalonia.Controls;
using PyClickerRecorder.Workflow;

namespace PyClickerRecorder;

internal sealed class BlockEditor : Window
{
    private readonly StackPanel _fields = new() { Spacing = 7 };
    private readonly IReadOnlyList<SavedMacro> _macros;
    private readonly DesktopInput _desktop;

    public BlockEditor(WorkflowBlock block, IReadOnlyList<SavedMacro> macros, DesktopInput desktop)
    {
        _macros = macros;
        _desktop = desktop;
        Title = $"Action Properties — {block.Type}";
        Width = 520;
        Height = 625;
        MinWidth = 360;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = Dialogs.Entry(block.Name);
        var enabled = Dialogs.Check("Enabled", block.IsEnabled);
        Dialogs.Field(_fields, "Name", name);
        _fields.Children.Add(enabled);
        var saveProperties = block switch
        {
            MacroBlock macro => MacroFields(macro),
            ConditionalBlock condition => ConditionFields(condition),
            LoopBlock loop => LoopFields(loop),
            DelayBlock delay => DelayFields(delay),
            VariableBlock variable => VariableFields(variable),
            SwitchCaseBlock selection => SwitchFields(selection),
            _ => throw new ArgumentOutOfRangeException(nameof(block))
        };
        Dialogs.Form(this, _fields, () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidOperationException("Enter an action name.");
            saveProperties();
            block.Name = name.Text.Trim();
            block.IsEnabled = enabled.IsChecked == true;
        });
    }

    private Action MacroFields(MacroBlock block)
    {
        var macro = new MacroPicker(_macros, block.MacroName, block.Actions);
        var loops = Dialogs.Number(block.LoopCount, 1, 9999);
        var speed = Dialogs.Number((decimal)block.SpeedFactor, 0.1m, 5, 0.1m);
        var infinite = Dialogs.Check("Infinite Loop", block.InfiniteLoop);
        macro.Selection.SelectionChanged += (_, _) =>
        {
            if (macro.SelectedMacro is not { } selected) return;
            loops.Value = selected.LoopCount;
            speed.Value = (decimal)selected.SpeedFactor;
            infinite.IsChecked = selected.InfiniteLoop;
        };
        Dialogs.Field(_fields, "Macro", macro.Selection);
        Dialogs.Field(_fields, "Loop count", loops);
        _fields.Children.Add(infinite);
        Dialogs.Field(_fields, "Speed (×)", speed);
        return () =>
        {
            if (macro.Selection.SelectedIndex == 0) throw new InvalidOperationException("Select a macro.");
            (block.MacroName, block.Actions) = macro.Value();
            block.LoopCount = (int)(loops.Value ?? 1);
            block.InfiniteLoop = infinite.IsChecked == true;
            block.SpeedFactor = (double)(speed.Value ?? 1);
        };
    }

    private Action ConditionFields(ConditionalBlock block)
    {
        var left = SourceFields("Left", block.LeftSource, block.LeftSource == VariableSource.Value ? block.LeftStaticValue : block.LeftValue);
        var comparison = EnumField("Comparison", block.ConditionType);
        var right = SourceFields("Right", block.RightSource, block.RightSource == VariableSource.Value ? block.RightStaticValue : block.RightValue);
        var sensitive = Dialogs.Check("Case sensitive", block.CaseSensitive);
        _fields.Children.Add(sensitive);
        return () =>
        {
            (block.LeftSource, block.LeftValue) = left();
            (block.RightSource, block.RightValue) = right();
            block.LeftStaticValue = block.LeftSource == VariableSource.Value ? block.LeftValue : null;
            block.RightStaticValue = block.RightSource == VariableSource.Value ? block.RightValue : null;
            block.ConditionType = (ConditionType)comparison.SelectedItem!;
            block.CaseSensitive = sensitive.IsChecked == true;
        };
    }

    private Action LoopFields(LoopBlock block)
    {
        var type = EnumField("Loop type", block.LoopType);
        var count = Dialogs.Number(block.Count, 1, 99999);
        var duration = Dialogs.Number((decimal)block.Duration.TotalSeconds, 0, 86400);
        var comparison = Dialogs.Choice(Enum.GetValues<ConditionType>(), block.ExitCondition);
        var value = Dialogs.Entry(block.ExitConditionValue);
        var countFields = new StackPanel();
        var durationFields = new StackPanel();
        var conditionFields = new StackPanel { Spacing = 6 };
        Dialogs.Field(countFields, "Repetitions", count);
        Dialogs.Field(durationFields, "Duration (seconds)", duration);
        Dialogs.Field(conditionFields, "Exit when clipboard text meets this condition", comparison);
        Dialogs.Field(conditionFields, "Compare with", value);
        _fields.Children.Add(countFields);
        _fields.Children.Add(durationFields);
        _fields.Children.Add(conditionFields);
        type.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return () =>
        {
            block.LoopType = (LoopType)type.SelectedItem!;
            block.Count = (int)(count.Value ?? 1);
            block.Duration = TimeSpan.FromSeconds((double)(duration.Value ?? 0));
            block.ExitCondition = (ConditionType)comparison.SelectedItem!;
            block.ExitConditionValue = value.Text ?? "";
        };

        void Refresh()
        {
            countFields.IsVisible = (LoopType)type.SelectedItem! == LoopType.Count;
            durationFields.IsVisible = (LoopType)type.SelectedItem! == LoopType.Duration;
            conditionFields.IsVisible = (LoopType)type.SelectedItem! == LoopType.UntilCondition;
        }
    }

    private Action DelayFields(DelayBlock block)
    {
        var delay = Dialogs.Number((decimal)block.DelaySeconds, 0, 86400, 0.1m);
        var minimum = Dialogs.Number((decimal)block.MinDelaySeconds, 0, 86400, 0.1m);
        var maximum = Dialogs.Number((decimal)block.MaxDelaySeconds, 0, 86400, 0.1m);
        var random = Dialogs.Check("Random delay", block.RandomDelay);
        _fields.Children.Add(random);
        Dialogs.Field(_fields, "Seconds", delay);
        Dialogs.Field(_fields, "Minimum seconds", minimum);
        Dialogs.Field(_fields, "Maximum seconds", maximum);
        random.IsCheckedChanged += (_, _) => Refresh();
        Refresh();
        return () =>
        {
            if (random.IsChecked == true && minimum.Value > maximum.Value)
                throw new InvalidOperationException("The maximum delay must be at least the minimum delay.");
            block.DelaySeconds = (double)(delay.Value ?? 0);
            block.MinDelaySeconds = (double)(minimum.Value ?? 0);
            block.MaxDelaySeconds = (double)(maximum.Value ?? 0);
            block.RandomDelay = random.IsChecked == true;
        };

        void Refresh()
        {
            delay.IsEnabled = random.IsChecked != true;
            minimum.IsEnabled = maximum.IsEnabled = random.IsChecked == true;
        }
    }

    private Action VariableFields(VariableBlock block)
    {
        var name = Dialogs.Entry(block.VariableName);
        Dialogs.Field(_fields, "Variable name", name);
        var source = SourceFields("Value", block.Source, block.Source == VariableSource.Value ? block.DirectValue : block.SourceValue);
        return () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidOperationException("Enter a variable name.");
            block.VariableName = name.Text.Trim();
            (block.Source, block.SourceValue) = source();
            if (block.Source == VariableSource.Value) block.DirectValue = block.SourceValue;
        };
    }

    private Action SwitchFields(SwitchCaseBlock block)
    {
        var source = EnumField("Switch on", block.SwitchSource);
        var sensitive = Dialogs.Check("Case sensitive", block.CaseSensitive);
        var initial = new MacroPicker(_macros, block.InitialMacroName, block.InitialMacroActions);
        _fields.Children.Add(sensitive);
        Dialogs.Field(_fields, "Macro to run before comparison", initial.Selection);
        var cases = new StackPanel { Spacing = 8 };
        var editors = new List<Func<SwitchCase>>();
        _fields.Children.Add(Dialogs.Button("Add case", () => Add(new SwitchCase())));
        _fields.Children.Add(cases);
        foreach (var item in block.Cases) Add(item);
        return () =>
        {
            var result = editors.Select(editor => editor()).ToList();
            if (result.Count(item => item.IsDefault) > 1) throw new InvalidOperationException("Use one default case per switch.");
            (block.InitialMacroName, block.InitialMacroActions) = initial.Value();
            block.Cases = result;
            block.SwitchSource = (SwitchSourceType)source.SelectedItem!;
            block.CaseSensitive = sensitive.IsChecked == true;
        };

        void Add(SwitchCase item)
        {
            var panel = new StackPanel { Spacing = 5 };
            var isDefault = Dialogs.Check("Default case", item.IsDefault);
            var text = Dialogs.Entry(item.CaseValue);
            var window = Dialogs.AsyncButton("Select Window…", () => PickWindow(text));
            var macro = new MacroPicker(_macros, item.MacroName, item.MacroActions);
            panel.Children.Add(isDefault);
            Dialogs.Field(panel, "Match text", text);
            panel.Children.Add(window);
            Dialogs.Field(panel, "Macro for this case", macro.Selection);
            Func<SwitchCase> read = () =>
            {
                item.IsDefault = isDefault.IsChecked == true;
                item.CaseValue = text.Text ?? "";
                (item.MacroName, item.MacroActions) = macro.Value();
                return item;
            };
            editors.Add(read);
            panel.Children.Add(Dialogs.Button("Remove Case", () =>
            {
                source.SelectionChanged -= SourceChanged;
                cases.Children.Remove(panel);
                editors.Remove(read);
            }));
            source.SelectionChanged += SourceChanged;
            isDefault.IsCheckedChanged += SourceChanged;
            SourceChanged(null, EventArgs.Empty);
            cases.Children.Add(panel);

            void SourceChanged(object? sender, EventArgs e)
            {
                text.IsEnabled = isDefault.IsChecked != true;
                window.IsVisible = text.IsEnabled && (SwitchSourceType)source.SelectedItem! == SwitchSourceType.ActiveWindow;
            }
        }
    }

    private ComboBox EnumField<T>(string label, T value) where T : struct, Enum
    {
        var combo = Dialogs.Choice(Enum.GetValues<T>(), value);
        Dialogs.Field(_fields, label, combo);
        return combo;
    }

    private Func<(VariableSource Source, string Value)> SourceFields(string label, VariableSource source, string? value)
    {
        var choice = EnumField($"{label} source", source);
        var entry = Dialogs.Entry(value);
        var entryRow = new StackPanel { Spacing = 5 };
        Dialogs.Field(entryRow, $"{label} value", entry);
        var window = Dialogs.AsyncButton("Select Window…", () => PickWindow(entry));
        entryRow.Children.Add(window);
        _fields.Children.Add(entryRow);
        choice.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return () => ((VariableSource)choice.SelectedItem!, entry.Text ?? "");

        void Refresh()
        {
            var selected = (VariableSource)choice.SelectedItem!;
            entryRow.IsVisible = selected is VariableSource.Value or VariableSource.Variable or VariableSource.WindowTitle;
            window.IsVisible = selected == VariableSource.WindowTitle;
            entry.Watermark = selected == VariableSource.WindowTitle ? "Leave empty to use the active window" : "";
        }
    }

    private async Task PickWindow(TextBox target)
    {
        var dialog = Dialogs.Window("Select Window", height: 390);
        var list = new ListBox { Height = 245 };
        var message = Dialogs.Text("");
        try
        {
            var windows = _desktop.Windows();
            list.ItemsSource = windows;
            if (windows.Count == 0) message.Text = "There are no titled windows available.";
        }
        catch (Exception ex) { message.Text = ex.Message; }
        var fields = new StackPanel { Spacing = 6, Children = { message, list } };
        Dialogs.Form(dialog, fields, () =>
        {
            if (list.SelectedItem is not DesktopWindow window) throw new InvalidOperationException("Select a window.");
            target.Text = window.Title;
        }, "Select");
        await dialog.ShowDialog<bool>(this);
    }

    private sealed class MacroPicker
    {
        private readonly string _name;
        private readonly List<RecordedAction> _actions;
        private readonly bool _hasSnapshot;
        public ComboBox Selection { get; }
        public SavedMacro? SelectedMacro => (Selection.SelectedItem as MacroOption)?.Macro;

        public MacroPicker(IReadOnlyList<SavedMacro> macros, string name, List<RecordedAction> actions)
        {
            _name = name;
            _actions = actions;
            _hasSnapshot = name.Length != 0 || actions.Count != 0;
            List<MacroOption> options = [new("None", null)];
            if (_hasSnapshot) options.Add(new(string.IsNullOrEmpty(name) ? "Embedded macro" : $"{name} (embedded)", null));
            options.AddRange(macros.Select(macro => new MacroOption(macro.Name, macro)));
            Selection = Dialogs.Choice(options, options[_hasSnapshot ? 1 : 0]);
        }

        public (string Name, List<RecordedAction> Actions) Value()
        {
            if (SelectedMacro is { } macro) return (macro.Name, [.. macro.Actions]);
            return _hasSnapshot && Selection.SelectedIndex == 1 ? (_name, _actions) : ("", []);
        }

        private sealed record MacroOption(string Label, SavedMacro? Macro)
        {
            public override string ToString() => Label;
        }
    }
}
