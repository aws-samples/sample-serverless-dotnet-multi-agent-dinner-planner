// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using Amazon.Runtime;
using Amazon.Runtime.Signing;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace DinnerPlanner.Agents.Shared;

/// <summary>
/// Connects to the AgentCore Gateway over MCP with SigV4-signed requests and provides its tools.
/// </summary>
public sealed class GatewayTools : IAsyncDisposable
{
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private McpClient? _client;
    private IList<McpClientTool>? _tools;

    /// <summary>
    /// Gets the gateway tools with the given names. The connection is made on first use and reused.
    /// </summary>
    /// <param name="names">The tool names, without the gateway target prefix.</param>
    /// <param name="cancellationToken">Cancels the connection attempt.</param>
    /// <returns>The matching tools.</returns>
    public async Task<IReadOnlyList<AITool>> GetToolsAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        IList<McpClientTool> tools = await ConnectAsync(cancellationToken);

        // The gateway names each tool "{target}___{tool}".
        return tools
            .Where(tool => names.Any(name => tool.Name.EndsWith("___" + name, StringComparison.Ordinal)))
            .ToList<AITool>();
    }

    /// <summary>
    /// Opens the MCP session and lists the tools, once.
    /// </summary>
    /// <param name="cancellationToken">Cancels the connection attempt.</param>
    /// <returns>All tools the gateway exposes.</returns>
    private async Task<IList<McpClientTool>> ConnectAsync(CancellationToken cancellationToken)
    {
        if (_tools is not null)
        {
            return _tools;
        }

        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            if (_tools is not null)
            {
                return _tools;
            }

            var gatewayUrl = new Uri(Environment.GetEnvironmentVariable("TOOLS_GATEWAY_URL")
                ?? throw new InvalidOperationException("TOOLS_GATEWAY_URL is not set."));

            // Redirects must stay off: a redirect followed below the signing handler is never re-signed.
            var signingHandler = new SigV4SigningHandler(
                new AWSSigV4Parameters { Service = "bedrock-agentcore" },
                new SocketsHttpHandler { AllowAutoRedirect = false });

            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = gatewayUrl, TransportMode = HttpTransportMode.StreamableHttp },
                new HttpClient(signingHandler));

            _client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
            _tools = await _client.ListToolsAsync(cancellationToken: cancellationToken);
            return _tools;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>
    /// Closes the MCP session.
    /// </summary>
    /// <returns>A task that completes when the session is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        _connectLock.Dispose();
    }
}
