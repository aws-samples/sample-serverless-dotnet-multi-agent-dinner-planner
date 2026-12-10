// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.CDK;
using Amazon.CDK.AWS.BedrockAgentCore;
using Amazon.CDK.AWS.DynamoDB;
using Amazon.CDK.AWS.Ecr.Assets;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Lambda.DotNet;
using Amazon.CDK.AWS.Scheduler;
using Amazon.CDK.AWS.Scheduler.Targets;
using Amazon.CDK.AWS.SNS;
using Amazon.CDK.AWS.SNS.Subscriptions;
using Constructs;
using AgentRuntime = Amazon.CDK.AWS.BedrockAgentCore.Runtime;
using Attribute = Amazon.CDK.AWS.DynamoDB.Attribute;
using LambdaRuntime = Amazon.CDK.AWS.Lambda.Runtime;
using Policy = Amazon.CDK.AWS.IAM.Policy;
using PolicyProps = Amazon.CDK.AWS.IAM.PolicyProps;
using PolicyStatement = Amazon.CDK.AWS.IAM.PolicyStatement;
using PolicyStatementProps = Amazon.CDK.AWS.IAM.PolicyStatementProps;

namespace DinnerPlanner.Cdk;

/// <summary>
/// The whole dinner planner in one stack.
/// </summary>
public sealed partial class DinnerPlannerStack : Stack
{
    /// <summary>
    /// The default model for the Planner and the Critic. Override with --context plannerModelId=... or --context criticModelId=....
    /// </summary>
    private const string DefaultPlanningModel = "global.anthropic.claude-sonnet-4-6";

    /// <summary>
    /// The default model for the Concierge. Override with --context conciergeModelId=....
    /// </summary>
    private const string DefaultConciergeModel = "global.anthropic.claude-opus-5";

