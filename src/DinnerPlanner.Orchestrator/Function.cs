// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.BedrockAgentCore;
using Amazon.DynamoDBv2;
using Amazon.Lambda.Core;
using Amazon.Lambda.DurableExecution;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.SimpleNotificationService;
using DinnerPlanner.Domain;
using Microsoft.Extensions.Logging;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace DinnerPlanner.Orchestrator;

/// <summary>
/// The planning orchestrator, a Lambda durable function. It runs the Planner-Critic loop, saves the plan
/// and emails it, for the weekly plan or for an alternative the family asked for.
/// </summary>
public sealed class Function
{
    /// <summary>
    /// The most review rounds before the run settles for the latest revision.
    /// </summary>
    private const int MaxCriticRounds = 3;

    /// <summary>
    /// The lowest Critic score the orchestrator accepts.
    /// </summary>
    private const int MinAcceptableScore = 75;

    /// <summary>
    /// How long one agent may work before its callback times out.
    /// </summary>
    private static readonly TimeSpan AgentTimeout = AgentRequest.CallbackTimeout;

    private readonly IAmazonBedrockAgentCore _agentCore = new AmazonBedrockAgentCoreClient();
    private readonly PlanStore _plans = new(new AmazonDynamoDBClient());
    private readonly PlanEmail _email = new(new AmazonSimpleNotificationServiceClient());
    private readonly string _plannerArn = Environment.GetEnvironmentVariable("PLANNER_AGENT_ARN")!;
    private readonly string _criticArn = Environment.GetEnvironmentVariable("CRITIC_AGENT_ARN")!;

    /// <summary>
    /// The Lambda entry point.
    /// </summary>
    /// <param name="input">The durable execution envelope.</param>
    /// <param name="context">The Lambda context.</param>
    /// <returns>The envelope with the result, or the state to suspend with.</returns>
    public Task<DurableExecutionInvocationOutput> Handler(DurableExecutionInvocationInput input, ILambdaContext context)
    {
        return DurableFunction.WrapAsync<PlanningEvent, PlanningResult>(RunOrMarkFailedAsync, input, context);
    }

    /// <summary>
    /// Runs the workflow. When an alternative fails, marks it failed so it doesn't stay "generating".
    /// </summary>
    /// <param name="input">The week to plan, and the alternative to produce, if any.</param>
    /// <param name="context">The durable context.</param>
    /// <returns>What was planned.</returns>
    private async Task<PlanningResult> RunOrMarkFailedAsync(PlanningEvent input, IDurableContext context)
    {
        try
        {
            return await RunAsync(input, context);
        }
        catch (DurableExecutionException) when (input.AlternativeId is { } alternativeId)
        {
            await context.StepAsync(
                async (_, _) =>
                {
                    await _plans.MarkFailedAsync(input.Week, alternativeId);
                    return true;
                },
                name: "mark-failed");
            throw;
        }
    }

    /// <summary>
    /// The durable workflow. Replay runs it from the top, so anything non-deterministic happens inside
    /// a step or a callback, whose results are checkpointed.
    /// </summary>
    /// <param name="input">The week to plan, and the alternative to produce, if any.</param>
    /// <param name="context">The durable context.</param>
    /// <returns>What was planned.</returns>
    public async Task<PlanningResult> RunAsync(PlanningEvent input, IDurableContext context)
    {
        string week = input.Week;

        // An alternative starts from the current plan and the family's change request.
        AlternativeRequest? alternative = input.AlternativeId is null
            ? null
            : await context.StepAsync(
                async (_, _) => new AlternativeRequest(input.ChangeRequest!, await _plans.GetCurrentAsync(week)),
                name: "read-base-plan");

        // The Planner drafts the first plan
        var plan = await CallAgentAsync<PlannerOutput>("planner", _plannerArn, new PlanRequest(week));

        // The Critic reviews it, and the Planner revises, for up to MaxCriticRounds rounds
        for (var round = 1; round <= MaxCriticRounds; round++)
        {
            var critique = await CallAgentAsync<CriticOutput>($"critic-round-{round}", _criticArn, new ReviewRequest(week, plan));
            context.Logger.LogInformation("Critic round {Round}: score {Score}", round, critique.Score);
            if (critique.Score >= MinAcceptableScore)
            {
                break;
            }

            plan = await CallAgentAsync<PlannerOutput>($"planner-revise-after-critic-{round}", _plannerArn, new PlanRequest(week, critique));
        }

        await context.StepAsync(
            async (_, _) =>
            {
                await _plans.SaveAsync(week, input.AlternativeId, plan);
                return true;
            },
            name: "save-plan");

        await context.StepAsync(
            async (_, _) =>
            {
                await _email.SendAsync(week, plan, alternative?.ChangeRequest);
                return true;
            },
            name: "send-email");

        return new PlanningResult(week, input.AlternativeId, plan.Meals.Count);

        // Each agent call is a durable callback: start the agent, suspend, and resume on its result
        Task<T> CallAgentAsync<T>(string name, string agentArn, AgentRequest request) =>
            context.WaitForCallbackAsync<T>(
                submitter: async (callbackId, _, ct) =>
                {
                    request.CallbackId = callbackId;
                    request.Alternative = alternative;
                    using var response = await _agentCore.InvokeAgentRuntimeAsync(new()
                    {
                        AgentRuntimeArn = agentArn,
                        ContentType = "application/json",
                        Payload = request.ToJson(),
                    }, ct);
                },
                name: name,
                config: new WaitForCallbackConfig { Timeout = AgentTimeout });
    }
}

/// <summary>
/// The result of a planning run.
/// </summary>
/// <param name="Week">The Monday of the planned week.</param>
/// <param name="AlternativeId">The alternative produced, or null for the weekly plan.</param>
/// <param name="Dinners">The number of planned dinners.</param>
public sealed record PlanningResult(string Week, string? AlternativeId, int Dinners);
