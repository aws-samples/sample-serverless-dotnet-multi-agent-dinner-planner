// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.BedrockAgentCore;
using Amazon.BedrockAgentCore.Model;

namespace DinnerPlanner.Agents.Planner;

/// <summary>
/// Reads the family's preferences that AgentCore Memory extracted from Concierge chats.
/// </summary>
/// <param name="agentCore">The AgentCore data plane client.</param>
/// <param name="logger">Logs a failed read.</param>
internal sealed class LearnedPreferences(IAmazonBedrockAgentCore agentCore, ILogger<LearnedPreferences> logger)
{
    /// <summary>
    /// The namespace root the preference strategy writes to. Must match the strategy in the CDK stack.
    /// </summary>
    public const string NamespacePath = "/preferences/";

    private readonly string? _memoryId = Environment.GetEnvironmentVariable("MEMORY_ID");

    /// <summary>
    /// Gets the learned preferences. Planning goes ahead without them if the read fails.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The preferences as short statements.</returns>
    public async Task<IReadOnlyList<string>> GetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_memoryId))
        {
            return [];
        }

        try
        {
            // Each chat session is its own memory actor, so read across all of them.
            RetrieveMemoryRecordsResponse response = await agentCore.RetrieveMemoryRecordsAsync(new RetrieveMemoryRecordsRequest
            {
                MemoryId = _memoryId,
                NamespacePath = NamespacePath,
                SearchCriteria = new SearchCriteria { SearchQuery = "the family's food and dinner preferences", TopK = 10 },
            }, cancellationToken);

            return [.. (response.MemoryRecordSummaries ?? []).Select(record => record.Content?.Text).OfType<string>()];
        }
        catch (AmazonBedrockAgentCoreException ex)
        {
            logger.LogWarning(ex, "Could not read learned preferences; planning without them.");
            return [];
        }
    }
}
