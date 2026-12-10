// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.Lambda;
using DinnerPlanner.Agents.Critic;
using DinnerPlanner.Agents.Shared;
using DinnerPlanner.Domain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// AgentCore Runtime polls /ping every few seconds; keep the request logs out of CloudWatch.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

builder.AddAgentCore(options => options.ModelId = builder.Configuration["MODEL_ID"]);
builder.Services.AddSingleton<GatewayTools>();
builder.Services.AddSingleton<BackgroundTaskRegistry>();
builder.Services.AddAWSService<IAmazonLambda>();

var app = builder.Build();

app.MapAgentCore<ReviewRequest>(
    handler: (ReviewRequest request, IChatClient chatClient, GatewayTools gateway, BackgroundTaskRegistry registry, IAmazonLambda lambda) =>
    {
        ReportCompleteTool reportComplete = ReportComplete.Create<CriticOutput>(request.CallbackId!, Prompts.OutputSchema, lambda);

        // Acknowledge now and review in the background; the review goes back through report_complete.
        return registry.StartAndAcknowledge(async cancellationToken =>
        {
            IReadOnlyList<AITool> tools = await gateway.GetToolsAsync(Prompts.Tools, cancellationToken);

            var agent = new ChatClientAgent(chatClient, new ChatClientAgentOptions
            {
                Name = "critic",
                ChatOptions = new ChatOptions
                {
                    Instructions = Prompts.System,
                    MaxOutputTokens = 4096,
                    Tools = [.. tools, reportComplete.Tool],
                },
            });

            await agent.RunAsync(Prompts.User(request), cancellationToken: cancellationToken);
        }, reportComplete.FailIfNotReportedAsync, AgentRequest.RunTimeLimit);
    },
    pingHandler: (BackgroundTaskRegistry registry) => registry.CreatePingStatusAsync());

app.Run();
