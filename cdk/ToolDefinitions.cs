// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.CDK.AWS.BedrockAgentCore;

namespace DinnerPlanner.Cdk;

/// <summary>
/// The MCP tools the gateway exposes. The tools Lambda dispatches on these names.
/// </summary>
internal static class ToolDefinitions
{
    private const string WeekStart = "Any date in the week, YYYY-MM-DD.";

    /// <summary>
    /// All tool definitions.
    /// </summary>
    public static IToolDefinition[] All { get; } =
    [
        Tool("getProfile", "Gets the household profile: who lives here, the weekly dinner budget, dislikes, preferences and weekly routines."),
        Tool("getOffers", "Gets a week's grocery offers with prices and multi-buy deals.",
            Text("weekStart", WeekStart)),
        Tool("getSchoolMenu", "Gets the children's school lunches for a week, Monday to Friday.",
            Text("weekStart", WeekStart)),
        Tool("getNotes", "Gets the household's notes for a week, such as away days, guests and events.",
            Text("weekStart", WeekStart)),
        Tool("addNote", "Saves a note about a specific day, such as an away day, guests or an event, so future plans take it into account.",
            Text("date", "The day the note is about, YYYY-MM-DD."),
            Text("text", "The note, at most 500 characters.")),
        Tool("rateDinner", "Saves the family's rating of a dinner. A new rating of the same dish replaces the old one.",
            Text("name", "The dish."),
            Number("stars", "The rating, 1 to 5.")),
        Tool("getFavorites", "Gets the family's best-rated dinners."),
        Tool("getPlan", "Gets the current dinner plan for a week.",
            Text("weekStart", WeekStart)),
        Tool("replaceDinner", "Replaces one dinner in the current plan, right away and without review. Only today's and later dinners can change.",
            Text("date", "The day of the dinner to replace, YYYY-MM-DD."),
            Text("name", "The new dish."),
            Text("rationale", "Why the dinner changed.")),
        Tool("requestAlternative", "Starts reworking a week's plan into an alternative. The family gets an email when it's ready, and the current plan doesn't change until they adopt it.",
            Text("weekStart", WeekStart),
            Text("changeRequest", "What the family wants changed.")),
        Tool("listAlternatives", "Lists a week's alternative plans with their status and, once ready, their dinners.",
            Text("weekStart", WeekStart)),
        Tool("adoptAlternative", "Copies an alternative's dinners into the current plan: all remaining days, or only the given days.",
            Text("weekStart", WeekStart),
            Text("alternativeId", "The alternative to adopt."),
            List("days", "The dates to adopt, YYYY-MM-DD. Leave out to adopt every remaining day.", required: false)),
    ];

    /// <summary>
    /// Builds a tool definition.
    /// </summary>
    /// <param name="name">The tool name.</param>
    /// <param name="description">What the tool does, as shown to the model.</param>
    /// <param name="arguments">The arguments.</param>
    /// <returns>The tool definition.</returns>
    private static IToolDefinition Tool(string name, string description, params Argument[] arguments)
    {
        return new ToolDefinition
        {
            Name = name,
            Description = description,
            InputSchema = new SchemaDefinition
            {
                Type = SchemaDefinitionType.OBJECT,
                Properties = arguments.ToDictionary(argument => argument.Name, argument => argument.Schema),
                Required = [.. arguments.Where(argument => argument.Required).Select(argument => argument.Name)],
            },
        };
    }

    /// <summary>
    /// A required string argument.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="description">What the argument is.</param>
    /// <returns>The argument.</returns>
    private static Argument Text(string name, string description)
    {
        return new Argument(name, new SchemaDefinition { Type = SchemaDefinitionType.STRING, Description = description }, Required: true);
    }

    /// <summary>
    /// A required integer argument.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="description">What the argument is.</param>
    /// <returns>The argument.</returns>
    private static Argument Number(string name, string description)
    {
        return new Argument(name, new SchemaDefinition { Type = SchemaDefinitionType.INTEGER, Description = description }, Required: true);
    }

    /// <summary>
    /// A list-of-strings argument.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="description">What the argument is.</param>
    /// <param name="required">Whether the model must pass it.</param>
    /// <returns>The argument.</returns>
    private static Argument List(string name, string description, bool required = true)
    {
        return new Argument(name, new SchemaDefinition
        {
            Type = SchemaDefinitionType.ARRAY,
            Description = description,
            Items = new SchemaDefinition { Type = SchemaDefinitionType.STRING },
        }, required);
    }

    /// <summary>
    /// A tool argument.
    /// </summary>
    /// <param name="Name">The argument name.</param>
    /// <param name="Schema">The argument's schema.</param>
    /// <param name="Required">Whether the model must pass it.</param>
    private sealed record Argument(string Name, ISchemaDefinition Schema, bool Required);
}
