namespace PersonalPlanner;

internal sealed class ReminderQueue(ScheduleService schedule, TimeProvider clock)
{
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);
    private const int MaxEntries = 3;
    // The native notification buffer reserves one of its 256 characters for the terminator.
    private const int MaxTextLength = 255;
    private HashSet<string> queued = [];
    private PendingReminder[] submitted = [];
    private long? lastNotification;

    internal void Check(DateTime now, Action<string, string, PendingReminder[]> show)
    {
        var due = schedule.DueReminders(now, queued);
        queued = due.Select(item => item.Key).ToHashSet();
        if (submitted.Length > 0)
        {
            RecordSubmission(now);
            return;
        }
        if (due.Length == 0 || lastNotification is { } last && clock.GetElapsedTime(last) < CheckInterval) return;

        var entries = new List<PendingReminder>(MaxEntries);
        var lines = new List<string>(MaxEntries);
        var length = 0;
        foreach (var item in due.Take(MaxEntries))
        {
            var line = item.Text;
            if (length + lines.Count + line.Length > MaxTextLength)
            {
                if (lines.Count > 0) break;
                var limit = MaxTextLength - 1;
                if (char.IsHighSurrogate(line[limit - 1])) limit--;
                line = line[..limit] + "…";
            }
            lines.Add(line);
            entries.Add(item);
            length += line.Length;
        }

        var title = entries.Count == 1 ? "日程提醒" : $"{entries.Count} 项日程提醒";
        show(title, string.Join("\n", lines), entries.ToArray());
        submitted = entries.ToArray();
        lastNotification = clock.GetTimestamp();
        RecordSubmission(now);
    }

    // Reminders the user chose to see again later: they are not recorded as sent and fire again after the snooze.
    internal void Forget(IEnumerable<string> keys)
    {
        var postponed = keys.ToHashSet();
        submitted = submitted.Where(item => !postponed.Contains(item.Key)).ToArray();
        queued.ExceptWith(postponed);
    }

    private void RecordSubmission(DateTime now)
    {
        schedule.MarkRemindersSent(submitted, now);
        queued.ExceptWith(submitted.Select(item => item.Key));
        submitted = [];
    }
}
