// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.BedrockAgentCore;
using Amazon.BedrockAgentCore.Model;

namespace DinnerPlanner.Bff;

/// <summary>
/// Relays a chat message to the Concierge on AgentCore Runtime and streams its reply to the browser.
/// </summary>
internal static class ChatEndpoint
{
    private const int MaxMessageLength = 2000;

    private static readonly string ConciergeArn = Environment.GetEnvironmentVariable("CONCIERGE_AGENT_ARN")
        ?? throw new InvalidOperationException("CONCIERGE_AGENT_ARN is not set.");

    /// <summary>
    /// Handles POST /api/chat.
    /// </summary>
    /// <param name="http">The request context.</param>
    /// <param name="agentCore">The AgentCore data plane client.</param>
    /// <param name="loggerFactory">Creates the logger.</param>
    /// <param name="cancellationToken">Cancels the relay when the browser disconnects.</param>
    /// <returns>A task that completes when the reply has been relayed.</returns>
    public static async Task HandleAsync(
        HttpContext http,
        IAmazonBedrockAgentCore agentCore,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ILogger logger = loggerFactory.CreateLogger("Chat");

        // Validate before writing anything, so a bad request gets a clean 400 rather than a broken stream.
        ChatRequest? request = null;
        try
        {
            request = await JsonSerializer.DeserializeAsync<ChatRequest>(http.Request.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > MaxMessageLength)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync($"A message of 1 to {MaxMessageLength} characters is required.", cancellationToken);
            return;
        }

        // The API Gateway authorizer has verified the caller's Cognito token and passes on its claims.
        string user = http.User.FindFirst("sub")?.Value
            ?? throw new InvalidOperationException("The request has no Cognito sub claim.");

        // API Gateway applies its 29-second timeout until the first byte arrives, and the first token
        // can take longer. Flushing an SSE comment now starts the stream before the agent is invoked.
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        await http.Response.WriteAsync(": connected\n\n", cancellationToken);
        await http.Response.Body.FlushAsync(cancellationToken);

        try
        {
            using InvokeAgentRuntimeResponse response = await agentCore.InvokeAgentRuntimeAsync(new InvokeAgentRuntimeRequest
            {
                AgentRuntimeArn = ConciergeArn,
                RuntimeSessionId = SessionId(user, request.SessionToken),
                ContentType = "application/json",
                Accept = "text/event-stream",
                Payload = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { message = request.Message }, JsonSerializerOptions.Web)),
            }, cancellationToken);

            byte[] buffer = new byte[8192];
            int read;
            while ((read = await response.Response.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await http.Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (AmazonBedrockAgentCoreException ex)
        {
            // The headers are already sent, so the failure goes out as an SSE error frame.
            logger.LogError(ex, "Invoking the Concierge failed.");
            await http.Response.WriteAsync("event: error\ndata: {\"message\":\"The Concierge couldn't be reached.\"}\n\n", cancellationToken);
        }
    }

    /// <summary>
    /// Builds the AgentCore session id from the signed-in user and the browser's per-window token, so each
    /// chat window is its own conversation, and only the user who started it can continue it.
    /// </summary>
    /// <param name="user">The user's Cognito sub.</param>
    /// <param name="sessionToken">The browser's token.</param>
    /// <returns>The session id, 69 characters; AgentCore session ids are 33 to 256.</returns>
    private static string SessionId(string user, string? sessionToken)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{user}:{sessionToken}"));
        return $"chat-{Convert.ToHexStringLower(hash)}";
    }
}

/// <summary>
/// A chat message from the browser.
/// </summary>
/// <param name="Message">The family's message.</param>
/// <param name="SessionToken">A token that identifies the chat window.</param>
internal sealed record ChatRequest(string? Message, string? SessionToken);
