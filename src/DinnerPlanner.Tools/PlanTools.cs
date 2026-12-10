// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DocumentModel;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Tools;

/// <summary>
/// The plan tools: read the current plan, swap a dinner, and request, list and adopt alternatives.
/// The plans table holds the current plan under the plan id "current" and each alternative under its own id.
/// </summary>
public sealed partial class ToolHandler
{
    private const string CurrentPlanId = "current";
    private const int MaxAlternativesPerWeek = 3;

    /// <summary>
    /// Reads the current dinner plan for a week.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <returns>The plan, or a message saying there is none yet.</returns>
    private async Task<object> GetPlanAsync(string week)
    {
        Dictionary<string, AttributeValue>? item = await GetPlanItemAsync(week, CurrentPlanId);
        if (item is null)
        {
            return new { weekStart = week, message = "There is no dinner plan for this week yet." };
        }

        return new { plan = ReadPlan(item) };
    }

    /// <summary>
    /// Replaces one dinner in the current plan, right away and without review.
    /// </summary>
    /// <param name="date">The day of the dinner.</param>
    /// <param name="name">The new dish.</param>
    /// <param name="rationale">Why the dinner changed.</param>
    /// <returns>The new dinner.</returns>
    private async Task<object> ReplaceDinnerAsync(DateOnly date, string name, string rationale)
    {
        if (date < Today)
        {
            throw new ArgumentException($"{Weeks.Format(date)} is in the past. Only today's and later dinners can change.");
        }

        string week = Weeks.Format(Weeks.MondayOf(date));
        PlannerOutput plan = await GetCurrentPlanAsync(week);
        int index = plan.Meals.FindIndex(meal => Weeks.DateOf(week, meal.Day) == Weeks.Format(date));
        if (index < 0)
        {
            throw new ArgumentException($"The plan for the week of {week} has no dinner on {Weeks.Format(date)}.");
        }

        Meal meal = plan.Meals[index] with { Name = name, Rationale = rationale, Ingredients = [] };
        plan.Meals[index] = meal;
        await SaveCurrentPlanAsync(week, plan);

        return new { replaced = true, meal };
    }

