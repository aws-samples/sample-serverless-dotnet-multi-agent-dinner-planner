// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DocumentModel;
using Amazon.DynamoDBv2.Model;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Orchestrator;

/// <summary>
/// Reads and writes plans. The current plan has the plan id "current"; alternatives have their own ids.
/// </summary>
/// <param name="dynamoDb">The DynamoDB client.</param>
internal sealed class PlanStore(IAmazonDynamoDB dynamoDb)
{
    private readonly string _table = Environment.GetEnvironmentVariable("PLANS_TABLE_NAME")!;

    /// <summary>
    /// Reads the current plan for a week.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <returns>The plan.</returns>
    public async Task<PlannerOutput> GetCurrentAsync(string week)
    {
        GetItemResponse response = await dynamoDb.GetItemAsync(_table, Key(week, "current"));
        if (response.Item is null || !response.Item.TryGetValue("plan", out AttributeValue? plan))
        {
            throw new InvalidOperationException($"There is no current plan for the week of {week}.");
        }

        return JsonSerializer.Deserialize<PlannerOutput>(Document.FromAttributeMap(plan.M).ToJson(), JsonSerializerOptions.Web)!;
    }

    /// <summary>
    /// Saves a plan as the week's current plan, or into the alternative it was planned for.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="alternativeId">The alternative, or null for the current plan.</param>
    /// <param name="plan">The plan.</param>
    /// <returns>A task that completes when the plan is saved.</returns>
    public async Task SaveAsync(string week, string? alternativeId, PlannerOutput plan)
    {
        await dynamoDb.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = _table,
            Key = Key(week, alternativeId ?? "current"),
            UpdateExpression = "SET #plan = :plan, #status = :ready, updatedAt = :now",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#plan"] = "plan", ["#status"] = "status" },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":plan"] = new() { M = Document.FromJson(JsonSerializer.Serialize(plan, JsonSerializerOptions.Web)).ToAttributeMap() },
                [":ready"] = new() { S = "ready" },
                [":now"] = new() { S = DateTime.UtcNow.ToString("O") },
            },
        });
    }

    /// <summary>
    /// Marks an alternative as failed, so the family can see it and ask again.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="alternativeId">The alternative.</param>
    /// <returns>A task that completes when the alternative is marked.</returns>
    public async Task MarkFailedAsync(string week, string alternativeId)
    {
        await dynamoDb.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = _table,
            Key = Key(week, alternativeId),
            UpdateExpression = "SET #status = :failed, updatedAt = :now",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#status"] = "status" },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":failed"] = new() { S = "failed" },
                [":now"] = new() { S = DateTime.UtcNow.ToString("O") },
            },
        });
    }

    /// <summary>
    /// Builds a plans table key.
    /// </summary>
    /// <param name="week">The Monday of the week.</param>
    /// <param name="planId">"current" or an alternative id.</param>
    /// <returns>The key.</returns>
    private static Dictionary<string, AttributeValue> Key(string week, string planId)
    {
        return new Dictionary<string, AttributeValue>
        {
            ["weekStart"] = new() { S = week },
            ["planId"] = new() { S = planId },
        };
    }
}
