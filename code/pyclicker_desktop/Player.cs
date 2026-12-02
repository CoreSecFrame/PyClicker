using System.Drawing;

namespace PyClickerRecorder;

public sealed class Player
{
    private readonly DesktopInput _desktop;
    private readonly SemaphoreSlim _playback = new(1);

    internal Player(DesktopInput desktop) => _desktop = desktop;

    public async Task Play(List<RecordedAction> actions, int loopCount, double speedFactor, CancellationToken token)
    {
        if (actions.Count == 0) return;
        await _playback.WaitAsync(token);
        var keys = new HashSet<int>();
        var modifiers = new HashSet<int>();
        var buttons = new List<string>();
        Point position = default;
        try
        {
            if (actions.Any(action => action is not DelayAction)) _desktop.CheckPlayback();
            double speed = double.IsFinite(speedFactor) && speedFactor > 0 ? speedFactor : 1;
            for (int loop = 0; loopCount <= 0 || loop < loopCount; loop++)
            {
                foreach (var action in actions)
                {
                    token.ThrowIfCancellationRequested();
                    switch (action)
                    {
                        case DelayAction delay when delay.Duration > 0:
                            await Task.Delay(TimeSpan.FromSeconds(delay.Duration / speed), token);
                            break;
                        case MouseMoveAction move:
                            _desktop.Move(position = move.Position, buttons.LastOrDefault());
                            break;
                        case MouseScrollAction scroll:
                            _desktop.Scroll(position = scroll.Position, scroll.Amount);
                            break;
                        case MouseClickAction click:
                            bool down = click.State.Equals("Down", StringComparison.OrdinalIgnoreCase);
                            _desktop.Click(position = click.Position, click.Button, down);
                            if (down && !buttons.Contains(click.Button, StringComparer.OrdinalIgnoreCase)) buttons.Add(click.Button);
                            if (!down) buttons.RemoveAll(button => button.Equals(click.Button, StringComparison.OrdinalIgnoreCase));
                            break;
                        case KeyAction key when key.Key is not (KeyCodes.F6 or KeyCodes.F7):
                            bool pressed = key.State.Equals("Press", StringComparison.OrdinalIgnoreCase);
                            if (pressed)
                            {
                                var required = key.Modifiers.Select(KeyCodes.Modifier).Where(code => code != 0).ToHashSet();
                                foreach (int code in modifiers.Except(required).ToArray())
                                {
                                    _desktop.Key(code, false);
                                    modifiers.Remove(code);
                                }
                                foreach (int code in required.Except(modifiers))
                                {
                                    _desktop.Key(code, true);
                                    modifiers.Add(code);
                                }
                            }
                            _desktop.Key(key.Key, pressed);
                            if (pressed) keys.Add(key.Key);
                            else keys.Remove(key.Key);
                            if (keys.Count == 0) ReleaseModifiers();
                            break;
                    }
                }
                // A zero-delay infinite macro must still let the UI process F7 and cancellation.
                await Task.Yield();
            }
        }
        finally
        {
            try
            {
                foreach (int key in keys) _desktop.Key(key, false);
                ReleaseModifiers();
                foreach (var button in buttons) _desktop.Click(position, button, false);
            }
            finally { _playback.Release(); }
        }

        void ReleaseModifiers()
        {
            foreach (int key in modifiers) _desktop.Key(key, false);
            modifiers.Clear();
        }
    }
}
