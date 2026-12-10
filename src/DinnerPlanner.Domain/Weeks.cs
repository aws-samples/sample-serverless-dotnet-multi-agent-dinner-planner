// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Globalization;

namespace DinnerPlanner.Domain;

/// <summary>
/// Date helpers. Weeks run Monday to Sunday and dates are YYYY-MM-DD.
/// </summary>
public static class Weeks
{
    /// <summary>
    /// The date format used everywhere.
    /// </summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// Returns the Monday of the week that contains the date.
    /// </summary>
    /// <param name="date">Any date.</param>
    /// <returns>The Monday.</returns>
    public static DateOnly MondayOf(DateOnly date)
    {
        return date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
    }

    /// <summary>
    /// Returns the Monday of next week.
    /// </summary>
    /// <param name="today">Today's date.</param>
    /// <returns>The Monday after this week.</returns>
    public static DateOnly NextMonday(DateOnly today)
    {
        return MondayOf(today).AddDays(7);
    }

    /// <summary>
    /// Formats a date as YYYY-MM-DD.
    /// </summary>
    /// <param name="date">The date.</param>
    /// <returns>The formatted date.</returns>
    public static string Format(DateOnly date)
    {
        return date.ToString(DateFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns the date of a weekday in a week.
    /// </summary>
    /// <param name="week">The Monday of the week, YYYY-MM-DD.</param>
    /// <param name="day">The weekday name, such as "Wednesday".</param>
    /// <returns>The date as YYYY-MM-DD, or null when the day isn't a weekday name.</returns>
    public static string? DateOf(string week, string day)
    {
        return TryParse(week, out DateOnly monday) && Enum.TryParse(day, ignoreCase: true, out DayOfWeek weekday) && Enum.IsDefined(weekday)
            ? Format(monday.AddDays(((int)weekday + 6) % 7))
            : null;
    }

    /// <summary>
    /// Parses a YYYY-MM-DD date.
    /// </summary>
    /// <param name="value">The date text.</param>
    /// <param name="date">The parsed date.</param>
    /// <returns>True when the text is a valid date.</returns>
    public static bool TryParse(string? value, out DateOnly date)
    {
        return DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
