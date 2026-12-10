// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Net.Http.Json;
using DinnerPlanner.WebApp;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// config.json is written by deploy.ps1 from the stack outputs.
using var bootstrap = new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
AppConfig config = await bootstrap.GetFromJsonAsync<AppConfig>("config.json")
    ?? throw new InvalidOperationException("config.json is missing or empty.");
builder.Services.AddSingleton(config);

// Sign-in with the Amazon Cognito user pool: authorization code flow with PKCE.
builder.Services.AddOidcAuthentication(options =>
{
    options.ProviderOptions.Authority = config.Authority;
    options.ProviderOptions.ClientId = config.ClientId;
    options.ProviderOptions.ResponseType = "code";
    options.ProviderOptions.DefaultScopes.Add("email");
});
builder.Services.AddCascadingAuthenticationState();

// The BFF is served from the same origin under /api. The handler attaches the access token.
string apiBase = new Uri(new Uri(builder.HostEnvironment.BaseAddress), "api/").ToString();
builder.Services
    .AddHttpClient<ChatClient>(client => client.BaseAddress = new Uri(apiBase))
    .AddHttpMessageHandler(services => services.GetRequiredService<AuthorizationMessageHandler>()
        .ConfigureHandler(authorizedUrls: [apiBase]));

await builder.Build().RunAsync();

/// <summary>
/// The deployment settings in config.json.
/// </summary>
/// <param name="Authority">The Cognito user pool issuer URL.</param>
/// <param name="ClientId">The Cognito app client id.</param>
/// <param name="SignOutUrl">The Cognito logout URL, which ends the managed login session too.</param>
public sealed record AppConfig(string Authority, string ClientId, string SignOutUrl);