    /// <summary>
    /// Creates the stack.
    /// </summary>
    /// <param name="scope">The CDK app.</param>
    /// <param name="id">The stack id.</param>
    /// <param name="props">The stack properties.</param>
    public DinnerPlannerStack(Construct scope, string id, IStackProps props)
        : base(scope, id, props)
    {
        string email = Node.TryGetContext("email") as string
            ?? throw new InvalidOperationException("Pass the family's email address with -c email=you@example.com. It receives the plans and becomes the first user.");

        // Data
        Table offers = CreateTable("OffersTable", partitionKey: "weekStart");
        Table schoolMenus = CreateTable("SchoolMenusTable", partitionKey: "weekStart");
        Table plans = CreateTable("PlansTable", partitionKey: "weekStart", sortKey: "planId");
        Table notes = CreateTable("NotesTable", partitionKey: "weekStart", sortKey: "id");
        Table ratings = CreateTable("RatingsTable", partitionKey: "name");

        // Ingestion
        var ingestion = new DotNetFunction(this, "IngestionFunction", new DotNetFunctionProps
        {
            ProjectDir = SourceDirectory("DinnerPlanner.Ingestion"),
            Description = "Stores a week's grocery offers and school lunch menu from the sample feed",
            Runtime = LambdaRuntime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            MemorySize = 512,
            Timeout = Duration.Seconds(30),
            Environment = new Dictionary<string, string>
            {
                ["OFFERS_TABLE_NAME"] = offers.TableName,
                ["SCHOOL_MENUS_TABLE_NAME"] = schoolMenus.TableName,
            },
        });
        offers.GrantWriteData(ingestion);
        schoolMenus.GrantWriteData(ingestion);

        // Tools
        var tools = new DotNetFunction(this, "ToolsFunction", new DotNetFunctionProps
        {
            ProjectDir = SourceDirectory("DinnerPlanner.Tools"),
            Description = "The agent tools, called through AgentCore Gateway",
            Runtime = LambdaRuntime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            MemorySize = 512,
            Timeout = Duration.Seconds(30),
            Environment = new Dictionary<string, string>
            {
                ["OFFERS_TABLE_NAME"] = offers.TableName,
                ["SCHOOL_MENUS_TABLE_NAME"] = schoolMenus.TableName,
                ["PLANS_TABLE_NAME"] = plans.TableName,
                ["NOTES_TABLE_NAME"] = notes.TableName,
                ["RATINGS_TABLE_NAME"] = ratings.TableName,
            },
        });
        offers.GrantReadData(tools);
        schoolMenus.GrantReadData(tools);
        plans.GrantReadWriteData(tools);
        notes.GrantReadWriteData(tools);
        ratings.GrantReadWriteData(tools);

        var gateway = new Gateway(this, "ToolsGateway", new GatewayProps
        {
            GatewayName = "dinner-planner-tools",
            Description = "Exposes the dinner planner tools to the agents over MCP",
            AuthorizerConfiguration = GatewayAuthorizer.UsingAwsIam(),
        });

        gateway.AddLambdaTarget("ToolsTarget", new AddLambdaTargetOptions
        {
            GatewayTargetName = "tools",
            LambdaFunction = tools,
            ToolSchema = ToolSchema.FromInline(ToolDefinitions.All),
        });

        // Agents. The memory keeps Concierge conversations, and its strategy extracts the family's
        // preferences from them for the Planner.
        var memory = new Memory(this, "Memory", new MemoryProps
        {
            MemoryName = "dinner_planner_memory",
            Description = "Concierge conversations, and the family preferences extracted from them",
            ExpirationDuration = Duration.Days(30),
            MemoryStrategies =
            [
                MemoryStrategy.UsingUserPreference(new ManagedStrategyProps
                {
                    StrategyName = "family_preferences",
                    Namespaces = ["/preferences/{actorId}"],
                }),
            ],
        });

        AgentRuntime planner = CreateAgent("Planner", "Drafts the weekly dinner plan", ContextOrDefault("plannerModelId", DefaultPlanningModel), gateway,
            new() { ["MEMORY_ID"] = memory.MemoryId });
        AgentRuntime critic = CreateAgent("Critic", "Reviews and scores the dinner plan", ContextOrDefault("criticModelId", DefaultPlanningModel), gateway);
        AgentRuntime concierge = CreateAgent("Concierge", "Chats with the family and adapts the plan", ContextOrDefault("conciergeModelId", DefaultConciergeModel), gateway,
            new() { ["AWS_AGENTCORE_MEMORY_ID"] = memory.MemoryId });

        memory.GrantReadLongTermMemory(planner);
        memory.GrantReadShortTermMemory(concierge);
        memory.GrantWrite(concierge);

        // Planning run
        var notifications = new Topic(this, "Notifications", new TopicProps { DisplayName = "Dinner planner", EnforceSSL = true });
        notifications.AddSubscription(new EmailSubscription(email));

        var orchestrator = new DotNetFunction(this, "OrchestratorFunction", new DotNetFunctionProps
        {
            ProjectDir = SourceDirectory("DinnerPlanner.Orchestrator"),
            Description = "Durable planning orchestrator: runs the Planner-Critic loop, then saves and emails the plan",
            // A class library, so the handler is Assembly::Type::Method.
            Handler = "DinnerPlanner.Orchestrator::DinnerPlanner.Orchestrator.Function::Handler",
            Runtime = LambdaRuntime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            MemorySize = 512,
            Timeout = Duration.Minutes(15),
            Environment = new Dictionary<string, string>
            {
                ["PLANNER_AGENT_ARN"] = planner.AgentRuntimeArn,
                ["CRITIC_AGENT_ARN"] = critic.AgentRuntimeArn,
                ["PLANS_TABLE_NAME"] = plans.TableName,
                ["NOTIFICATIONS_TOPIC_ARN"] = notifications.TopicArn,
            },
        });

        // DotNetFunctionProps doesn't expose DurableConfig yet, so set it on the CloudFormation resource.
        ((CfnFunction)orchestrator.Node.DefaultChild!).AddPropertyOverride("DurableConfig", new Dictionary<string, object>
        {
            ["ExecutionTimeout"] = (int)TimeSpan.FromHours(24).TotalSeconds,
            ["RetentionPeriodInDays"] = 7,
        });
        orchestrator.Role!.AddManagedPolicy(ManagedPolicy.FromAwsManagedPolicyName("service-role/AWSLambdaBasicDurableExecutionRolePolicy"));
        plans.GrantReadWriteData(orchestrator);
        notifications.GrantPublish(orchestrator);
        planner.GrantInvokeRuntime(orchestrator);
        critic.GrantInvokeRuntime(orchestrator);

        // Durable functions are invoked through a qualified ARN, so callers use this alias.
        var orchestratorAlias = new Alias(this, "OrchestratorAlias", new AliasProps
        {
            AliasName = "live",
            Version = orchestrator.CurrentVersion,
        });

        // The Planner and Critic hand their results back by completing the orchestrator's callback. A separate
        // policy, so the agents don't depend on the orchestrator, which depends on them.
        _ = new Policy(this, "AgentCallbackPolicy", new PolicyProps
        {
            Roles = [planner.Role, critic.Role],
            Statements =
            [
                Allow(
                    ["lambda:SendDurableExecutionCallbackSuccess", "lambda:SendDurableExecutionCallbackFailure"],
                    orchestrator.FunctionArn, $"{orchestrator.FunctionArn}:*"),
            ],
        });

        // The tools start alternative planning runs.
        tools.AddEnvironment("ORCHESTRATOR_FUNCTION", orchestratorAlias.FunctionArn);
        orchestratorAlias.GrantInvoke(tools);

        var dispatcher = new DotNetFunction(this, "DispatcherFunction", new DotNetFunctionProps
        {
            ProjectDir = SourceDirectory("DinnerPlanner.Dispatcher"),
            Description = "Starts the weekly planning run, with an execution name unique to the week",
            Runtime = LambdaRuntime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            MemorySize = 512,
            Timeout = Duration.Seconds(30),
            Environment = new Dictionary<string, string>
            {
                ["ORCHESTRATOR_FUNCTION"] = orchestratorAlias.FunctionArn,
            },
        });
        orchestratorAlias.GrantInvoke(dispatcher);

        // Every Monday (UTC): store next week's offers and school menu, then plan next week's dinners.
        _ = new Schedule(this, "IngestionSchedule", new ScheduleProps
        {
            Description = "Weekly: stores next week's offers and school lunch menu",
            Schedule = ScheduleExpression.Cron(new CronOptionsWithTimezone { WeekDay = "MON", Hour = "6", Minute = "0" }),
            Target = new LambdaInvoke(ingestion, new ScheduleTargetBaseProps
            {
                Input = ScheduleTargetInput.FromObject(new Dictionary<string, object>()),
            }),
        });
        _ = new Schedule(this, "PlanningSchedule", new ScheduleProps
        {
            Description = "Weekly: plans next week's dinners",
            Schedule = ScheduleExpression.Cron(new CronOptionsWithTimezone { WeekDay = "MON", Hour = "16", Minute = "0" }),
            Target = new LambdaInvoke(dispatcher, new ScheduleTargetBaseProps
            {
                Input = ScheduleTargetInput.FromObject(new Dictionary<string, object>()),
            }),
        });

        CreateChat(concierge, email);

        _ = new CfnOutput(this, "IngestionFunctionName", new CfnOutputProps { Value = ingestion.FunctionName });
        _ = new CfnOutput(this, "DispatcherFunctionName", new CfnOutputProps { Value = dispatcher.FunctionName });
    }

