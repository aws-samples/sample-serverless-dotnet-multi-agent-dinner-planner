// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Globalization;
using System.Text.Json;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Ingestion;

/// <summary>
/// A grocery offer.
/// </summary>
/// <param name="Item">The product.</param>
/// <param name="Price">The price for one unit.</param>
/// <param name="Unit">The pack size.</param>
/// <param name="DealText">The multi-buy deal, such as "2 for USD $9.90", or null.</param>
public sealed record Offer(string Item, decimal Price, string Unit, string? DealText = null);

/// <summary>
/// A school lunch.
/// </summary>
/// <param name="Date">The date, YYYY-MM-DD.</param>
/// <param name="Day">The weekday name.</param>
/// <param name="Dish">The dish served.</param>
public sealed record SchoolLunch(string Date, string Day, string Dish);

/// <summary>
/// Provides a week's grocery offers. Replace the sample implementation with a call to a real retailer.
/// </summary>
public interface IOffersSource
{
    /// <summary>
    /// Gets the offers for a week.
    /// </summary>
    /// <param name="weekStart">The Monday of the week.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The offers.</returns>
    Task<IReadOnlyList<Offer>> GetOffersAsync(DateOnly weekStart, CancellationToken cancellationToken);
}

/// <summary>
/// Provides a week's school lunch menu. Replace the sample implementation with a call to a real menu service.
/// </summary>
public interface ISchoolMenuSource
{
    /// <summary>
    /// Gets the school lunches for a week, Monday to Friday.
    /// </summary>
    /// <param name="weekStart">The Monday of the week.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The lunches.</returns>
    Task<IReadOnlyList<SchoolLunch>> GetLunchesAsync(DateOnly weekStart, CancellationToken cancellationToken);
}

/// <summary>
/// A fictional feed embedded in this assembly. It has a few weekly variants, chosen by ISO week, so
/// successive weeks get different offers and menus.
/// </summary>
public sealed class SampleFeed : IOffersSource, ISchoolMenuSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly List<FeedWeek> _weeks;

    /// <summary>
    /// Loads the embedded feed.
    /// </summary>
    public SampleFeed()
    {
        using Stream stream = typeof(SampleFeed).Assembly.GetManifestResourceStream("sample-feed.json")
            ?? throw new InvalidOperationException("The embedded sample-feed.json was not found.");
        _weeks = JsonSerializer.Deserialize<List<FeedWeek>>(stream, Json)
            ?? throw new InvalidOperationException("The sample feed is empty.");
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Offer>> GetOffersAsync(DateOnly weekStart, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<Offer>>(WeekFor(weekStart).Offers);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SchoolLunch>> GetLunchesAsync(DateOnly weekStart, CancellationToken cancellationToken)
    {
        List<SchoolLunch> lunches =
        [
            .. WeekFor(weekStart).SchoolLunches.Select((dish, day) =>
            {
                DateOnly date = weekStart.AddDays(day);
                return new SchoolLunch(Weeks.Format(date), date.DayOfWeek.ToString(), dish);
            }),
        ];
        return Task.FromResult<IReadOnlyList<SchoolLunch>>(lunches);
    }

    /// <summary>
    /// Picks the feed variant for the week's ISO week number.
    /// </summary>
    /// <param name="weekStart">The Monday of the week.</param>
    /// <returns>The variant.</returns>
    private FeedWeek WeekFor(DateOnly weekStart)
    {
        int isoWeek = ISOWeek.GetWeekOfYear(weekStart.ToDateTime(TimeOnly.MinValue));
        return _weeks[isoWeek % _weeks.Count];
    }

    /// <summary>
    /// One variant of the feed.
    /// </summary>
    /// <param name="Offers">The grocery offers.</param>
    /// <param name="SchoolLunches">The school lunch dishes, Monday to Friday.</param>
    private sealed record FeedWeek(List<Offer> Offers, List<string> SchoolLunches);
}
