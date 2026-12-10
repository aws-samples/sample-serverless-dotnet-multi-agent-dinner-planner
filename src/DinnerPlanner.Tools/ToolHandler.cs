// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DocumentModel;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda;
using Amazon.Lambda.Core;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Tools;

/// <summary>
/// Handles the MCP tool calls that the AgentCore Gateway routes to this Lambda function.
/// </summary>
public sealed partial class ToolHandler
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private readonly IAmazonDynamoDB _dynamoDb;
    private readonly IAmazonLambda _lambda;
    private readonly string _offersTable = RequiredEnvironment("OFFERS_TABLE_NAME");
    private readonly string _schoolMenusTable = RequiredEnvironment("SCHOOL_MENUS_TABLE_NAME");
    private readonly string _plansTable = RequiredEnvironment("PLANS_TABLE_NAME");
    private readonly string _notesTable = RequiredEnvironment("NOTES_TABLE_NAME");
    private readonly string _ratingsTable = RequiredEnvironment("RATINGS_TABLE_NAME");
    private readonly string _orchestrator = RequiredEnvironment("ORCHESTRATOR_FUNCTION");

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="dynamoDb">The client for the tables.</param>
    /// <param name="lambda">The client that starts alternative planning runs.</param>
    public ToolHandler(IAmazonDynamoDB dynamoDb, IAmazonLambda lambda)
    {
        _dynamoDb = dynamoDb;
        _lambda = lambda;
    }

    /// <summary>
    /// Runs the tool named in the invocation context with the arguments in the event.
    /// </summary>
    /// <param name="input">The event: a JSON object of the tool's arguments.</param>
    /// <param name="context">The Lambda context. Its client context carries the tool name.</param>
    /// <returns>The tool result as JSON.</returns>
    public async Task<Stream> HandleAsync(Stream input, ILambdaContext context)
    {
        using var args = await ToolArguments.ReadAsync(input);
        string tool = ToolName(context);
        context.Logger.LogInformation("Tool call: {Tool}", tool);

        object result;
        try
        {
            result = tool switch
            {
                "getProfile" => Household.Profile,
                "getOffers" => await GetWeekDataAsync(_offersTable, args.Week("weekStart"), "offers"),
                "getSchoolMenu" => await GetWeekDataAsync(_schoolMenusTable, args.Week("weekStart"), "school lunches"),
                "getNotes" => await GetNotesAsync(args.Week("weekStart")),
                "addNote" => await AddNoteAsync(args.Date("date"), args.String("text", maxLength: 500)),
                "rateDinner" => await RateDinnerAsync(args.String("name", maxLength: 200), args.Integer("stars", 1, 5)),
                "getFavorites" => await GetFavoritesAsync(),
                "getPlan" => await GetPlanAsync(args.Week("weekStart")),
                "replaceDinner" => await ReplaceDinnerAsync(
                    args.Date("date"), args.String("name", maxLength: 200), args.String("rationale", maxLength: 500)),
                "requestAlternative" => await RequestAlternativeAsync(args.Week("weekStart"), args.String("changeRequest", maxLength: 500)),
                "listAlternatives" => await ListAlternativesAsync(args.Week("weekStart")),
                "adoptAlternative" => await AdoptAlternativeAsync(
                    args.Week("weekStart"), args.String("alternativeId", maxLength: 50), args.OptionalStringList("days")),
                _ => throw new ArgumentException($"Unknown tool '{tool}'."),
            };
        }
        catch (ArgumentException ex)
        {
            // Returned as data so the model can correct its arguments and call again.
            result = new { error = ex.Message };
        }

        var output = new MemoryStream();
        await JsonSerializer.SerializeAsync(output, result, Json);
        output.Position = 0;
        return output;
    }

    /// <summary>
    /// Reads a week's offers or school lunches, stored by the ingestion function.
    /// </summary>
    /// <param name="table">The offers or school menus table.</param>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="what">What the data is, for the message when there is none.</param>
    /// <returns>The week's items, or a message saying there are none yet.</returns>
    private async Task<object> GetWeekDataAsync(string table, string week, string what)
    {
        GetItemResponse response = await _dynamoDb.GetItemAsync(table, new() { ["weekStart"] = new() { S = week } });
        if (response.Item is not { Count: > 0 })
        {
            return new { weekStart = week, message = $"No {what} have been loaded for this week yet." };
        }

        // The item is { weekStart, items }, returned as is.
        return JsonSerializer.Deserialize<JsonElement>(Document.FromAttributeMap(response.Item).ToJson());
    }

    /// <summary>
    /// Extracts the tool name from the client context, which the gateway sets as "{target}___{tool}".
    /// </summary>
    /// <param name="context">The Lambda context.</param>
    /// <returns>The tool name without the target prefix.</returns>
    private static string ToolName(ILambdaContext context)
    {
        if (context.ClientContext?.Custom is null
            || !context.ClientContext.Custom.TryGetValue("bedrockAgentCoreToolName", out string? qualified)
            || string.IsNullOrEmpty(qualified))
        {
            throw new InvalidOperationException("No tool name in the client context. This function is invoked by the AgentCore Gateway.");
        }

        const string Delimiter = "___";
        int index = qualified.IndexOf(Delimiter, StringComparison.Ordinal);
        return index < 0 ? qualified : qualified[(index + Delimiter.Length)..];
    }

    /// <summary>
    /// Today's date. Past dinners can't change.
    /// </summary>
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>
    /// Reads a required environment variable.
    /// </summary>
    /// <param name="name">The variable name.</param>
    /// <returns>The value.</returns>
    private static string RequiredEnvironment(string name)
    {
        return Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Environment variable {name} is not set.");
    }
}
