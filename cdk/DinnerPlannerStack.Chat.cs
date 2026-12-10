// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.CDK;
using Amazon.CDK.AWS.APIGateway;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.Cognito;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda.DotNet;
using Amazon.CDK.AWS.S3;
using AgentRuntime = Amazon.CDK.AWS.BedrockAgentCore.Runtime;
using Architecture = Amazon.CDK.AWS.Lambda.Architecture;
using LambdaRuntime = Amazon.CDK.AWS.Lambda.Runtime;
using PolicyStatement = Amazon.CDK.AWS.IAM.PolicyStatement;
using PolicyStatementProps = Amazon.CDK.AWS.IAM.PolicyStatementProps;

namespace DinnerPlanner.Cdk;

/// <summary>
/// The chat path: the Blazor web app on Amazon S3 and Amazon CloudFront, Amazon Cognito sign-in, and the
/// BFF on Lambda behind Amazon API Gateway.
/// </summary>
public sealed partial class DinnerPlannerStack
{
    /// <summary>
    /// Creates the chat path.
    /// </summary>
    /// <param name="concierge">The Concierge the BFF invokes.</param>
    /// <param name="email">The family's email address, created as the first user.</param>
    private void CreateChat(AgentRuntime concierge, string email)
    {
        // Sign-in. Users are created by an administrator; there is no self sign-up.
        var users = new UserPool(this, "Users", new UserPoolProps
        {
            SelfSignUpEnabled = false,
            SignInAliases = new SignInAliases { Email = true },
            AutoVerify = new AutoVerifiedAttrs { Email = true },
            AccountRecovery = AccountRecovery.EMAIL_ONLY,
            PasswordPolicy = new PasswordPolicy
            {
                MinLength = 12,
                RequireLowercase = true,
                RequireUppercase = true,
                RequireDigits = true,
                RequireSymbols = true,
            },
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
        UserPoolDomain signInDomain = users.AddDomain("SignIn", new UserPoolDomainOptions
        {
            CognitoDomain = new CognitoDomainOptions { DomainPrefix = $"dinner-planner-{Aws.ACCOUNT_ID}" },
        });

        // Cognito emails the user a temporary password.
        _ = new CfnUserPoolUser(this, "FamilyUser", new CfnUserPoolUserProps
        {
            UserPoolId = users.UserPoolId,
            Username = email,
            UserAttributes = new object[]
            {
                new CfnUserPoolUser.AttributeTypeProperty { Name = "email", Value = email },
                new CfnUserPoolUser.AttributeTypeProperty { Name = "email_verified", Value = "true" },
            },
            DesiredDeliveryMediums = ["EMAIL"],
        });

        // BFF
        var bff = new DotNetFunction(this, "BffFunction", new DotNetFunctionProps
        {
            ProjectDir = SourceDirectory("DinnerPlanner.Bff"),
            Description = "Backend-for-frontend: streams the Concierge's replies to the web app",
            Runtime = LambdaRuntime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            MemorySize = 512,
            Timeout = Duration.Minutes(2),
            Environment = new Dictionary<string, string>
            {
                ["CONCIERGE_AGENT_ARN"] = concierge.AgentRuntimeArn,
            },
        });
        concierge.GrantInvokeRuntime(bff);

        var api = new RestApi(this, "DinnerPlannerBffApi", new RestApiProps
        {
            Description = "The dinner planner chat API, served under /api through CloudFront",
            EndpointConfiguration = new EndpointConfiguration { Types = [EndpointType.REGIONAL] },
            CloudWatchRole = false,
            DeployOptions = new StageOptions { StageName = "live", ThrottlingRateLimit = 10, ThrottlingBurstLimit = 20 },
        });

        // STREAM forwards the reply as the BFF writes it. The authorizer accepts Cognito access tokens.
        api.Root.AddResource("api").AddResource("chat").AddMethod(
            "POST",
            new LambdaIntegration(bff, new LambdaIntegrationOptions { Proxy = true, ResponseTransferMode = ResponseTransferMode.STREAM }),
            new MethodOptions
            {
                AuthorizationType = AuthorizationType.COGNITO,
                Authorizer = new CognitoUserPoolsAuthorizer(this, "ChatAuthorizer", new CognitoUserPoolsAuthorizerProps
                {
                    CognitoUserPools = [users],
                }),
                AuthorizationScopes = ["openid"],
            });

        // Web app hosting
        var webAppBucket = new Bucket(this, "WebAppBucket", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            // cleanup.ps1 empties the bucket before deleting the stack.
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

        var distribution = new Distribution(this, "WebApp", new DistributionProps
        {
            Comment = "Dinner planner web app and chat API",
            DefaultRootObject = "index.html",
            DefaultBehavior = new BehaviorOptions
            {
                Origin = S3BucketOrigin.WithOriginAccessControl(webAppBucket),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                ResponseHeadersPolicy = ResponseHeadersPolicy.SECURITY_HEADERS,
            },
            AdditionalBehaviors = new Dictionary<string, IBehaviorOptions>
            {
                // Compression stays off: it would buffer the streamed reply.
                ["/api/*"] = new BehaviorOptions
                {
                    Origin = new RestApiOrigin(api),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                    AllowedMethods = AllowedMethods.ALLOW_ALL,
                    CachePolicy = CachePolicy.CACHING_DISABLED,
                    OriginRequestPolicy = OriginRequestPolicy.ALL_VIEWER_EXCEPT_HOST_HEADER,
                    Compress = false,
                },
            },
            // Blazor routes such as /authentication/login-callback are served by index.html.
            ErrorResponses = [new ErrorResponse { HttpStatus = 404, ResponseHttpStatus = 200, ResponsePagePath = "/index.html", Ttl = Duration.Seconds(0) }],
        });

        // With ListBucket, S3 answers a missing key with 404 rather than 403, so the mapping above applies.
        webAppBucket.AddToResourcePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Principals = [new ServicePrincipal("cloudfront.amazonaws.com")],
            Actions = ["s3:ListBucket"],
            Resources = [webAppBucket.BucketArn],
            Conditions = new Dictionary<string, object>
            {
                ["StringEquals"] = new Dictionary<string, object> { ["AWS:SourceArn"] = distribution.DistributionArn },
            },
        }));

        string webAppUrl = $"https://{distribution.DistributionDomainName}";
        UserPoolClient client = users.AddClient("WebAppClient", new UserPoolClientOptions
        {
            GenerateSecret = false,
            OAuth = new OAuthSettings
            {
                Flows = new OAuthFlows { AuthorizationCodeGrant = true },
                Scopes = [OAuthScope.OPENID, OAuthScope.EMAIL, OAuthScope.PROFILE],
                CallbackUrls = [$"{webAppUrl}/authentication/login-callback"],
                LogoutUrls = [$"{webAppUrl}/"],
            },
            SupportedIdentityProviders = [UserPoolClientIdentityProvider.COGNITO],
        });

        // deploy.ps1 uploads the web app with this config.json, then invalidates the distribution.
        _ = new CfnOutput(this, "WebAppConfig", new CfnOutputProps
        {
            Value = ToJsonString(new Dictionary<string, object>
            {
                ["authority"] = $"https://cognito-idp.{Aws.REGION}.amazonaws.com/{users.UserPoolId}",
                ["clientId"] = client.UserPoolClientId,
                ["signOutUrl"] = $"{signInDomain.BaseUrl()}/logout?client_id={client.UserPoolClientId}&logout_uri={webAppUrl}/",
            }),
        });
        _ = new CfnOutput(this, "WebAppBucketName", new CfnOutputProps { Value = webAppBucket.BucketName });
        _ = new CfnOutput(this, "WebAppDistributionId", new CfnOutputProps { Value = distribution.DistributionId });
        _ = new CfnOutput(this, "WebAppUrl", new CfnOutputProps { Value = webAppUrl });
    }
}
