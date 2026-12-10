// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.BedrockAgentCore;
using DinnerPlanner.Bff;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAWSLambdaHosting(LambdaEventSource.RestApi, options =>
{
    // Applies to every response from this function, so every API Gateway integration on it must use
    // the STREAM transfer mode. A BUFFERED integration returns an empty body.
    options.EnableResponseStreaming = true;
});
builder.Services.AddAWSService<IAmazonBedrockAgentCore>();

var app = builder.Build();

// API Gateway and CloudFront serve the BFF under /api.
app.UsePathBase("/api");
app.MapPost("/chat", ChatEndpoint.HandleAsync);

app.Run();
