using System.Drawing;

namespace PyClickerRecorder;

internal sealed record DesktopWindow(string Title, string Application)
{
    public override string ToString() => string.IsNullOrEmpty(Application) ? Title : $"{Title} — {Application}";
}

internal abstract class DesktopInput : IDisposable
{
    public event Action<RecordedAction, long>? Input;
    public event Action<int>? Hotkey;

    protected bool IsCapturing => Input != null;
    protected void Emit(RecordedAction action, long timestamp) => Input?.Invoke(action, timestamp);
    protected void EmitHotkey(int key) => Hotkey?.Invoke(key);

    public abstract void StartListening();
    public abstract void CheckPlayback();
    public abstract void Move(Point position, string? heldButton);
    public abstract void Click(Point position, string button, bool down);
    public abstract void Scroll(Point position, int amount);
    public abstract void Key(int key, bool pressed);
    public abstract string? ActiveWindowTitle();
    public abstract IReadOnlyList<DesktopWindow> Windows();
    public abstract void Dispose();
}
