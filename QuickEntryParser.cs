using System.Text.RegularExpressions;

namespace PersonalPlanner;

// Reads a Chinese relative date out of quick-entry text such as "下周五交报告" and returns the remaining title.
internal static class QuickEntryParser
{
    internal readonly record struct Result(string Title, DateOnly? Due, TimeOnly? DueTime, string? Phrase, RepeatRule? Repeat = null);

    private sealed record Pattern(Regex Prefix, Regex Suffix, Func<Match, DateOnly, DateOnly?> Resolve);

    private const string Number = "[0-9一二两三四五六七八九十]+";
    private static readonly char[] Separators = [' ', '\t', '\u3000', ',', '，', '、', ';', '；', ':', '：', '-', '—', '–', '·', '。', '.', '!', '！', '?', '？'];

    private static readonly Pattern[] Patterns =
    [
        Make("今天|今日", (_, today) => today),
        Make("明天|明日", (_, today) => today.AddDays(1)),
        Make("大后天", (_, today) => today.AddDays(3)),
        Make("后天", (_, today) => today.AddDays(2)),
        Make("(下下|下|本|这)?(?:周|星期|礼拜)([一二三四五六日天])", (match, today) =>
            Weekday(match.Groups[1].Value, match.Groups[2].Value, today)),
        Make("(?:(明年|后年)\\s*)?(\\d{4})年(\\d{1,2})月(\\d{1,2})[日号]", (match, today) =>
            ReadNumber(match.Groups[2].Value) is { } year && ReadNumber(match.Groups[3].Value) is { } month && ReadNumber(match.Groups[4].Value) is { } day
                ? Exact(match.Groups[1].Value, year, month, day, today) : null),
        Make("(?:(明年|后年)\\s*)?(\\d{1,2})月(\\d{1,2})[日号]", (match, today) =>
            ReadNumber(match.Groups[2].Value) is { } month && ReadNumber(match.Groups[3].Value) is { } day ? Exact(match.Groups[1].Value, null, month, day, today) : null),
        // The slash form needs separation from surrounding words so fractions like 3/4 stay plain text.
        Make("(?<![0-9/\\p{L}])(\\d{1,2})/(\\d{1,2})(?![0-9/\\p{L}])", (match, today) =>
            ReadNumber(match.Groups[1].Value) is { } month && ReadNumber(match.Groups[2].Value) is { } day ? Exact("", null, month, day, today) : null),
        Make($"({Number})天后", (match, today) => ReadNumber(match.Groups[1].Value) is { } days ? Within(today, days, (date, count) => date.AddDays(count)) : null),
        Make($"({Number})(?:周|星期)后", (match, today) => ReadNumber(match.Groups[1].Value) is { } weeks ? Within(today, weeks, (date, count) => date.AddDays(7 * count)) : null),
        Make($"({Number})个月后", (match, today) => ReadNumber(match.Groups[1].Value) is { } months ? Within(today, months, (date, count) => date.AddMonths(count)) : null),
        Make("月底", (_, today) => new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month))),
        // Repeating tasks: "每周五写周报", "每天锻炼", "每月对账", "每年体检". The first occurrence is the next matching day.
        Make("每(?:周|星期|礼拜)([一二三四五六日天])", (match, today) => Weekday("", match.Groups[1].Value, today)),
        Make("每天|每日", (_, today) => today),
        Make("每月", (_, today) => today),
        Make("每年", (_, today) => today)
    ];

    private static readonly Regex ClockPrefix = new(@"^(\d{1,2}):(\d{2})(?![0-9:])", RegexOptions.Compiled);
    private static readonly Regex ClockSuffix = new(@"(?<![0-9:])(\d{1,2}):(\d{2})$", RegexOptions.Compiled);

    private static Pattern Make(string core, Func<Match, DateOnly, DateOnly?> resolve) =>
        new(new Regex(@"^(?:" + core + @")", RegexOptions.Compiled), new Regex(@"(?:" + core + @")$", RegexOptions.Compiled), resolve);

    // The date phrase must open or close the text so that ordinary wording in the middle is never mistaken for a date.
    // Anything out of range or unreadable simply stays plain text; this method never throws.
    internal static Result Parse(string? text, DateOnly today)
    {
        var original = (text ?? "").Trim();
        if (original.Length == 0) return new("", null, null, null);
        try
        {
            return ParseCore(original, today);
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or OverflowException or FormatException or IndexOutOfRangeException)
        {
            return new(original, null, null, null);
        }
    }

    private static Result ParseCore(string original, DateOnly today)
    {
        // Full-width digits are typed with Chinese input methods; treat them like ordinary digits.
        var input = new string(original.Select(character => character is >= '０' and <= '９' ? (char)(character - '０' + '0') : character).ToArray());
        TimeOnly? time = null;
        var clockPhrase = "";
        var clock = ClockPrefix.Match(input);
        if (!clock.Success) clock = ClockSuffix.Match(input);
        if (clock.Success)
        {
            if (!int.TryParse(clock.Groups[1].Value, out var hour) || !int.TryParse(clock.Groups[2].Value, out var minute)
                || hour > 23 || minute > 59) return new(original, null, null, null);
            time = new TimeOnly(hour, minute);
            clockPhrase = " " + clock.Value;
            input = clock.Index == 0 ? input[clock.Length..] : input[..clock.Index];
            input = input.Trim(Separators);
        }

        foreach (var pattern in Patterns)
        {
            var match = pattern.Prefix.Match(input);
            if (match.Success && pattern.Resolve(match, today) is { } fromStart)
                return Build(original, input[match.Length..], fromStart, input[..match.Length] + clockPhrase, time, atStart: true);
            match = pattern.Suffix.Match(input);
            if (match.Success && pattern.Resolve(match, today) is { } fromEnd)
                return Build(original, input[..^match.Length], fromEnd, input[match.Index..] + clockPhrase, time, atStart: false);
        }
        // Without a date the text stays as written; a lone clock is not a due time.
        return new(original, null, null, null);
    }

    private static Result Build(string original, string rest, DateOnly due, string phrase, TimeOnly? time, bool atStart)
    {
        var title = rest.Trim(Separators);
        if (atStart && title.StartsWith("之前", StringComparison.Ordinal)) title = title[2..].Trim();
        if (!atStart && title.EndsWith("之前", StringComparison.Ordinal)) title = title[..^2].Trim();
        // A clock written next to the date is its due time; elsewhere it stays part of the title.
        var clock = atStart ? ClockPrefix.Match(title) : ClockSuffix.Match(title);
        if (clock.Success && int.TryParse(clock.Groups[1].Value, out var hour) && int.TryParse(clock.Groups[2].Value, out var minute)
            && hour <= 23 && minute <= 59)
        {
            time = new TimeOnly(hour, minute);
            phrase += " " + clock.Value;
            title = (atStart ? title[clock.Length..] : title[..clock.Index]).Trim(Separators);
        }
        // A bare date such as "明天" still becomes a task rather than an untitled one.
        return new(title.Length == 0 ? original : title, due, time, phrase, RepeatFor(phrase, due));
    }

    private static readonly Regex WeeklyRepeat = new(@"^每(?:周|星期|礼拜)([一二三四五六日天])", RegexOptions.Compiled);

    // The repeat rule a date phrase asks for, or null for ordinary dates. The anchor is the first occurrence.
    internal static RepeatRule? RepeatFor(string phrase, DateOnly first)
    {
        if (phrase.StartsWith("每天", StringComparison.Ordinal) || phrase.StartsWith("每日", StringComparison.Ordinal)) return new(RepeatFrequency.Daily);
        if (phrase.StartsWith("每月", StringComparison.Ordinal)) return new(RepeatFrequency.Monthly, AnchorDay: first.Day);
        if (phrase.StartsWith("每年", StringComparison.Ordinal)) return new(RepeatFrequency.Yearly);
        var weekly = WeeklyRepeat.Match(phrase);
        if (!weekly.Success) return null;
        var index = weekly.Groups[1].Value switch { "一" => 0, "二" => 1, "三" => 2, "四" => 3, "五" => 4, "六" => 5, _ => 6 };
        return new(RepeatFrequency.Weekly, Days: [(DayOfWeek)((index + 1) % 7)]);
    }

    // Weeks run Monday to Sunday. "下周五" is always the Friday of next week, even when this week has just begun.
    internal static DateOnly? Weekday(string prefix, string day, DateOnly today)
    {
        var index = day switch { "一" => 0, "二" => 1, "三" => 2, "四" => 3, "五" => 4, "六" => 5, _ => 6 };
        var monday = CalendarDates.Monday(today);
        var candidate = monday.AddDays(index);
        return prefix switch
        {
            "下" => candidate.AddDays(7),
            "下下" => candidate.AddDays(14),
            "本" or "这" => candidate,
            _ => candidate < today ? candidate.AddDays(7) : candidate
        };
    }

    private static DateOnly? Exact(string prefix, int? year, int month, int day, DateOnly today)
    {
        if (month is < 1 or > 12) return null;
        // The calendar ends in 9999; year 0, impossible dates and anything beyond it are left as plain text.
        if (year is <= 0) return null;
        var actualYear = (year ?? today.Year) + (prefix == "明年" ? 1 : prefix == "后年" ? 2 : 0);
        if (actualYear > 9999 || day < 1 || day > DateTime.DaysInMonth(actualYear, month)) return null;
        var date = new DateOnly(actualYear, month, day);
        // A month and day without a year that already passed refers to next year.
        return year is null && prefix.Length == 0 && date < today && date.Year < 9999 ? date.AddYears(1) : date;
    }

    private static DateOnly? Within(DateOnly today, int amount, Func<DateOnly, int, DateOnly> add)
    {
        // Check the size before touching the calendar so absurd values cannot overflow.
        if (amount is <= 0 or > 3650) return null;
        var date = add(today, amount);
        return date > today ? date : null;
    }

    private static int? ReadNumber(string text)
    {
        if (int.TryParse(text, out var digits)) return digits;
        var chinese = ParseNumber(text);
        return chinese > 0 ? chinese : null;
    }

    internal static int ParseNumber(string text)
    {
        if (int.TryParse(text, out var digits)) return digits;
        const string numerals = "零一二三四五六七八九";
        text = text.Replace('两', '二');
        if (text == "十") return 10;
        var parts = text.Split('十');
        if (parts.Length == 2)
            return (parts[0].Length == 0 ? 1 : Math.Max(0, numerals.IndexOf(parts[0][0]))) * 10
                + (parts[1].Length == 0 ? 0 : Math.Max(0, numerals.IndexOf(parts[1][0])));
        return Math.Max(0, numerals.IndexOf(text[0]));
    }

    internal static string Describe(DateOnly date, DateOnly today) => date == today ? "今天" : $"{date:M月d日} {CalendarDates.Day(date.ToDateTime(TimeOnly.MinValue))}";
}
