// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace DinnerPlanner.WebApp;

/// <summary>
/// Sends a chat message to the BFF and streams the Concierge's reply as it's generated.
/// </summary>
/// <param name="http">The client for the BFF, with the access token handler attached.</param>
public sealed class ChatClient(HttpClient http)
{
    /// <summary>
    /// Sends a message and yields the reply text in chunks.
    /// </summary>
    /// <param name="message">The family's message.</param>
    /// <param name="sessionToken">Identifies the chat window, so turns in one window share a conversation.</param>
    /// <param name="cancellationToken">Cancels the stream.</param>
    /// <returns>The reply text as it arrives.</returns>
    /// <exception cref="ChatException">The BFF or the Concierge reported an error.</exception>
    public async IAsyncEnumerable<string> StreamAsync(
        string message,
        string sessionToken,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat")
        {
            Content = JsonContent.Create(new { message, sessionToken }),
        };

        // Without this, the browser's fetch buffers the whole response before .NET sees any of it.
        request.SetBrowserResponseStreamingEnabled(true);

        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ChatException($"The chat service returned {(int)response.StatusCode}.");
        }

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        string? eventName = null;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            // Server-sent events: "event:" names the next data line, a blank line ends the event, and
            // lines starting with ":" are comments.
            if (line.Length == 0)
            {
                eventName = null;
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal) && Parse(line[5..]) is { } frame)
            {
                if (eventName == "error")
                {
                    throw new ChatException(frame.Message ?? "The Concierge reported an error.");
                }

                if (frame.Chunk is not null)
                {
                    yield return frame.Chunk;
                }
                else if (frame.Done)
                {
                    yield break;
                }
            }
        }
    }

    /// <summary>
    /// Parses one data line, skipping anything that isn't a JSON frame.
    /// </summary>
    /// <param name="data">The text after "data:".</param>
    /// <returns>The frame, or null.</returns>
    private static Frame? Parse(string data)
    {
        try
        {
            return JsonSerializer.Deserialize<Frame>(data.Trim(), JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A frame from the stream: a chunk of the reply, the end of the reply, or an error message.
    /// </summary>
    /// <param name="Chunk">The next part of the reply.</param>
    /// <param name="Message">The error message.</param>
    /// <param name="Done">True on the final frame.</param>
    private sealed record Frame(string? Chunk, string? Message, bool Done);
}

/// <summary>
/// The chat service or the Concierge reported an error.
/// </summary>
/// <param name="message">The error message.</param>
public sealed class ChatException(string message) : Exception(message);
