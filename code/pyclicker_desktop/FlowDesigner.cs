using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PyClickerRecorder.Workflow;
using Flow = PyClickerRecorder.Workflow.Workflow;

namespace PyClickerRecorder;

internal sealed class FlowDesigner : Window
{
    public const string TestRunId = "__DESIGNER_TEST__";
    private readonly Flow _flow;
    private readonly IReadOnlyList<SavedMacro> _macros;
    private readonly DesktopInput _desktop;
    private readonly StackPanel _blocks = new() { Spacing = 6 };
    private readonly TextBlock _error = Dialogs.Text("");
    private readonly TextBox _name, _description;
    private readonly Button _test;
    private bool _testing;

    public FlowDesigner(Flow flow, IReadOnlyList<SavedMacro> macros, DesktopInput desktop, Func<Flow, Task> test, Action<string> stop)
    {
        _flow = flow;
        _macros = macros;
        _desktop = desktop;
        Title = $"Flow Designer — {flow.Name}";
        Width = 900;
        Height = 670;
        MinWidth = 540;
        MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name = Dialogs.Entry(flow.Name);
        _description = Dialogs.Entry(flow.Description);
        var header = new StackPanel { Spacing = 6 };
        Dialogs.Field(header, "Name", _name);
        Dialogs.Field(header, "Description", _description);
        _test = Dialogs.AsyncButton("Test Flow", async () =>
        {
            if (_testing) { stop(TestRunId); return; }
            var copy = DesktopFiles.Copy(_flow);
            if (!ReadFields(copy)) return;
            _testing = true;
            _test!.Content = "Stop Test";
            try
            {
                _error.Text = "Testing workflow…";
                await test(copy);
                _error.Text = "Test finished. See the main window for its status.";
            }
            finally { _testing = false; _test.Content = "Test Flow"; }
        });
        header.Children.Add(Dialogs.Buttons(Dialogs.Button("Save", () => { if (ReadFields(_flow)) Close(true); }),
            _test, Dialogs.AsyncButton("Variables", EditVariables), Dialogs.Button("Cancel", () => Close())));
        header.Children.Add(_error);
        DockPanel.SetDock(header, Dock.Top);
        Content = new DockPanel { Margin = new Thickness(16), Children = { header, new ScrollViewer { Content = _blocks } } };
        Closing += (_, e) =>
        {
            if (!_testing) return;
            e.Cancel = true;
            stop(TestRunId);
        };
        UpgradeBranchReferences();
        Refresh();
    }