    /// <summary>
    /// Starts a planning run that reworks the week's plan into an alternative. The current plan is untouched.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="changeRequest">What the family wants changed.</param>
    /// <returns>The new alternative's id.</returns>
    private async Task<object> RequestAlternativeAsync(string week, string changeRequest)
    {
        _ = await GetCurrentPlanAsync(week);

        // Each alternative is a full planning run and an email, so a week gets only a few. Failed ones don't count.
        QueryResponse existing = await _dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = _plansTable,
            KeyConditionExpression = "weekStart = :week AND begins_with(planId, :alt)",
            FilterExpression = "#status <> :failed",
            ExpressionAttributeNames = new() { ["#status"] = "status" },
            ExpressionAttributeValues = new() { [":week"] = new() { S = week }, [":alt"] = new() { S = "alt-" }, [":failed"] = new() { S = "failed" } },
            Select = Select.COUNT,
        });
        if (existing.Count >= MaxAlternativesPerWeek)
        {
            throw new ArgumentException($"The week of {week} already has {MaxAlternativesPerWeek} alternatives. Adopt one, or swap single dinners instead.");
        }

        string alternativeId = $"alt-{Guid.NewGuid():N}"[..12];
        await _dynamoDb.PutItemAsync(_plansTable, new()
        {
            ["weekStart"] = new() { S = week },
            ["planId"] = new() { S = alternativeId },
            ["status"] = new() { S = "generating" },
            ["changeRequest"] = new() { S = changeRequest },
            ["requestedAt"] = new() { S = DateTime.UtcNow.ToString("O") },
        });

        // Its own execution name, so this run never collides with the weekly run or another alternative.
        var planning = new PlanningEvent(week, alternativeId, changeRequest);
        try
        {
            await _lambda.InvokeAsync(new InvokeRequest
            {
                FunctionName = _orchestrator,
                InvocationType = InvocationType.Event,
                DurableExecutionName = planning.ExecutionName(),
                Payload = JsonSerializer.Serialize(planning, Json),
            });
        }
        catch
        {
            // No run will fill this alternative, so don't let it count toward the weekly limit.
            await _dynamoDb.DeleteItemAsync(_plansTable, new() { ["weekStart"] = new() { S = week }, ["planId"] = new() { S = alternativeId } });
            throw;
        }

        return new { alternativeId, status = "generating", message = "The Planner and Critic are working on it. The family gets an email when it's ready." };
    }

    /// <summary>
    /// Lists a week's alternatives.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <returns>Each alternative's id, status, change request and, once ready, its dinners.</returns>
    private async Task<object> ListAlternativesAsync(string week)
    {
        QueryResponse response = await _dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = _plansTable,
            KeyConditionExpression = "weekStart = :week AND begins_with(planId, :alt)",
            ExpressionAttributeValues = new() { [":week"] = new() { S = week }, [":alt"] = new() { S = "alt-" } },
        });

        var alternatives = (response.Items ?? [])
            .OrderBy(item => item["requestedAt"].S, StringComparer.Ordinal)
            .Select(item => new
            {
                alternativeId = item["planId"].S,
                status = item["status"].S,
                changeRequest = item["changeRequest"].S,
                dinners = item.ContainsKey("plan") ? ReadPlan(item).Meals.Select(m => $"{m.Day} {Weeks.DateOf(week, m.Day)}: {m.Name}") : null,
            })
            .ToList();

        return new { weekStart = week, alternatives };
    }

    /// <summary>
    /// Copies an alternative's dinners into the current plan: all of them, or only the given days.
    /// Past days are never changed.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="alternativeId">The alternative to adopt.</param>
    /// <param name="days">The dates to adopt, or null for every remaining day.</param>
    /// <returns>The adopted dinners.</returns>
    private async Task<object> AdoptAlternativeAsync(string week, string alternativeId, List<string>? days)
    {
        Dictionary<string, AttributeValue>? item = await GetPlanItemAsync(week, alternativeId);
        if (item is null || !alternativeId.StartsWith("alt-", StringComparison.Ordinal))
        {
            throw new ArgumentException($"There is no alternative '{alternativeId}' for the week of {week}.");
        }

        if (item["status"].S != "ready")
        {
            throw new ArgumentException(item["status"].S == "failed"
                ? $"Planning alternative '{alternativeId}' failed. Request a new one."
                : $"Alternative '{alternativeId}' is still being planned.");
        }

        PlannerOutput alternative = ReadPlan(item);
        PlannerOutput plan = await GetCurrentPlanAsync(week);
        string today = Weeks.Format(Today);

        List<Meal> adopted = [];
        foreach (Meal meal in alternative.Meals.Where(m => Weeks.DateOf(week, m.Day) is { } date
            && string.CompareOrdinal(date, today) >= 0 && (days is null || days.Contains(date))))
        {
            int index = plan.Meals.FindIndex(current => Weeks.DateOf(week, current.Day) == Weeks.DateOf(week, meal.Day));
            if (index >= 0)
            {
                plan.Meals[index] = meal;
                adopted.Add(meal);
            }
        }

        if (adopted.Count == 0)
        {
            throw new ArgumentException("None of those days can be adopted. Only today's and later dinners can change.");
        }

        await SaveCurrentPlanAsync(week, plan);
        return new { adopted = adopted.Select(m => $"{m.Day} {Weeks.DateOf(week, m.Day)}: {m.Name}") };
    }

    /// <summary>
    /// Reads the current plan, failing with a message for the model when there is none.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <returns>The plan.</returns>
    private async Task<PlannerOutput> GetCurrentPlanAsync(string week)
    {
        Dictionary<string, AttributeValue> item = await GetPlanItemAsync(week, CurrentPlanId)
            ?? throw new ArgumentException($"There is no dinner plan for the week of {week} yet.");
        return ReadPlan(item);
    }

    /// <summary>
    /// Saves the current plan.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="plan">The plan.</param>
    /// <returns>A task that completes when the plan is saved.</returns>
    private async Task SaveCurrentPlanAsync(string week, PlannerOutput plan)
    {
        await _dynamoDb.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = _plansTable,
            Key = new() { ["weekStart"] = new() { S = week }, ["planId"] = new() { S = CurrentPlanId } },
            UpdateExpression = "SET #plan = :plan, updatedAt = :now",
            ExpressionAttributeNames = new() { ["#plan"] = "plan" },
            ExpressionAttributeValues = new()
            {
                [":plan"] = new() { M = Document.FromJson(JsonSerializer.Serialize(plan, Json)).ToAttributeMap() },
                [":now"] = new() { S = DateTime.UtcNow.ToString("O") },
            },
        });
    }

    /// <summary>
    /// Reads a plan item.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="planId">"current" or an alternative id.</param>
    /// <returns>The item, or null when there is none.</returns>
    private async Task<Dictionary<string, AttributeValue>?> GetPlanItemAsync(string week, string planId)
    {
        GetItemResponse response = await _dynamoDb.GetItemAsync(
            _plansTable, new() { ["weekStart"] = new() { S = week }, ["planId"] = new() { S = planId } });
        return response.Item is { Count: > 0 } item ? item : null;
    }

    /// <summary>
    /// Reads the plan stored as a map on an item.
    /// </summary>
    /// <param name="item">The plan item.</param>
    /// <returns>The plan.</returns>
    private static PlannerOutput ReadPlan(Dictionary<string, AttributeValue> item)
    {
        return JsonSerializer.Deserialize<PlannerOutput>(Document.FromAttributeMap(item["plan"].M).ToJson(), Json)!;
    }
}
