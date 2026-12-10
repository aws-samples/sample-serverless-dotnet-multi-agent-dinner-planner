// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text;
using System.Text.Json;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Agents.Critic;

/// <summary>
/// The Critic's prompts, tools and result structure.
/// </summary>
internal static class Prompts
{
    /// <summary>
    /// The gateway tools the Critic may use.
    /// </summary>
    public static readonly string[] Tools = ["getProfile", "getOffers", "getSchoolMenu", "getNotes"];

    /// <summary>
    /// The system prompt.
    /// </summary>
    public const string System = """
        You review a family's weekly dinner plan and hold it to a high bar.

        Steps:
        1. Call getProfile, getOffers, getSchoolMenu and getNotes for the week.
        2. Check every dinner against the school lunch served that day. A dinner that repeats or closely
           resembles it is a significant issue.
        3. Score the plan from 0 to 100 on:
           - variety of proteins, cuisines and cooking methods
           - nutritional balance
           - budget: the estimated cost against the weekly budget
           - fit: dislikes, preferences, weekly routines and every note for the week
           - for an alternative: whether it makes the change the family asked for
        4. Call report_complete with your score, feedback and suggested changes.

        Rules:
        - A plan scoring 75 or more is accepted, so score honestly.
        - Every suggested change names the dinner to change and says why.
        - Don't rewrite the plan yourself.
        """;

    /// <summary>
    /// The result structure, shown to the model in the report_complete tool description.
    /// </summary>
    public const string OutputSchema = """
        {
          "score": integer from 0 to 100,
          "feedback": ["what works and what doesn't"],
          "suggestedChanges": ["a concrete change, naming the dinner to change"]
        }
        """;

    private static readonly JsonSerializerOptions IndentedJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// Builds the user prompt with the plan to review.
    /// </summary>
    /// <param name="request">The orchestrator's request.</param>
    /// <returns>The prompt.</returns>
    public static string User(ReviewRequest request)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"Review this dinner plan for the week starting Monday {request.Week}:");
        prompt.AppendLine(JsonSerializer.Serialize(request.Plan, IndentedJson));

        if (request.Alternative is { } alternative)
        {
            prompt.AppendLine().AppendLine($"This is an alternative plan. The family asked: \"{alternative.ChangeRequest}\"");
        }

        return prompt.ToString();
    }
}
