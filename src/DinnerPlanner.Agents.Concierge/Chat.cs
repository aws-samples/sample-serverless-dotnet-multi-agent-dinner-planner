// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Runtime.CompilerServices;
using AWS.AgentCore.Hosting;
using DinnerPlanner.Agents.Shared;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace DinnerPlanner.Agents.Concierge;

/// <summary>
/// A chat message from the BFF.
/// </summary>
/// <param name="Message">The family's message.</param>
internal sealed record ChatRequest(string? Message);

/// <summary>
/// Runs one Concierge chat turn.
/// </summary>
internal static class Chat
{
    /// <summary>
    /// Streams the Concierge's reply to a message, token by token.
    /// </summary>
    /// <param name="request">The message.</param>
    /// <param name="agent">The Concierge agent, with conversation memory attached.</param>
    /// <param name="context">The runtime context, which carries the chat session id.</param>
    /// <param name="gateway">The gateway tools.</param>
    /// <param name="cancellationToken">Cancels the turn.</param>
    /// <returns>The reply text as it's generated.</returns>
    public static async IAsyncEnumerable<string> StreamAsync(
        ChatRequest request,
        AIAgent agent,
        AgentCoreRuntimeContext context,
        GatewayTools gateway,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Required: the memory provider reads the session id from this ambient context, and the value
        // set by MapAgentCore doesn't flow into this iterator. Without it every turn starts blank.
        AgentCoreRuntimeContextProvider.CurrentContext = context;

        if (string.IsNullOrWhiteSpace(request.Message))
        {
            throw new ArgumentException("The request needs a message.");
        }

        IReadOnlyList<AITool> tools = await gateway.GetToolsAsync(Prompts.Tools, cancellationToken);

        // Run-level instructions are added to the system prompt, not replacing it, and aren't stored in memory.
        var options = new ChatClientAgentRunOptions(new ChatOptions
        {
            Instructions = Prompts.Today(DateOnly.FromDateTime(DateTime.UtcNow)),
            MaxOutputTokens = 2048,
            Tools = [.. tools],
        });

        AgentSession session = await agent.CreateSessionAsync(cancellationToken: cancellationToken);

        // The model often writes a line before calling a tool ("Let me check the plan.") and continues after
        // the result. A paragraph break keeps the two from running together.
        bool wroteText = false;
        bool breakBeforeNextText = false;
        await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(request.Message, session, options, cancellationToken))
        {
            if (wroteText && update.Contents.Any(content => content is FunctionCallContent))
            {
                breakBeforeNextText = true;
            }

            if (!string.IsNullOrEmpty(update.Text))
            {
                if (breakBeforeNextText)
                {
                    yield return "\n\n";
                    breakBeforeNextText = false;
                }

                yield return update.Text;
                wroteText = true;
            }
        }
    }
}
