using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TapTapCat;

internal static partial class LocalRequests
{
    [GeneratedRegex(@"^(?:(?:убери|отмени|удали)\s+(?:(?:это|этот|моё|мое|мой)\s+)?(?:напоминание|таймер)|(?:cancel|remove|delete)\s+(?:(?:this|the|my)\s+)?(?:reminder|timer))\s*[.!?]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CancelReminder();

    internal static bool IsReminderCancellation(string request) => CancelReminder().IsMatch(request);

    [GeneratedRegex(@"^(?:(?:поставь|запусти)\s+таймер\s+на|(?:set|start)\s+(?:a\s+)?timer\s+for)\s+(?<n>[0-9]{1,6})\s*(?<unit>сек(?:унд[уы]?|\.)?|мин(?:ут[уы]?|\.)?|час(?:а|ов)?|seconds?|secs?|minutes?|mins?|hours?|hrs?)\s*[.!]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Timer();

    [GeneratedRegex(@"^(?:напомни(?:\s+мне)?\s+через|remind\s+me\s+in)\s+(?<n>[0-9]{1,6})\s*(?<unit>сек(?:унд[уы]?|\.)?|мин(?:ут[уы]?|\.)?|час(?:а|ов)?|seconds?|secs?|minutes?|mins?|hours?|hrs?)\s+(?<title>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Relative();

    [GeneratedRegex(@"^(?:напомни(?:\s+мне)?|remind\s+me)\s+(?<day>сегодня|завтра|today|tomorrow)\s+(?:в|at)\s+(?<hour>[0-9]{1,2}):(?<minute>[0-9]{2})\s+(?<title>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Clock();

    internal static bool TryParse(string request, DateTimeOffset now, TimeZoneInfo zone, out DateTimeOffset due, out string title)
    {
        due = default;
        title = "";
        var match = Timer().Match(request);
        if (!match.Success)
            match = Relative().Match(request);
        if (match.Success)
        {
            int amount = int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (amount == 0)
                throw new ArgumentException("Укажи длительность больше нуля.");
            string unit = match.Groups["unit"].Value.ToLowerInvariant();
            due = unit.StartsWith("ч") || unit.StartsWith("h") ? now.AddHours(amount)
                : unit.StartsWith("м") || unit.StartsWith("m") ? now.AddMinutes(amount)
                : now.AddSeconds(amount);
            title = match.Groups["title"].Success ? match.Groups["title"].Value : "Таймер завершён";
            return true;
        }

        match = Clock().Match(request);
        if (!match.Success)
            return false;
        var current = TimeZoneInfo.ConvertTime(now, zone);
        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        if (hour > 23 || minute > 59)
            throw new ArgumentException("Укажи время в формате ЧЧ:ММ.");
        var local = current.Date.AddHours(hour).AddMinutes(minute);
        if (match.Groups["day"].Value.ToLowerInvariant() is "завтра" or "tomorrow")
            local = local.AddDays(1);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
            throw new ArgumentException("Это время неоднозначно из-за перевода часов. Выбери другое.");
        due = new DateTimeOffset(local, zone.GetUtcOffset(local));
        if (due <= now)
            throw new ArgumentException("Это время уже прошло.");
        title = match.Groups["title"].Value;
        return true;
    }
}
