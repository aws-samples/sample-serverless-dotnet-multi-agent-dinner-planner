// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace DinnerPlanner.Agents.Shared;

/// <summary>
/// Runs agent work in the background so an invocation can be acknowledged immediately, and reports
/// <c>HealthyBusy</c> on <c>/ping</c> while that work runs so AgentCore Runtime keeps the session alive.
/// </summary>
public sealed class BackgroundTaskRegistry : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ILogger<BackgroundTaskRegistry> _logger;
    private int _inFlight;
    private long _lastUpdate = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// Creates the registry.
    /// </summary>
    /// <param name="logger">Logs failed background work.</param>
    public BackgroundTaskRegistry(ILogger<BackgroundTaskRegistry> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Starts the work without awaiting it and returns the acknowledgement for the invocation response.
    /// </summary>
    /// <param name="work">The agent run. It receives the container lifetime token, because the request's
    /// token is cancelled as soon as the acknowledgement is sent.</param>
    /// <param name="failIfNotReported">Fails the orchestrator's callback when the run throws or ends without
    /// reporting a result.</param>
    /// <param name="timeLimit">How long the run may take before it's cancelled.</param>
    /// <returns>The acknowledgement.</returns>
    public Task<string> StartAndAcknowledge(Func<CancellationToken, Task> work, Func<string, Task> failIfNotReported, TimeSpan timeLimit)
    {
        Interlocked.Increment(ref _inFlight);
        Touch();
        _ = RunAsync(work, failIfNotReported, timeLimit);
        return Task.FromResult("accepted");
    }

    /// <summary>
    /// Builds the <c>/ping</c> response.
    /// </summary>
    /// <returns><c>HealthyBusy</c> while work is in flight, otherwise <c>Healthy</c>.</returns>
    public Task<object?> CreatePingStatusAsync()
    {
        string status = Volatile.Read(ref _inFlight) > 0 ? "HealthyBusy" : "Healthy";
        return Task.FromResult<object?>(new PingStatus(status, Interlocked.Read(ref _lastUpdate)));
    }

    /// <summary>
    /// Awaits the work, fails the callback when no result was reported, and updates the in-flight count.
    /// </summary>
    /// <param name="work">The agent run.</param>
    /// <param name="failIfNotReported">Fails the orchestrator's callback unless a result was reported.</param>
    /// <param name="timeLimit">How long the run may take before it's cancelled.</param>
    /// <returns>A task that completes when the work does.</returns>
    private async Task RunAsync(Func<CancellationToken, Task> work, Func<string, Task> failIfNotReported, TimeSpan timeLimit)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        run.CancelAfter(timeLimit);
        try
        {
            await work(run.Token);
            await failIfNotReported("The agent finished without calling report_complete.");
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            _logger.LogError(ex, "Background agent run failed.");
            try
            {
                await failIfNotReported(run.IsCancellationRequested
                    ? $"The agent didn't finish within {timeLimit.TotalMinutes} minutes."
                    : $"{ex.GetType().Name}: {ex.Message}");
            }
            catch (Exception reportEx)
            {
                _logger.LogError(reportEx, "Could not report the failure to the orchestrator.");
            }
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
            Touch();
        }
    }

    /// <summary>
    /// Records the time of the latest status change.
    /// </summary>
    private void Touch()
    {
        Interlocked.Exchange(ref _lastUpdate, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    /// <summary>
    /// Cancels in-flight work when the container shuts down.
    /// </summary>
    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    /// <summary>
    /// The ping response shape AgentCore Runtime expects.
    /// </summary>
    /// <param name="Status">Healthy or HealthyBusy.</param>
    /// <param name="TimeOfLastUpdate">The latest status change, in Unix seconds.</param>
    private sealed record PingStatus(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("time_of_last_update")] long TimeOfLastUpdate);
}
