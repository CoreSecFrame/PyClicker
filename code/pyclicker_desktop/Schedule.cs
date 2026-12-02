using Avalonia.Controls;
using Flow = PyClickerRecorder.Workflow.Workflow;

namespace PyClickerRecorder;

internal sealed record Schedule(MacroScheduleMode Mode, DateTime Start, DateTime End, bool Daily)
{
    public Schedule(SavedMacro macro) : this(macro.ScheduleMode, macro.ScheduledTime, macro.ScheduledEndTime, macro.RepeatDaily) { }
    public Schedule(Flow flow) : this(flow.ScheduleMode, flow.ScheduledTime, flow.ScheduledEndTime, flow.RepeatDaily) { }
    public void Apply(SavedMacro macro) => (macro.ScheduleMode, macro.ScheduledTime, macro.ScheduledEndTime, macro.RepeatDaily) = (Mode, Start, End, Daily);
    public void Apply(Flow flow) => (flow.ScheduleMode, flow.ScheduledTime, flow.ScheduledEndTime, flow.RepeatDaily) = (Mode, Start, End, Daily);

    public override string ToString() => Mode switch
    {
        MacroScheduleMode.SpecificTime => Daily ? $"Daily at {Start:T}" : $"Once at {Start:g}",
        MacroScheduleMode.TimeRange => Daily ? $"Daily from {Start:T} to {End:T}" : $"{Start:g} – {End:g}",
        MacroScheduleMode.OnWindowsStartup => "On startup",
        _ => "Manual"
    };

    public bool InRange(DateTime now)
    {
        if (!Daily) return now >= Start && now < End;
        var (time, start, end) = (now.TimeOfDay, Start.TimeOfDay, End.TimeOfDay);
        return end < start ? time >= start || time < end : time >= start && time < end;
    }

    public bool IsDue(DateTime now, DateTime previousCheck, DateTime? lastRun)
    {
        if (!Daily) return now >= Start;
        var occurrence = now.Date + Start.TimeOfDay;
        if (lastRun?.Date == now.Date || occurrence > now) return false;
        return occurrence > previousCheck || now - occurrence < TimeSpan.FromSeconds(1);
    }
}

internal sealed class ScheduleFields
{
    private static readonly string[] Modes = ["Manual", "At a specific time", "In a time range", "On startup"];
    private readonly ComboBox _mode;
    private readonly DatePicker _date;
    private readonly TimePicker _start, _end;
    private readonly CheckBox _daily;

    public ScheduleFields(Panel fields, Schedule schedule)
    {
        var start = schedule.Start.Year <= 2000 ? DateTime.Now : schedule.Start;
        var end = schedule.End.Year <= 2000 ? start.AddHours(1) : schedule.End;
        _mode = Dialogs.Choice(Modes, Modes[Math.Clamp((int)schedule.Mode + 1, 0, 3)]);
        _date = new DatePicker { SelectedDate = new DateTimeOffset(start.Date) };
        _start = new TimePicker { SelectedTime = start.TimeOfDay, ClockIdentifier = "24HourClock" };
        _end = new TimePicker { SelectedTime = end.TimeOfDay, ClockIdentifier = "24HourClock" };
        _daily = Dialogs.Check("Repeat daily", schedule.Daily);
        Dialogs.Field(fields, "Schedule", _mode);
        var timing = new StackPanel { Spacing = 8 };
        Dialogs.Field(timing, "Date", _date);
        Dialogs.Field(timing, "Start time", _start);
        Dialogs.Field(timing, "End time", _end);
        timing.Children.Add(_daily);
        fields.Children.Add(timing);
        _mode.SelectionChanged += (_, _) => Refresh();
        _daily.IsCheckedChanged += (_, _) => Refresh();
        Refresh();

        void Refresh()
        {
            timing.IsVisible = _mode.SelectedIndex is 1 or 2;
            _date.IsEnabled = _daily.IsChecked != true;
            _end.IsEnabled = _mode.SelectedIndex == 2;
        }
    }

    public Schedule Value()
    {
        var mode = (MacroScheduleMode)(_mode.SelectedIndex - 1);
        var date = _date.SelectedDate?.Date ?? DateTime.Today;
        var start = date + (_start.SelectedTime ?? TimeSpan.Zero);
        var end = date + (_end.SelectedTime ?? TimeSpan.Zero);
        if (mode == MacroScheduleMode.TimeRange && start == end)
            throw new InvalidOperationException("Start and end times must be different.");
        if (end < start) end = end.AddDays(1);
        return new(mode, start, end, _daily.IsChecked == true);
    }
}
