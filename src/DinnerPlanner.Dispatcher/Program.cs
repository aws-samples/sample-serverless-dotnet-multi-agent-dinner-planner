// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Core;
using Amazon.Lambda.Model;
using Amazon.Lambda.RuntimeSupport;
using Amazon.Lambda.Serialization.SystemTextJson;
using DinnerPlanner.Domain;

// Starts the weekly planning run. EventBridge Scheduler delivers at least once, so every run for a week
// gets the same durable execution name: a repeated trigger rejoins that run instead of starting another.
var lambda = new AmazonLambdaClient();
string orchestrator = System.Environment.GetEnvironmentVariable("ORCHESTRATOR_FUNCTION")!;

async Task<object> HandleAsync(DispatchEvent? input, ILambdaContext context)
{
    // The clock is read here rather than in the durable function, which must replay deterministically.
    DateOnly weekStart = Weeks.TryParse(input?.WeekStart, out DateOnly requested)
        ? Weeks.MondayOf(requested)
        : Weeks.NextMonday(DateOnly.FromDateTime(DateTime.UtcNow));
    string week = Weeks.Format(weekStart);
    var planning = new PlanningEvent(week);

    // A failed run keeps its name for the retention period, so a retry needs a new one.
    string executionName = input?.Attempt is > 1 ? $"{planning.ExecutionName()}-r{input.Attempt}" : planning.ExecutionName();

    await lambda.InvokeAsync(new InvokeRequest
    {
        // Durable functions are invoked through a qualified ARN: the alias.
        FunctionName = orchestrator,
        InvocationType = InvocationType.Event,
        DurableExecutionName = executionName,
        Payload = JsonSerializer.Serialize(planning, JsonSerializerOptions.Web),
    });

    context.Logger.LogInformation("Dispatched planning run {ExecutionName} for the week of {Week}.", executionName, week);
    return new { weekStart = week, executionName };
}

await LambdaBootstrapBuilder
    .Create<DispatchEvent?, object>(HandleAsync, new DefaultLambdaJsonSerializer())
    .Build()
    .RunAsync();

/// <summary>
/// The dispatcher input. The weekly schedule sends an empty event.
/// </summary>
/// <param name="WeekStart">Any date in the week to plan, YYYY-MM-DD, or null for next week.</param>
/// <param name="Attempt">2 or higher to retry a week whose run failed, or null for the first attempt.</param>
internal sealed record DispatchEvent(string? WeekStart, int? Attempt = null);
