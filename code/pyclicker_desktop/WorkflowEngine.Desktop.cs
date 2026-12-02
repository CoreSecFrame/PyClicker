namespace PyClickerRecorder.Workflow;

public partial class WorkflowEngine
{
    private Func<Task<string>> _getClipboard = () => Task.FromResult("");
    private Func<string?> _getActiveWindow = () => null;

    internal WorkflowEngine(Player player, Func<Task<string>> getClipboard, Func<string?> getActiveWindow) : this(player)
    {
        _getClipboard = getClipboard;
        _getActiveWindow = getActiveWindow;
    }

    private Task<string> GetClipboardTextAsync() => _getClipboard();
    private string? GetActiveWindowTitle() => _getActiveWindow();
}
