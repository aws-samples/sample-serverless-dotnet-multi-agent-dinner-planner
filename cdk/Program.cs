// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.CDK;
using DinnerPlanner.Cdk;

var app = new App();

new DinnerPlannerStack(app, "DinnerPlannerStack", new StackProps
{
    Env = new Amazon.CDK.Environment
    {
        Account = System.Environment.GetEnvironmentVariable("CDK_DEFAULT_ACCOUNT"),
        Region = System.Environment.GetEnvironmentVariable("CDK_DEFAULT_REGION"),
    },
    Description = "Serverless .NET multi-agent dinner planner on Amazon Bedrock AgentCore",
});

app.Synth();
