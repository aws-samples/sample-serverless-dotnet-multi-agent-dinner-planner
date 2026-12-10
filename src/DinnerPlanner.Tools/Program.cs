// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.DynamoDBv2;
using Amazon.Lambda;
using Amazon.Lambda.RuntimeSupport;
using DinnerPlanner.Tools;

var tools = new ToolHandler(new AmazonDynamoDBClient(), new AmazonLambdaClient());

await LambdaBootstrapBuilder
    .Create(tools.HandleAsync)
    .Build()
    .RunAsync();