    /// <summary>
    /// Creates an agent on AgentCore Runtime from its Dockerfile, with access to its model and the gateway.
    /// </summary>
    /// <param name="name">The agent name, matching the DinnerPlanner.Agents.{name} project.</param>
    /// <param name="description">What the agent does.</param>
    /// <param name="modelId">The Bedrock inference profile the agent calls.</param>
    /// <param name="gateway">The tools gateway. Agents list its tools on first use.</param>
    /// <param name="environment">Extra environment variables.</param>
    /// <returns>The runtime.</returns>
    private AgentRuntime CreateAgent(
        string name,
        string description,
        string modelId,
        Gateway gateway,
        Dictionary<string, string>? environment = null)
    {
        var runtime = new AgentRuntime(this, $"{name}Agent", new RuntimeProps
        {
            RuntimeName = $"dinner_planner_{name.ToLowerInvariant()}",
            Description = description,
            AgentRuntimeArtifact = AgentRuntimeArtifact.FromAsset(SourceDirectory(), new DockerImageAssetOptions
            {
                File = $"DinnerPlanner.Agents.{name}/Dockerfile",
                Platform = Platform_.LINUX_ARM64,
            }),
            EnvironmentVariables = new Dictionary<string, string>(environment ?? [])
            {
                ["MODEL_ID"] = modelId,
                ["TOOLS_GATEWAY_URL"] = gateway.GatewayUrl!,
            },
        });

        // A cross-Region inference profile routes to the model in several Regions.
        // A global profile also needs the foundation model ARN without a Region.
        string foundationModel = modelId[(modelId.IndexOf('.') + 1)..];
        runtime.AddToRolePolicy(Allow(
            ["bedrock:InvokeModel", "bedrock:InvokeModelWithResponseStream"],
            $"arn:{Aws.PARTITION}:bedrock:*:{Aws.ACCOUNT_ID}:inference-profile/{modelId}",
            $"arn:{Aws.PARTITION}:bedrock:*::foundation-model/{foundationModel}*",
            $"arn:{Aws.PARTITION}:bedrock:::foundation-model/{foundationModel}*"));

        gateway.GrantInvoke(runtime);
        return runtime;
    }

