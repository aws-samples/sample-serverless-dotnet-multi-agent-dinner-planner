// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.BedrockAgentCore;
using Amazon.Lambda;
using DinnerPlanner.Agents.Planner;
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
builder.Services.AddSingleton<LearnedPreferences>();
builder.Services.AddAWSService<IAmazonLambda>();
builder.Services.AddAWSService<IAmazonBedrockAgentCore>();

var app = builder.Build();

app.MapAgentCore<PlanRequest>(
    handler: (PlanRequest request, IChatClient chatClient, GatewayTools gateway, LearnedPreferences preferences, BackgroundTaskRegistry registry, IAmazonLambda lambda) =>
    {
        ReportCompleteTool reportComplete = ReportComplete.Create<PlannerOutput>(request.CallbackId!, Prompts.OutputSchema, lambda);

        // Acknowledge now and plan in the background; the plan goes back through report_complete.
        return registry.StartAndAcknowledge(async cancellationToken =>
        {
            IReadOnlyList<AITool> tools = await gateway.GetToolsAsync(Prompts.Tools, cancellationToken);
            IReadOnlyList<string> learned = await preferences.GetAsync(cancellationToken);

            var agent = new ChatClientAgent(chatClient, new ChatClientAgentOptions
            {
                Name = "planner",
                ChatOptions = new ChatOptions
                {
                    Instructions = Prompts.System,
                    MaxOutputTokens = 8192,
                    Tools = [.. tools, reportComplete.Tool],
                },
            });

            await agent.RunAsync(Prompts.User(request, learned), cancellationToken: cancellationToken);
        }, reportComplete.FailIfNotReportedAsync, AgentRequest.RunTimeLimit);
    },
    pingHandler: (BackgroundTaskRegistry registry) => registry.CreatePingStatusAsync());

app.Run();
