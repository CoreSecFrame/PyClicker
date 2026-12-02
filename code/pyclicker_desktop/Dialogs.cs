using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace PyClickerRecorder;

internal static class Dialogs
{
    private static readonly FilePickerFileType JsonFile = new("JSON files") { Patterns = ["*.json"] };

    public static Button Button(string label, Action click)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => click();
        return button;
    }

    public static Button AsyncButton(string label, Func<Task> click)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await click();
        return button;
    }

    public static WrapPanel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            row.Children.Add(button);
        }
        return row;
    }

    public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    public static TextBox Entry(string? text = null) => new() { Text = text };
    public static CheckBox Check(string label, bool value) => new() { Content = label, IsChecked = value };

    public static ComboBox Choice<T>(IEnumerable<T> choices, T selected)
    {
        var combo = new ComboBox { ItemsSource = choices.ToArray(), SelectedItem = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        return combo;
    }

    public static NumericUpDown Number(decimal value, decimal min, decimal max, decimal step = 1) => new()
    {
        Minimum = min, Maximum = max, Increment = step, Value = Math.Clamp(value, min, max), ClipValueToMinMax = true
    };

    public static void Field(Panel form, string label, Control field)
    {
        form.Children.Add(new StackPanel { Spacing = 3, Children = { Text(label), field } });
    }

    public static Window Window(string title, double width = 460, double height = 540) => new()
    {
        Title = title, Width = width, Height = height, MinWidth = 340, MinHeight = 210,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };

    public static void Form(Window window, Control fields, Action save, string label = "Save")
    {
        var error = Text("");
        error.Foreground = Brushes.IndianRed;
        var accept = Button(label, () =>
        {
            try
            {
                save();
                window.Close(true);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        });
        accept.IsDefault = true;
        var cancel = Button("Cancel", () => window.Close());
        cancel.IsCancel = true;
        var footer = new StackPanel { Spacing = 6, Children = { error, Buttons(accept, cancel) } };
        DockPanel.SetDock(footer, Dock.Bottom);
        window.Content = new DockPanel
        {
            Margin = new Thickness(18), Children = { footer, new ScrollViewer { Content = fields, Margin = new Thickness(0, 0, 0, 8) } }
        };
    }

    public static async Task<string?> Name(Window owner, string title, string existing = "")
    {
        var dialog = Window(title, height: 230);
        var name = Entry(existing);
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        var fields = new StackPanel();
        Field(fields, "Name", name);
        Form(dialog, fields, () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidOperationException("Enter a name.");
        });
        return await dialog.ShowDialog<bool>(owner) ? name.Text?.Trim() : null;
    }

    public static Task<bool> Confirm(Window owner, string title, string message, string action)
    {
        var dialog = Window(title, height: 230);
        Form(dialog, Text(message), () => { }, action);
        return dialog.ShowDialog<bool>(owner);
    }

    public static async Task<string?> ReadJson(Window owner, string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [JsonFile] });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    public static async Task<bool> WriteJson(Window owner, string title, string name, string json)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new()
        { Title = title, SuggestedFileName = name, DefaultExtension = "json", FileTypeChoices = [JsonFile], ShowOverwritePrompt = true });
        if (file == null) return false;
        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek) stream.SetLength(0);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(json);
        return true;
    }
}
