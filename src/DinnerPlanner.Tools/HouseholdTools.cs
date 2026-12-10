// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.DynamoDBv2.Model;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Tools;

/// <summary>
/// The notes and ratings tools.
/// </summary>
public sealed partial class ToolHandler
{
    /// <summary>
    /// Lists the household's notes for a week.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <returns>The week's notes, ordered by date.</returns>
    private async Task<object> GetNotesAsync(string week)
    {
        QueryResponse response = await _dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = _notesTable,
            KeyConditionExpression = "weekStart = :week",
            ExpressionAttributeValues = new() { [":week"] = new() { S = week } },
        });

        var notes = (response.Items ?? [])
            .Select(item => new { date = item["date"].S, text = item["text"].S })
            .OrderBy(note => note.date, StringComparer.Ordinal)
            .ToList();

        return new { weekStart = week, notes };
    }

    /// <summary>
    /// Saves a note about a specific day, such as an away day, guests or an event.
    /// </summary>
    /// <param name="date">The day the note is about.</param>
    /// <param name="text">The note.</param>
    /// <returns>The saved note.</returns>
    private async Task<object> AddNoteAsync(DateOnly date, string text)
    {
        await _dynamoDb.PutItemAsync(_notesTable, new()
        {
            ["weekStart"] = new() { S = Weeks.Format(Weeks.MondayOf(date)) },
            ["id"] = new() { S = Guid.NewGuid().ToString("N") },
            ["date"] = new() { S = Weeks.Format(date) },
            ["text"] = new() { S = text },
        });

        return new { saved = true, date = Weeks.Format(date), text };
    }

    /// <summary>
    /// Records the family's rating of a dinner, replacing an earlier rating of the same dish.
    /// </summary>
    /// <param name="name">The dish.</param>
    /// <param name="stars">The rating, 1 to 5.</param>
    /// <returns>The saved rating.</returns>
    private async Task<object> RateDinnerAsync(string name, int stars)
    {
        string lastRated = Weeks.Format(Today);
        await _dynamoDb.PutItemAsync(_ratingsTable, new()
        {
            ["name"] = new() { S = name },
            ["stars"] = new() { N = stars.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            ["lastRated"] = new() { S = lastRated },
        });

        return new { saved = true, name, stars, lastRated };
    }

    /// <summary>
    /// Lists the family's best-rated dinners.
    /// </summary>
    /// <returns>Up to 10 dinners rated 4 stars or more, best first.</returns>
    private async Task<object> GetFavoritesAsync()
    {
        // A scan is fine for one household's ratings.
        ScanResponse response = await _dynamoDb.ScanAsync(new ScanRequest { TableName = _ratingsTable });

        var favorites = (response.Items ?? [])
            .Select(item => new { name = item["name"].S, stars = int.Parse(item["stars"].N), lastRated = item["lastRated"].S })
            .Where(rating => rating.stars >= 4)
            .OrderByDescending(rating => rating.stars)
            .ThenByDescending(rating => rating.lastRated, StringComparer.Ordinal)
            .Take(10)
            .ToList();

        return new { favorites };
    }
}