    /// <summary>
    /// Creates an on-demand table.
    /// </summary>
    /// <param name="id">The construct id.</param>
    /// <param name="partitionKey">The partition key name.</param>
    /// <param name="sortKey">The sort key name, or null for none.</param>
    /// <returns>The table.</returns>
    private Table CreateTable(string id, string partitionKey, string? sortKey = null)
    {
        return new Table(this, id, new TableProps
        {
            PartitionKey = new Attribute { Name = partitionKey, Type = AttributeType.STRING },
            SortKey = sortKey is null ? null : new Attribute { Name = sortKey, Type = AttributeType.STRING },
            BillingMode = BillingMode.PAY_PER_REQUEST,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
    }

    /// <summary>
    /// Builds an IAM statement that allows actions on resources.
    /// </summary>
    /// <param name="actions">The actions.</param>
    /// <param name="resources">The resource ARNs.</param>
    /// <returns>The statement.</returns>
    private static PolicyStatement Allow(string[] actions, params string[] resources)
    {
        return new PolicyStatement(new PolicyStatementProps { Actions = actions, Resources = resources });
    }

    /// <summary>
    /// Reads a CDK context value.
    /// </summary>
    /// <param name="key">The context key, passed as -c key=value.</param>
    /// <param name="defaultValue">The value when the key isn't set.</param>
    /// <returns>The value.</returns>
    private string ContextOrDefault(string key, string defaultValue)
    {
        return Node.TryGetContext(key) as string ?? defaultValue;
    }

    /// <summary>
    /// Resolves the src folder, or a project folder under it. The CDK CLI runs the app from the cdk folder.
    /// </summary>
    /// <param name="project">The project folder name, or null for src itself.</param>
    /// <returns>The absolute path.</returns>
    private static string SourceDirectory(string? project = null)
    {
        string src = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "src"));
        return project is null ? src : Path.Combine(src, project);
    }
}
