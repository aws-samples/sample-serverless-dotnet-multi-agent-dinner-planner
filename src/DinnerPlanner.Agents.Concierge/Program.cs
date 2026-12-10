// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using AWS.AgentCore.Hosting;
using DinnerPlanner.Agents.Concierge;
using DinnerPlanner.Agents.Shared;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// AgentCore Runtime polls /ping every few seconds; keep the request logs out of CloudWatch.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

// The CDK stack sets AWS_AGENTCORE_MEMORY_ID on this runtime. AddAgentCore reads it and attaches AgentCore Memory
// to the agent it builds from AgentOptions, which keeps the conversation history per runtime session.
builder.AddAgentCore(options =>
{
    options.ModelId = builder.Configuration["MODEL_ID"];
    options.AgentOptions = new ChatClientAgentOptions
    {
        Name = "concierge",
        ChatOptions = new ChatOptions { Instructions = Prompts.System, MaxOutputTokens = 2048 },
    };
});
builder.Services.AddSingleton<GatewayTools>();

var app = builder.Build();

// Returning IAsyncEnumerable<string> makes the runtime stream the reply as server-sent events.
app.MapAgentCore<ChatRequest>(
    (ChatRequest request, AIAgent agent, AgentCoreRuntimeContext context, GatewayTools gateway, CancellationToken cancellationToken) =>
        Chat.StreamAsync(request, agent, context, gateway, cancellationToken));

app.Run();
