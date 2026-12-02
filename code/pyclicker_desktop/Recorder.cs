using System.Diagnostics;
using System.Drawing;

namespace PyClickerRecorder;

internal sealed class Recorder(DesktopInput desktop)
{
    private readonly Stopwatch _clock = new();
    private readonly List<RecordedAction> _actions = [];
    private Point? _lastPosition;
    private long? _lastTimestamp;
    private double _elapsed;

    public bool IsRecording { get; private set; }

    public void Start()
    {
        desktop.StartListening();
        _actions.Clear();
        _lastPosition = null;
        _lastTimestamp = null;
        _clock.Restart();
        IsRecording = true;
        desktop.Input += Record;
    }

    public List<RecordedAction> Stop()
    {
        desktop.Input -= Record;
        IsRecording = false;
        _clock.Stop();
        return [.. _actions];
    }

    private void Record(RecordedAction action, long timestamp)
    {
        if (action is MouseMoveAction move && _lastPosition is Point last)
        {
            var dx = (long)move.Position.X - last.X;
            var dy = (long)move.Position.Y - last.Y;
            if (dx * dx + dy * dy < 4) return;
        }
        _lastPosition = action switch
        {
            MouseMoveAction movement => movement.Position,
            MouseClickAction click => click.Position,
            MouseScrollAction scroll => scroll.Position,
            _ => _lastPosition
        };

        _elapsed = _lastTimestamp is long lastTimestamp
            ? _elapsed + Math.Max(0, timestamp - lastTimestamp) / 1000.0
            : _clock.Elapsed.TotalSeconds;
        _lastTimestamp = timestamp;
        action.TimeOffset = _elapsed;
        if (_actions.Count != 0)
        {
            double delay = action.TimeOffset - _actions[^1].TimeOffset;
            if (delay > (action is MouseMoveAction ? 0.005 : 0.01))
                _actions.Add(new DelayAction { Duration = delay, TimeOffset = action.TimeOffset });
        }
        _actions.Add(action);
    }
}
