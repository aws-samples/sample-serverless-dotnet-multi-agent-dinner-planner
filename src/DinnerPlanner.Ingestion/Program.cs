// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DocumentModel;
using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Amazon.Lambda.Serialization.SystemTextJson;
using DinnerPlanner.Domain;
using DinnerPlanner.Ingestion;

// Stores a week's grocery offers and school lunch menu ahead of the planning run.
var dynamoDb = new AmazonDynamoDBClient();
var feed = new SampleFeed();
IOffersSource offersSource = feed;
ISchoolMenuSource schoolMenuSource = feed;
string offersTable = Environment.GetEnvironmentVariable("OFFERS_TABLE_NAME")!;
string schoolMenusTable = Environment.GetEnvironmentVariable("SCHOOL_MENUS_TABLE_NAME")!;

async Task<object> HandleAsync(IngestionEvent? input, ILambdaContext context)
{
    // The weekly schedule sends no week, so plan data is prepared for next week.
    DateOnly weekStart = Weeks.TryParse(input?.WeekStart, out DateOnly requested)
        ? Weeks.MondayOf(requested)
        : Weeks.NextMonday(DateOnly.FromDateTime(DateTime.UtcNow));
    string week = Weeks.Format(weekStart);

    IReadOnlyList<Offer> offers = await offersSource.GetOffersAsync(weekStart, CancellationToken.None);
    IReadOnlyList<SchoolLunch> lunches = await schoolMenuSource.GetLunchesAsync(weekStart, CancellationToken.None);

    await PutWeekAsync(offersTable, week, offers);
    await PutWeekAsync(schoolMenusTable, week, lunches);

    context.Logger.LogInformation("Stored {Offers} offers and {SchoolLunches} school lunches for the week of {Week}.", offers.Count, lunches.Count, week);
    return new { weekStart = week, offers = offers.Count, schoolLunches = lunches.Count };
}

// Stored as native DynamoDB types: items is a list of maps.
async Task PutWeekAsync<T>(string table, string week, IReadOnlyList<T> items)
{
    string json = JsonSerializer.Serialize(new { weekStart = week, items }, JsonSerializerOptions.Web);
    await dynamoDb.PutItemAsync(table, Document.FromJson(json).ToAttributeMap());
}

await LambdaBootstrapBuilder
    .Create<IngestionEvent?, object>(HandleAsync, new DefaultLambdaJsonSerializer())
    .Build()
    .RunAsync();

/// <summary>
/// The ingestion input. The weekly schedule sends an empty event.
/// </summary>
/// <param name="WeekStart">Any date in the week to prepare, YYYY-MM-DD, or null for next week.</param>
internal sealed record IngestionEvent(string? WeekStart);
