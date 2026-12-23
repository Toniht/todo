using System.Text.RegularExpressions;

namespace PersonalPlanner;

internal readonly record struct BusySlot(DateTime Start, DateTime End);

// How much of a day is taken and how much working time it offers.
//   Used          everything that occupies time on that day (union, split at midnight), inside or outside working hours
//   WithinHours   the part of Used that falls inside working hours and outside breaks
//   Available     working minutes of the day after breaks
//   Remaining     Available minus WithinHours, never negative
internal sealed record DayLoad(DateTime Day, bool WorkingDay, TimeSpan Available, TimeSpan Used, TimeSpan WithinHours)
{
    internal TimeSpan Remaining => WorkingDay ? TimeSpan.FromTicks(Math.Max(0, (Available - WithinHours).Ticks)) : TimeSpan.Zero;
    internal bool Overloaded => WorkingDay && WithinHours > Available;
    internal string Summary => !WorkingDay
        ? Used > TimeSpan.Zero ? $"休息日 · 已占用 {Availability.Hours(Used)}" : "休息日"
        : $"工作内 {Availability.Hours(WithinHours)} / 容量 {Availability.Hours(Available)} · 剩余 {Availability.Hours(Remaining)}" + (Used > WithinHours ? $" · 工作外 {Availability.Hours(Used - WithinHours)}" : "");
}

// Working hours per weekday, breaks, free slots and daily load. The planner and the workload display share this class
// so both always agree on what "available" means.
internal static class Availability
{
    private static readonly Regex Clock = new(@"^(\d{1,2}):(\d{2})$", RegexOptions.Compiled);

    internal static string Hours(TimeSpan span) => $"{(int)span.TotalHours}h{span.Minutes % 60:00}";