    private bool ReadFields(Flow flow)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_name.Text)) throw new InvalidOperationException("Enter a workflow name.");
            Validate(flow);
            flow.Name = _name.Text.Trim();
            flow.Description = _description.Text ?? "";
            _error.Text = "";
            return true;
        }
        catch (Exception ex) { _error.Text = ex.Message; return false; }
    }

    private IReadOnlyList<WorkflowBlock> RootBlocks()
    {
        var nested = _flow.Blocks.SelectMany(Branches).SelectMany(branch => branch.Ids).ToHashSet();
        return _flow.Blocks.Where(block => !nested.Contains(block.Id) && !block.NextBlocks.Any(IsContainerMarker)).ToArray();
    }

    private void UpgradeBranchReferences()
    {
        foreach (var block in _flow.Blocks)
        {
            if (block is ConditionalBlock condition)
            {
                AddLegacy(condition.TrueBlocks, condition.TrueBlock);
                AddLegacy(condition.FalseBlocks, condition.FalseBlock);
                condition.TrueBlock = condition.FalseBlock = "";
            }
            if (block is LoopBlock loop)
            {
                if (loop.LoopBlocks.Count == 0) AddLegacy(loop.LoopBlocks, loop.LoopBody);
                loop.LoopBody = "";
            }
        }
        foreach (var branch in _flow.Blocks.SelectMany(Branches))
        {
            foreach (var child in _flow.Blocks.Where(block => branch.Ids.Contains(block.Id)))
                if (!child.NextBlocks.Any(IsContainerMarker)) child.NextBlocks.Add(branch.Marker);
        }

        static void AddLegacy(List<string> ids, string id)
        {
            if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
        }
    }

    private static bool IsContainerMarker(string id) => id is "__LOOP_CONTAINED__" or "__CONDITIONAL_TRUE_CONTAINED__" or "__CONDITIONAL_FALSE_CONTAINED__"
        || id.StartsWith("__SWITCHCASE_", StringComparison.Ordinal) && id.EndsWith("_CONTAINED__", StringComparison.Ordinal);

    private static IEnumerable<Branch> Branches(WorkflowBlock block) => block switch
    {
        ConditionalBlock condition => [new("If true", condition.TrueBlocks, "__CONDITIONAL_TRUE_CONTAINED__"),
            new("If false", condition.FalseBlocks, "__CONDITIONAL_FALSE_CONTAINED__")],
        LoopBlock loop => [new("Loop body", loop.LoopBlocks, "__LOOP_CONTAINED__")],
        SwitchCaseBlock cases => cases.Cases.Select(item => new Branch(item.IsDefault ? "Default" : $"Case {item}", item.CaseBlocks,
            item.IsDefault ? "__SWITCHCASE_DEFAULT_CONTAINED__" : $"__SWITCHCASE_{item.Id}_CONTAINED__")),
        _ => []
    };

    private void Refresh()
    {
        _blocks.Children.Clear();
        _blocks.Children.Add(new TextBlock { Text = "When workflow is triggered", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4) });
        RenderBranch(_blocks, RootBlocks(), null, []);
    }

    private void RenderBranch(Panel panel, IReadOnlyList<WorkflowBlock> blocks, Branch? branch, HashSet<string> path)
    {
        for (int index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            if (!path.Add(block.Id)) continue;
            var body = new StackPanel { Spacing = 5 };
            body.Children.Add(new TextBlock { Text = $"{block.Name} · {Describe(block)}{(block.IsEnabled ? "" : " · Disabled")}", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
            var up = Dialogs.Button("↑", () => MoveBlock(block, branch, -1));
            up.IsEnabled = index > 0;
            ToolTip.SetTip(up, "Move up");
            var down = Dialogs.Button("↓", () => MoveBlock(block, branch, 1));
            down.IsEnabled = index < blocks.Count - 1;
            ToolTip.SetTip(down, "Move down");
            body.Children.Add(Dialogs.Buttons(Dialogs.AsyncButton("Edit", () => EditBlock(block)), up, down,
                Dialogs.AsyncButton("Delete", () => DeleteBlock(block))));
            foreach (var nested in Branches(block))
            {
                var group = new StackPanel { Spacing = 5, Margin = new Thickness(14, 0, 0, 0) };
                group.Children.Add(Dialogs.Text(nested.Label));
                RenderBranch(group, nested.Ids.Select(id => _flow.Blocks.Find(child => child.Id == id)).OfType<WorkflowBlock>().ToArray(), nested, path);
                body.Children.Add(group);
            }
            var card = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Gray, Padding = new Thickness(10), Child = body };
            panel.Children.Add(card);
            path.Remove(block.Id);
        }
        panel.Children.Add(Dialogs.AsyncButton("Add an action", () => AddBlock(branch)));
    }

    private static string Describe(WorkflowBlock block) => block switch
    {
        MacroBlock macro => string.IsNullOrEmpty(macro.MacroName) ? "Macro" : $"Macro ({macro.MacroName})",
        ConditionalBlock condition => $"Condition ({condition.ConditionType})",
        LoopBlock loop => $"Loop ({loop.LoopType})",
        DelayBlock delay => delay.RandomDelay ? "Random delay" : $"Delay ({delay.DelaySeconds:g}s)",
        VariableBlock variable => $"Variable ({variable.VariableName})",
        SwitchCaseBlock selection => $"Switch ({selection.SwitchSource})",
        _ => block.Type.ToString()
    };

    private async Task AddBlock(Branch? branch)
    {
        var dialog = Dialogs.Window("Add an action", height: 245);
        var fields = new StackPanel();
        var type = Dialogs.Choice(Enum.GetValues<WorkflowBlockType>(), WorkflowBlockType.MacroBlock);
        Dialogs.Field(fields, "Action type", type);
        Dialogs.Form(dialog, fields, () => { }, "Continue");
        if (!await dialog.ShowDialog<bool>(this)) return;
        WorkflowBlock block = ((WorkflowBlockType)type.SelectedItem!) switch
        {
            WorkflowBlockType.MacroBlock => new MacroBlock { Name = "Run macro" },
            WorkflowBlockType.ConditionalBlock => new ConditionalBlock { Name = "Condition" },
            WorkflowBlockType.LoopBlock => new LoopBlock { Name = "Loop" },
            WorkflowBlockType.DelayBlock => new DelayBlock { Name = "Delay" },
            WorkflowBlockType.VariableBlock => new VariableBlock { Name = "Set variable" },
            _ => new SwitchCaseBlock { Name = "Switch" }
        };
        if (!await ConfigureBlock(block)) return;
        _flow.Blocks.Add(block);
        if (branch == null) LinkRoot(RootBlocks());
        else { branch.Ids.Add(block.Id); block.NextBlocks.Add(branch.Marker); }
        Refresh();
    }

    private async Task EditBlock(WorkflowBlock original)
    {
        var block = DesktopFiles.Copy(original);
        if (!await ConfigureBlock(block)) return;
        _flow.Blocks[_flow.Blocks.IndexOf(original)] = block;
        var removed = Branches(original).SelectMany(branch => branch.Ids).Except(Branches(block).SelectMany(branch => branch.Ids)).ToArray();
        foreach (string id in removed) Remove(id);
        Refresh();
    }

    private void MoveBlock(WorkflowBlock block, Branch? branch, int increment)
    {
        if (branch != null)
        {
            int index = branch.Ids.IndexOf(block.Id);
            int next = index + increment;
            if (next >= 0 && next < branch.Ids.Count) (branch.Ids[index], branch.Ids[next]) = (branch.Ids[next], branch.Ids[index]);
        }
        else
        {
            var roots = RootBlocks();
            int index = roots.ToList().IndexOf(block);
            int next = index + increment;
            if (next >= 0 && next < roots.Count)
            {
                int currentBlock = _flow.Blocks.IndexOf(block), adjacentBlock = _flow.Blocks.IndexOf(roots[next]);
                (_flow.Blocks[currentBlock], _flow.Blocks[adjacentBlock]) = (_flow.Blocks[adjacentBlock], _flow.Blocks[currentBlock]);
                LinkRoot(RootBlocks());
            }
        }
        Refresh();
    }

    private async Task DeleteBlock(WorkflowBlock block)
    {
        if (!await Dialogs.Confirm(this, "Delete Action", $"Delete “{block.Name}” and any actions inside it?", "Delete")) return;
        bool root = RootBlocks().Contains(block);
        Remove(block.Id);
        if (root) LinkRoot(RootBlocks());
        Refresh();
    }

    private void Remove(string id)
    {
        var block = _flow.Blocks.Find(item => item.Id == id);
        if (block == null) return;
        _flow.Blocks.Remove(block);
        foreach (var other in _flow.Blocks)
        {
            other.NextBlocks.RemoveAll(next => next == id);
            foreach (var branch in Branches(other)) branch.Ids.RemoveAll(next => next == id);
        }
        foreach (string child in Branches(block).SelectMany(branch => branch.Ids).ToArray()) Remove(child);
    }

    private void LinkRoot(IReadOnlyList<WorkflowBlock> blocks)
    {
        _flow.StartBlockId = blocks.FirstOrDefault()?.Id ?? "";
        for (int i = 0; i < blocks.Count; i++)
        {
            blocks[i].NextBlocks.Clear();
            if (i + 1 < blocks.Count) blocks[i].NextBlocks.Add(blocks[i + 1].Id);
        }
    }

    private Task<bool> ConfigureBlock(WorkflowBlock block) => new BlockEditor(block, _macros, _desktop).ShowDialog<bool>(this);

    private async Task EditVariables()
    {
        var variables = new List<WorkflowVariable>(_flow.Variables.Values.Select(DesktopFiles.Copy));
        var dialog = Dialogs.Window("Workflow Variables");
        var fields = new StackPanel { Spacing = 6 };
        var editors = new StackPanel { Spacing = 6 };
        fields.Children.Add(Dialogs.Button("Add variable", () => { variables.Add(new()); AddVariable(variables[^1]); }));
        fields.Children.Add(editors);
        foreach (var variable in variables) AddVariable(variable);
        Dialogs.Form(dialog, fields, () =>
        {
            if (variables.Any(variable => string.IsNullOrWhiteSpace(variable.Name))) throw new InvalidOperationException("Enter a name for each variable.");
            if (variables.Select(variable => variable.Name).Distinct().Count() != variables.Count) throw new InvalidOperationException("Variable names must be unique.");
            _flow.Variables = variables.ToDictionary(variable => variable.Name);
        });
        await dialog.ShowDialog<bool>(this);

        void AddVariable(WorkflowVariable variable)
        {
            var name = Dialogs.Entry(variable.Name);
            var value = Dialogs.Entry(variable.Value);
            name.TextChanged += (_, _) => variable.Name = name.Text?.Trim() ?? "";
            value.TextChanged += (_, _) => variable.Value = value.Text ?? "";
            var row = new StackPanel { Spacing = 4 };
            Dialogs.Field(row, "Variable name", name);
            Dialogs.Field(row, "Initial value", value);
            row.Children.Add(Dialogs.Button("Remove", () => { editors.Children.Remove(row); variables.Remove(variable); }));
            editors.Children.Add(row);
        }
    }

    public static void Validate(Flow flow)
    {
        var blocks = flow.Blocks.ToDictionary(block => block.Id);
        var path = new HashSet<string>();
        var visited = new HashSet<string>();
        foreach (var block in flow.Blocks) Visit(block);

        void Visit(WorkflowBlock block)
        {
            if (path.Contains(block.Id)) throw new InvalidDataException($"The workflow has a circular connection at “{block.Name}”. Use a Loop action for repetition.");
            if (!visited.Add(block.Id)) return;
            path.Add(block.Id);
            var children = block.NextBlocks.Concat(Branches(block).SelectMany(branch => branch.Ids));
            if (block is ConditionalBlock condition) children = children.Append(condition.TrueBlock).Append(condition.FalseBlock);
            if (block is LoopBlock loop && loop.LoopBlocks.Count == 0) children = children.Append(loop.LoopBody);
            foreach (string id in children)
                if (!string.IsNullOrEmpty(id) && blocks.TryGetValue(id, out var child)) Visit(child);
            path.Remove(block.Id);
        }
    }

    private sealed record Branch(string Label, List<string> Ids, string Marker);
}
