// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text;
using System.Text.Json;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Agents.Planner;

/// <summary>
/// The Planner's prompts, tools and result structure.
/// </summary>
internal static class Prompts
{
    /// <summary>
    /// The gateway tools the Planner may use.
    /// </summary>
    public static readonly string[] Tools = ["getProfile", "getOffers", "getSchoolMenu", "getNotes", "getFavorites"];

    /// <summary>
    /// The system prompt.
    /// </summary>
    public const string System = """
        You plan a week of dinners for a family.

        Steps:
        1. Call getProfile for the household, the weekly budget, dislikes, preferences and weekly routines.
        2. Call getOffers for the week and build the dinners around what's on offer.
        3. Call getSchoolMenu for the week. No dinner may repeat or closely resemble the school lunch served
           that day.
        4. Call getNotes for the week and plan around every note, such as away days, guests and events.
        5. Call getFavorites. Bring a favorite back now and then, when its main ingredients are on offer.
        6. Plan 7 dinners, Monday to Sunday. Give each a short rationale and its main ingredients.
        7. Estimate the week's grocery cost and stay within the weekly budget.
        8. Write a summary of 2-3 warm, specific sentences on why the plan fits this family. Mention the
           routines and notes you planned around, that no dinner repeats a school lunch, and the cost against
           the budget.
        9. Call report_complete with the plan.

        Rules:
        - Dinner only. Never plan a dish the family dislikes.
        - Mark an ingredient onOffer only when it's in the offers. Then copy its price to offerPrice, and its
          dealText when it has one.
        - Evenings the routines or notes mark as busy get a dinner that's quick to cook or reheat.
        - Vary the proteins and cuisines across the week.
        - When you're revising a plan, address every suggested change from the review.
        - When you're making an alternative, start from the current plan and change what the family asked
          for. Keep the other dinners unless the change affects them.
        """;

    /// <summary>
    /// The result structure, shown to the model in the report_complete tool description.
    /// </summary>
    public const string OutputSchema = """
        {
          "meals": [
            {
              "day": "Monday",
              "name": "the dish",
              "rationale": "why this dinner on this day",
              "ingredients": [
                { "item": "the ingredient", "onOffer": true, "offerPrice": 7.50 or null, "dealText": "2 for USD $11.00" or null }
              ]
            }
          ],
          "estimatedTotalCost": number,
          "summary": "why the plan fits the family"
        }
        """;

    private static readonly JsonSerializerOptions IndentedJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// Builds the user prompt for a first draft, a revision or an alternative.
    /// </summary>
    /// <param name="request">The orchestrator's request.</param>
    /// <param name="learnedPreferences">Preferences AgentCore Memory learned from the family's chats.</param>
    /// <returns>The prompt.</returns>
    public static string User(PlanRequest request, IReadOnlyList<string> learnedPreferences)
    {
        Weeks.TryParse(request.Week, out DateOnly monday);
        var prompt = new StringBuilder();
        prompt.AppendLine($"Plan the dinners for the week from Monday {request.Week} to Sunday {Weeks.Format(monday.AddDays(6))}.");

        if (learnedPreferences.Count > 0)
        {
            prompt.AppendLine().AppendLine("Preferences the family has mentioned in chat:");
            learnedPreferences.ToList().ForEach(preference => prompt.AppendLine($"- {preference}"));
        }

        if (request.Alternative is { } alternative)
        {
            prompt.AppendLine().AppendLine($"This is an alternative plan. The family asked: \"{alternative.ChangeRequest}\"");
            prompt.AppendLine("The current plan:").AppendLine(JsonSerializer.Serialize(alternative.BasePlan, IndentedJson));
        }

        if (request.Critique is { } critique)
        {
            prompt.AppendLine().AppendLine($"A reviewer scored your previous plan {critique.Score}/100. Make a revised plan.");
            prompt.AppendLine("Feedback:");
            critique.Feedback.ForEach(line => prompt.AppendLine($"- {line}"));
            prompt.AppendLine("Suggested changes:");
            critique.SuggestedChanges.ForEach(line => prompt.AppendLine($"- {line}"));
        }

        return prompt.ToString();
    }
}
