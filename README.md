# Building a serverless multi-agent application with .NET on AWS

A family dinner planner, built in C# on .NET 10 from the agents to the browser. Each week a Planner and a
Critic agent prepare a 7-day dinner plan around the week's grocery offers and the children's school lunch
menu, and email it to the family. When the week changes, the family chats with a Concierge agent that
answers questions, keeps notes, swaps a dinner, or asks for an alternative plan.

The sample brings together four .NET on AWS releases:

| Release | Where it's used |
|---|---|
| [Amazon Bedrock AgentCore support for .NET](https://aws.amazon.com/blogs/developer/building-and-deploying-net-ai-agents-with-amazon-bedrock-agentcore/) (`AWS.AgentCore.Hosting`) | The Planner, Critic and Concierge agents |
| [AWS Durable Execution SDK for .NET](https://aws.amazon.com/blogs/developer/aws-durable-execution-sdk-for-net-now-generally-available/) (`Amazon.Lambda.DurableExecution`) | The planning orchestrator, which runs the Planner-Critic loop |
| [Response streaming for .NET on AWS Lambda](https://aws.amazon.com/blogs/developer/announcing-response-streaming-for-net-on-aws-lambda/) | The backend-for-frontend (BFF), which streams the Concierge's replies to the browser |
| [Standalone SigV4 signer in the AWS SDK for .NET](https://aws.amazon.com/blogs/developer/introducing-a-standalone-sigv4-signer-for-the-aws-sdk-for-net/) | The agents' signed MCP calls to Amazon Bedrock AgentCore Gateway |

The household, its grocery offers and its school menu are fictional sample data.

## Architecture

```mermaid
flowchart LR
    subgraph Plan["Weekly plan"]
        S[Amazon EventBridge Scheduler] --> I[Ingestion function]
        S --> D[Dispatcher function]
        D --> O[Planning orchestrator<br/>Lambda durable function]
        O <--> P[Planner agent]
        O <--> C[Critic agent]
        O --> N[Amazon SNS email]
    end
    subgraph Adapt["Chat"]
        B[Blazor WebAssembly app] --> CF[Amazon CloudFront]
        CF --> S3[Amazon S3]
        CF --> AG[Amazon API Gateway] --> BFF[BFF on Lambda] --> K[Concierge agent]
    end
    P & C & K --> GW[AgentCore Gateway] --> T[Agent tools function]
    I & T & O --> DB[(Amazon DynamoDB)]
    K <--> M[AgentCore Memory]
    P --> M
```

- **Weekly plan.** Every Monday, EventBridge Scheduler triggers the ingestion function, which stores next
  week's offers and school menu in DynamoDB, and later the dispatcher function. The dispatcher starts the
  planning orchestrator with an execution name unique to the week, so a repeated trigger rejoins the same run.
  The orchestrator calls the Planner, has the Critic score the plan, and sends it back for revision until the
  score reaches 75, for up to 3 rounds. It then saves the plan and emails it.
- **Chat.** CloudFront serves the Blazor app from S3 and routes `/api/*` through API Gateway to the BFF, an
  ASP.NET Core app on Lambda. The BFF invokes the Concierge on AgentCore Runtime and streams its reply back.
- **Agents and tools.** The agents run on AgentCore Runtime and reach their tools over MCP through AgentCore
  Gateway, which invokes the agent tools function. AgentCore Memory holds the Concierge's conversations and
  extracts the family's preferences from them, which the Planner reads.

| Folder | What's in it |
|---|---|
| [`src/DinnerPlanner.Agents.Planner`](src/DinnerPlanner.Agents.Planner), [`.Critic`](src/DinnerPlanner.Agents.Critic), [`.Concierge`](src/DinnerPlanner.Agents.Concierge) | The three agents, ASP.NET Core projects on the [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) |
| [`src/DinnerPlanner.Agents.Shared`](src/DinnerPlanner.Agents.Shared) | The signed MCP client, the `report_complete` tool and the background task registry |
| [`src/DinnerPlanner.Orchestrator`](src/DinnerPlanner.Orchestrator) | The planning orchestrator |
| [`src/DinnerPlanner.Dispatcher`](src/DinnerPlanner.Dispatcher), [`src/DinnerPlanner.Ingestion`](src/DinnerPlanner.Ingestion) | The scheduled functions |
| [`src/DinnerPlanner.Tools`](src/DinnerPlanner.Tools) | The agent tools function |
| [`src/DinnerPlanner.Bff`](src/DinnerPlanner.Bff), [`src/DinnerPlanner.WebApp`](src/DinnerPlanner.WebApp) | The BFF and the Blazor web app |
| [`src/DinnerPlanner.Domain`](src/DinnerPlanner.Domain) | Shared types and the household profile |
| [`cdk`](cdk) | The AWS CDK app, in C# |

## Prerequisites

- An AWS account, and the [AWS CLI](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html)
  configured with credentials for it.
- A Region where Amazon Bedrock AgentCore is available.
- Access to the models in Amazon Bedrock: `anthropic.claude-sonnet-4-6` (Planner and Critic) and
  `anthropic.claude-opus-5` (Concierge) by default, or the models you choose instead (see
  [Configuration](#configuration)).
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and the Lambda tools:
  `dotnet tool install -g Amazon.Lambda.Tools`.
- [Node.js](https://nodejs.org/) 22 or later, which runs the AWS CDK CLI through `npx`.
- [Docker](https://docs.docker.com/get-docker/), which builds the agents' linux/arm64 images.
- [PowerShell 7.4](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) or later
  to run the deploy and cleanup scripts.

## Deploy

```powershell
./deploy.ps1 -Email you@example.com
```

The script bootstraps the AWS CDK in the account and Region if needed, deploys one stack, and then uploads the
published web app with its `config.json` to the web app bucket. The first deployment takes about 15 minutes. The email address gets two messages:

- An Amazon SNS subscription confirmation. Confirm it to receive the plans.
- An Amazon Cognito invitation with a temporary password. You set a new password at first sign-in.

## Try it

A fresh deployment has no offers, menus or plans until the first Monday. To try it right away, load this
week's and next week's data and plan next week, with the function names from the stack outputs:

```powershell
aws lambda invoke --function-name <IngestionFunctionName> --cli-binary-format raw-in-base64-out --payload (@{ weekStart = (Get-Date -Format yyyy-MM-dd) } | ConvertTo-Json -Compress) this-week.json
aws lambda invoke --function-name <IngestionFunctionName> --cli-binary-format raw-in-base64-out --payload '{}' ingestion.json
aws lambda invoke --function-name <DispatcherFunctionName> --cli-binary-format raw-in-base64-out --payload '{}' dispatcher.json
```

To plan another week, pass any date in it to both functions, for example `--payload '{"weekStart":"2026-11-09"}'`.
If a planning run fails, for example because of missing model access, the orchestrator function's durable
execution shows the error. A failed run keeps its name for 7 days, so after fixing the cause, retry the week
with an attempt number, for example `--payload '{"attempt":2}'`.

The plan arrives by email after a few minutes. Then open the `WebAppUrl` from the stack outputs, sign in, and
ask the Concierge, for example:

- "What's for dinner next week?"
- "Movie night on Saturday: what should we buy from this week's offers?"
- "We have guests for dinner next Saturday."
- "I'm away next Wednesday, can we have something quicker that day?"
- "Can you make an alternative plan for next week with more fish?"
- "Last Friday's tacos were a hit, 5 stars!"

Preferences you mention in chat are extracted by AgentCore Memory in the background, so they reach the
Planner after a few minutes.

## Configuration

Pass these to the deploy script as AWS CDK context, for example `./deploy.ps1 -Email you@example.com --context criticModelId=...`.

| Context key | Default | What it sets |
|---|---|---|
| `email` | (required, set by `-Email`) | The plan email recipient and the first user |
| `plannerModelId` | `global.anthropic.claude-sonnet-4-6` | The Planner's Amazon Bedrock inference profile |
| `criticModelId` | `global.anthropic.claude-sonnet-4-6` | The Critic's inference profile |
| `conciergeModelId` | `global.anthropic.claude-opus-5` | The Concierge's inference profile |

The default models use global cross-Region inference profiles, which can route requests to any supported
commercial Region. To keep requests within one geography, pass a geographic profile instead, for example
`--context plannerModelId=eu.anthropic.claude-sonnet-4-6`.

To use your own data, replace `SampleFeed` in [`Sources.cs`](src/DinnerPlanner.Ingestion/Sources.cs) with
implementations of `IOffersSource` and `ISchoolMenuSource`, and edit
[`profile.json`](src/DinnerPlanner.Domain/profile.json).

## Costs

You pay for the resources the stack uses while it's deployed. Most of the cost is model tokens: a planning run
makes several Planner and Critic calls, and each chat turn is a Concierge call. AgentCore Runtime is billed
for the time agents run, and AgentCore Memory for stored events and preference extraction. Lambda, DynamoDB
(on-demand), API Gateway, CloudFront, S3, SNS and EventBridge Scheduler cost little at this volume. See the
pricing pages for [Amazon Bedrock](https://aws.amazon.com/bedrock/pricing/) and
[Amazon Bedrock AgentCore](https://aws.amazon.com/bedrock/agentcore/pricing/), and delete the stack when you're
done.

## Clean up

```powershell
./cleanup.ps1
```

After asking for confirmation, this empties the web app bucket and deletes the stack, including its tables,
user pool and bucket.
The CloudWatch log groups the functions and agents created, and the AWS CDK bootstrap resources, stay in the
account.

## Security considerations

This is a sample, not a production deployment. Before you build on it:

- **Sign-in.** Users are created by an administrator; there is no self sign-up. Consider requiring
  multi-factor authentication, and Cognito threat protection.
- **Network edge.** The API is throttled, but there is no AWS WAF web ACL on CloudFront or API Gateway. Add
  one, with rate-based rules, for anything public. CloudFront uses its default certificate; use your own
  domain and certificate to enforce a TLS 1.2 minimum.
- **One household.** All signed-in users share the household's data, though each chat session belongs to the
  user who started it. Add per-household isolation before serving more than one family.
- **Allergies.** The sample doesn't handle food allergies. Don't rely on it, or on a model, to keep an
  allergen off the menu.
- **Agent output.** Treat model output as untrusted. The web app shows the Concierge's replies as plain
  text, and the tools validate every argument.
- **Logging and backups.** Access logs for API Gateway, CloudFront and S3 are off, and the DynamoDB tables
  have no point-in-time recovery. Turn them on if you need an audit trail or backups.

## Security

See [CONTRIBUTING](CONTRIBUTING.md#security-issue-notifications) for more information.

## License

This library is licensed under the MIT-0 License. See the [LICENSE](LICENSE) file.
