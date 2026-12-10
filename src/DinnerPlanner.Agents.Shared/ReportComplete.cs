// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.ComponentModel;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Microsoft.Extensions.AI;

namespace DinnerPlanner.Agents.Shared;

/// <summary>
/// The <c>report_complete</c> tool for one invocation, and a way to fail the callback when the agent never
/// reports.
/// </summary>
/// <param name="Tool">The tool the agent calls with its result.</param>
/// <param name="FailIfNotReportedAsync">Fails the callback with the given reason, unless the tool already reported.</param>
public sealed record ReportCompleteTool(AIFunction Tool, Func<string, Task> FailIfNotReportedAsync);

/// <summary>
/// Builds the <c>report_complete</c> tool that hands an agent's result back to the durable orchestrator.
/// </summary>
public static class ReportComplete
{
    /// <summary>
    /// Rejects missing and null fields, so a malformed result is sent back to the model to fix.
    /// </summary>
    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// Creates the tool for one invocation.
    /// </summary>
    /// <typeparam name="T">The result contract, such as PlannerOutput or CriticOutput.</typeparam>
    /// <param name="callbackId">The durable execution callback to complete. The model never sees it.</param>
    /// <param name="resultSchema">A description of the result JSON, shown to the model.</param>
    /// <param name="lambda">The Lambda client that sends the callback result.</param>
    /// <returns>The tool, and the fallback that fails the callback when the agent never reports.</returns>
    public static ReportCompleteTool Create<T>(string callbackId, string resultSchema, IAmazonLambda lambda)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callbackId);
        bool reported = false;

        async Task<object> ReportCompleteAsync(
            [Description("The result, matching the required structure.")] JsonElement result,
            CancellationToken cancellationToken)
        {
            if (reported)
            {
                return new { status = "already reported" };
            }

            T parsed;
            try
            {
                parsed = result.Deserialize<T>(StrictJson)
                    ?? throw new JsonException("The result is null.");
            }
            catch (JsonException ex)
            {
                // The agent framework returns this message to the model, which corrects the result and
                // calls the tool again.
                throw new InvalidOperationException(
                    $"report_complete: the result doesn't match the required structure ({ex.Message}). Fix it and call report_complete again.");
            }

            using var payload = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(parsed, JsonSerializerOptions.Web));
            await lambda.SendDurableExecutionCallbackSuccessAsync(
                new SendDurableExecutionCallbackSuccessRequest { CallbackId = callbackId, Result = payload },
                cancellationToken);
            reported = true;
            return new { status = "reported" };
        }

        // Without this, the orchestrator would wait for the full callback timeout when the agent fails.
        async Task FailIfNotReportedAsync(string reason)
        {
            if (reported)
            {
                return;
            }

            reported = true;
            await lambda.SendDurableExecutionCallbackFailureAsync(new SendDurableExecutionCallbackFailureRequest
            {
                CallbackId = callbackId,
                Error = new ErrorObject { ErrorType = "AgentFailed", ErrorMessage = reason },
            });
        }

        AIFunction tool = AIFunctionFactory.Create(ReportCompleteAsync, new AIFunctionFactoryOptions
        {
            Name = "report_complete",
            Description = "Hands your final result to the orchestrator. Call it once, when you're done. " +
                "The result MUST be a JSON object with exactly this structure:\n" + resultSchema,
        });

        return new ReportCompleteTool(tool, FailIfNotReportedAsync);
    }
}