    // A clock that is safe to construct: hours 0-23 and minutes 0-59 only. "24:00" is accepted as the end of a day.
    internal static TimeOnly? TryClock(string? text)
    {
        var match = Clock.Match((text ?? "").Trim().Replace('：', ':'));
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[1].Value, out var hour) || !int.TryParse(match.Groups[2].Value, out var minute)) return null;
        if (hour == 24 && minute == 0) return new TimeOnly(23, 59, 59);
        return hour is >= 0 and <= 23 && minute is >= 0 and <= 59 ? new TimeOnly(hour, minute) : null;
    }

    internal static WorkdaySpec[] LegacyWorkdays(int start, int end, bool weekends)
    {
        var from = TryClock($"{Math.Clamp(start, 0, 23)}:00")!.Value;
        // The original end hour was exclusive and allowed 24; it becomes the last minute of that day.
        var to = Math.Clamp(end, 1, 24) == 24 ? new TimeOnly(23, 59, 59) : TryClock($"{Math.Clamp(end, 1, 23)}:00")!.Value;
        if (to <= from) to = new TimeOnly(23, 59, 59);
        return Enumerable.Range(0, 7).Select(index => new WorkdaySpec(index < 5 || weekends, from, to)).ToArray();
    }

    internal static WorkdaySpec For(Preferences settings, DateOnly day)
    {
        var index = ((int)day.DayOfWeek + 6) % 7;
        var days = settings.Workdays;
        // Corrupt or missing rows fall back to a plain weekday, so a damaged preference never crashes the calendar.
        return index < days.Length ? days[index] : new WorkdaySpec(index < 5, new TimeOnly(9, 0), new TimeOnly(18, 0));
    }

    internal static bool IsWorkingDay(Preferences settings, DateOnly day) => For(settings, day).Working;

    private static string Normalize(string? text) => (text ?? "").Replace('：', ':').Replace('－', '-');

    // Parses one "HH:mm-HH:mm" piece; returns null for anything that is not a valid, forward interval.
    private static (TimeOnly Start, TimeOnly End)? TryBreak(string piece)
    {
        var pieces = piece.Split('-', '–', '~');
        if (pieces.Length != 2) return null;
        var from = TryClock(pieces[0]);
        var to = TryClock(pieces[1]);
        if (from is null || to is null || to <= from) return null;
        return (from.Value, to.Value);
    }

    // Breaks of a day as a sorted, non-overlapping union, so overlapping entries are never subtracted twice.
    internal static (TimeOnly Start, TimeOnly End)[] ParseBreaks(string? text)
    {
        var pieces = new List<(TimeOnly Start, TimeOnly End)>();
        foreach (var part in Normalize(text).Split([';', '；', ',', '，', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (TryBreak(part) is { } valid) pieces.Add(valid);
        var union = new List<(TimeOnly Start, TimeOnly End)>();
        foreach (var piece in pieces.OrderBy(piece => piece.Start))
        {
            if (union.Count > 0 && piece.Start <= union[^1].End)
            {
                if (piece.End > union[^1].End) union[^1] = (union[^1].Start, piece.End);
                continue;
            }
            union.Add(piece);
        }
        return union.ToArray();
    }

    internal static string FormatBreaks(IEnumerable<(TimeOnly Start, TimeOnly End)> breaks) =>
        string.Join(";", breaks.Select(item => $"{item.Start:HH:mm}-{item.End:HH:mm}"));

    // Strict validation for the settings dialog: every piece must be a valid forward interval.
    internal static bool ValidBreaks(string? text, out string message)
    {
        message = "";
        var parts = Normalize(text).Split([';', '；', ',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
            if (TryBreak(part) is null)
            {
                message = "休息时间请写成 12:00-13:00 这样的格式（小时 0–23，分钟 0–59，结束晚于开始），多段用分号分隔。";
                return false;
            }
        return true;
    }

    // Working minutes of a day after the union of its breaks.
    internal static TimeSpan WorkingMinutes(WorkdaySpec day)
    {
        if (!day.Working || day.End <= day.Start) return TimeSpan.Zero;
        var span = day.End - day.Start;
        foreach (var (start, end) in ParseBreaks(day.Breaks))
        {
            var from = start < day.Start ? day.Start : start;
            var to = end > day.End ? day.End : end;
            if (to > from) span -= to - from;
        }
        return span > TimeSpan.Zero ? span : TimeSpan.Zero;
    }

    // Whether a time span lies entirely inside working hours, break excluded; multi-day spans are checked day by day.
    internal static bool FitsWorkingHours(Preferences settings, DateTime start, DateTime end)
    {
        for (var day = start.Date; day < end; day = day.AddDays(1))
        {
            var spec = For(settings, DateOnly.FromDateTime(day));
            if (!spec.Working || spec.End <= spec.Start) return false;
            // Only the part of the span that falls on this day has to lie inside this day's hours.
            var spanStart = start > day ? start : day;
            var spanEnd = end < day.AddDays(1) ? end : day.AddDays(1);
            if (spanEnd <= spanStart) continue;
            var windowStart = day.Add(spec.Start.ToTimeSpan());
            var windowEnd = day.Add(spec.End.ToTimeSpan());
            if (spanStart < windowStart || spanEnd > windowEnd) return false;
            foreach (var (breakStart, breakEnd) in ParseBreaks(spec.Breaks))
                if (CalendarDates.Overlaps(spanStart, spanEnd, day.Add(breakStart.ToTimeSpan()), day.Add(breakEnd.ToTimeSpan()))) return false;
        }
        return true;
    }

    // Free working slots between now and the horizon, excluding busy intervals and breaks.
    internal static List<BusySlot> FreeSlots(Preferences settings, DateTime now, DateTime horizon, IEnumerable<BusySlot> busy)
    {
        var free = new List<BusySlot>();
        var nextQuarter = new DateTime((now.Ticks + TimeSpan.TicksPerMinute * 15 - 1) / (TimeSpan.TicksPerMinute * 15) * (TimeSpan.TicksPerMinute * 15));
        var ordered = busy.Select(slot => slot with { Start = slot.Start < slot.End ? slot.Start : slot.End, End = slot.End > slot.Start ? slot.End : slot.Start })
            .OrderBy(slot => slot.Start).ToArray();
        for (var day = now.Date; day < horizon; day = day.AddDays(1))
        {
            var spec = For(settings, DateOnly.FromDateTime(day));
            if (!spec.Working || spec.End <= spec.Start) continue;
            var windows = Subtract([(day.Add(spec.Start.ToTimeSpan()), day.Add(spec.End.ToTimeSpan()))], ParseBreaks(spec.Breaks).Select(item => (day.Add(item.Start.ToTimeSpan()), day.Add(item.End.ToTimeSpan()))));
            foreach (var (windowStart, windowEnd) in windows)
            {
                var cursor = windowStart < nextQuarter ? nextQuarter : windowStart;
                if (cursor >= windowEnd) continue;
                foreach (var item in ordered)
                {
                    if (!CalendarDates.Overlaps(cursor, windowEnd, item.Start, item.End)) continue;
                    if (item.Start > cursor) free.Add(new(cursor, item.Start));
                    cursor = item.End > cursor ? item.End : cursor;
                    if (cursor >= windowEnd) break;
                }
                if (cursor < windowEnd) free.Add(new(cursor, windowEnd));
            }
        }
        return free;
    }

    private static List<(DateTime Start, DateTime End)> Subtract(List<(DateTime Start, DateTime End)> windows, IEnumerable<(DateTime Start, DateTime End)> cuts)
    {
        var result = windows;
        foreach (var (from, to) in cuts.OrderBy(cut => cut.Start))
        {
            var next = new List<(DateTime, DateTime)>();
            foreach (var (start, end) in result)
            {
                if (to <= start || from >= end) { next.Add((start, end)); continue; }
                if (from > start) next.Add((start, from));
                if (to < end) next.Add((to, end));
            }
            result = next;
        }
        return result;
    }

    // Union of intervals clipped to one day.
    private static List<(DateTime Start, DateTime End)> Union(DateTime dayStart, DateTime dayEnd, IEnumerable<BusySlot> busy)
    {
        var clipped = busy.Select(slot => (Start: slot.Start < dayStart ? dayStart : slot.Start, End: slot.End > dayEnd ? dayEnd : slot.End))
            .Where(slot => slot.End > slot.Start).OrderBy(slot => slot.Start).ToArray();
        var union = new List<(DateTime Start, DateTime End)>();
        foreach (var slot in clipped)
        {
            if (union.Count > 0 && slot.Start <= union[^1].End)
            {
                if (slot.End > union[^1].End) union[^1] = (union[^1].Start, slot.End);
                continue;
            }
            union.Add(slot);
        }
        return union;
    }

    private static TimeSpan Total(IEnumerable<(DateTime Start, DateTime End)> intervals) => intervals.Aggregate(TimeSpan.Zero, (sum, item) => sum + (item.End - item.Start));

    internal static DayLoad Load(Preferences settings, DateTime day, IEnumerable<BusySlot> busy)
    {
        var dayStart = day.Date;
        var dayEnd = dayStart.AddDays(1);
        var union = Union(dayStart, dayEnd, busy);
        var spec = For(settings, DateOnly.FromDateTime(day));
        var available = WorkingMinutes(spec);
        if (!spec.Working || spec.End <= spec.Start) return new(dayStart, false, TimeSpan.Zero, Total(union), TimeSpan.Zero);
        var windows = Subtract([(dayStart.Add(spec.Start.ToTimeSpan()), dayStart.Add(spec.End.ToTimeSpan()))],
            ParseBreaks(spec.Breaks).Select(item => (dayStart.Add(item.Start.ToTimeSpan()), dayStart.Add(item.End.ToTimeSpan()))));
        var within = Total(union.SelectMany(item => windows.Select(window => (Start: item.Start > window.Start ? item.Start : window.Start, End: item.End < window.End ? item.End : window.End)))
            .Where(item => item.End > item.Start));
        return new(dayStart, true, available, Total(union), within);
    }
}
