// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Globalization;
using System.Text;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Orchestrator;

/// <summary>
/// Emails a finished plan to the family through Amazon SNS.
/// </summary>
/// <param name="sns">The SNS client.</param>
internal sealed class PlanEmail(IAmazonSimpleNotificationService sns)
{
    private readonly string _topicArn = Environment.GetEnvironmentVariable("NOTIFICATIONS_TOPIC_ARN")!;

    /// <summary>
    /// Sends the plan.
    /// </summary>
    /// <param name="week">The Monday of the planned week.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="changeRequest">The family's change request, for an alternative; otherwise null.</param>
    /// <returns>A task that completes when the email is published.</returns>
    public async Task SendAsync(string week, PlannerOutput plan, string? changeRequest)
    {
        var body = new StringBuilder();
        string subject;
        if (changeRequest is null)
        {
            subject = $"Your dinner plan for the week of {week}";
            body.AppendLine($"Your dinner plan for the week of {week} is ready.");
        }
        else
        {
            subject = $"An alternative dinner plan for the week of {week}";
            body.AppendLine($"An alternative dinner plan for the week of {week} is ready.");
            body.AppendLine($"You asked: \"{changeRequest}\"");
        }

        body.AppendLine().AppendLine("Proposed plan:");
        foreach (Meal meal in plan.Meals)
        {
            body.AppendLine($"  - {meal.Day} ({Weeks.DateOf(week, meal.Day)}): {meal.Name}");
            List<string> offers = [.. meal.Ingredients.Where(i => i.OnOffer).Select(OfferLine)];
            if (offers.Count > 0)
            {
                foreach (string line in Wrap($"On offer: {string.Join(", ", offers)}", width: 70))
                {
                    body.AppendLine($"      {line}");
                }
            }
        }

        body.AppendLine().AppendLine("Why this plan fits:");
        foreach (string line in Wrap(plan.Summary, width: 76))
        {
            body.AppendLine(line);
        }
        body.AppendLine().AppendLine($"Estimated grocery cost: {Usd(plan.EstimatedTotalCost)}");

        if (changeRequest is not null)
        {
            body.AppendLine().AppendLine("Ask the Concierge to adopt the whole alternative or just the days you like. Nothing changes until you do.");
        }

        await sns.PublishAsync(new PublishRequest { TopicArn = _topicArn, Subject = subject, Message = body.ToString() });
    }

    /// <summary>
    /// Breaks text into lines at word boundaries. Long lines in a plain-text email get broken mid-word.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="width">The longest line.</param>
    /// <returns>The lines.</returns>
    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            line.Append(line.Length > 0 ? " " : string.Empty).Append(word);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }

    /// <summary>
    /// Formats an on-offer ingredient, showing the multi-buy deal in place of the price when there is one.
    /// </summary>
    /// <param name="ingredient">The ingredient.</param>
    /// <returns>For example "Ready-made lasagna, frozen (2 for USD $9.90)".</returns>
    private static string OfferLine(Ingredient ingredient)
    {
        string? price = ingredient.DealText ?? (ingredient.OfferPrice is { } offerPrice ? Usd(offerPrice) : null);
        return price is null ? ingredient.Item : $"{ingredient.Item} ({price})";
    }

    /// <summary>
    /// Formats an amount in US dollars.
    /// </summary>
    /// <param name="amount">The amount.</param>
    /// <returns>For example "USD $9.90".</returns>
    private static string Usd(decimal amount)
    {
        return string.Create(CultureInfo.InvariantCulture, $"USD ${amount:0.00}");
    }
}
