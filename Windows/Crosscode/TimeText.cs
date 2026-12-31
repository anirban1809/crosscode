using System.Globalization;

namespace Crosscode;

/// <summary>Says in words how long ago something was.</summary>
public static class TimeText
{
    /// <summary>Examples: "2 hours ago", "yesterday", "last month"</summary>
    public static string Since(DateTimeOffset date)
    {
        const int daysPerWeek = 7;
        const int daysPerMonth = 30;
        const int daysPerYear = 365;
        TimeSpan time = DateTimeOffset.Now - date;
        int days = (int)time.TotalDays;
        if (time.TotalMinutes < 1)
        {
            return "now";
        }
        if (time.TotalHours < 1)
        {
            return CountText((int)time.TotalMinutes, "minute");
        }
        if (days < 1)
        {
            return CountText((int)time.TotalHours, "hour");
        }
        if (days < daysPerWeek)
        {
            return days == 1 ? "yesterday" : CountText(days, "day");
        }
        if (days < daysPerMonth)
        {
            int weeks = days / daysPerWeek;
            return weeks == 1 ? "last week" : CountText(weeks, "week");
        }
        if (days < daysPerYear)
        {
            int months = days / daysPerMonth;
            return months == 1 ? "last month" : CountText(months, "month");
        }
        int years = days / daysPerYear;
        return years == 1 ? "last year" : CountText(years, "year");
    }

    /// <summary>The whole date with the time, in the way that the user chose in Windows.</summary>
    public static string Full(DateTimeOffset date) => date.LocalDateTime.ToString("f", CultureInfo.CurrentCulture);

    private static string CountText(int count, string unit) => count == 1 ? $"1 {unit} ago" : $"{count} {unit}s ago";
}
