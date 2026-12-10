// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;
using DinnerPlanner.Domain;

namespace DinnerPlanner.Tools;

/// <summary>
/// Validates the arguments the model passes to a tool. Invalid arguments throw an
/// <see cref="ArgumentException"/>, which goes back to the model as an error to correct.
/// </summary>
internal sealed class ToolArguments : IDisposable
{
    private readonly JsonDocument _document;

    /// <summary>
    /// Wraps the parsed arguments.
    /// </summary>
    /// <param name="document">The arguments.</param>
    private ToolArguments(JsonDocument document)
    {
        _document = document;
    }

    /// <summary>
    /// Parses the event, treating an empty event as no arguments.
    /// </summary>
    /// <param name="input">The event stream.</param>
    /// <returns>The arguments.</returns>
    public static async Task<ToolArguments> ReadAsync(Stream input)
    {
        using var reader = new StreamReader(input);
        string body = await reader.ReadToEndAsync();
        return new ToolArguments(JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body));
    }

    /// <summary>
    /// Reads a required, non-blank string.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="maxLength">The longest accepted value.</param>
    /// <returns>The trimmed value.</returns>
    public string String(string name, int maxLength)
    {
        if (!TryGet(name, out JsonElement value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new ArgumentException($"The '{name}' argument is required.");
        }

        string text = value.GetString()!.Trim();
        if (text.Length > maxLength)
        {
            throw new ArgumentException($"'{name}' can be at most {maxLength} characters.");
        }

        return text;
    }

    /// <summary>
    /// Reads a required YYYY-MM-DD date.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <returns>The date.</returns>
    public DateOnly Date(string name)
    {
        string text = String(name, maxLength: 10);
        if (!Weeks.TryParse(text, out DateOnly date))
        {
            throw new ArgumentException($"'{name}' must be a date in the format YYYY-MM-DD.");
        }

        return date;
    }

    /// <summary>
    /// Reads a required date and returns the Monday of its week.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <returns>The Monday, YYYY-MM-DD.</returns>
    public string Week(string name)
    {
        return Weeks.Format(Weeks.MondayOf(Date(name)));
    }

    /// <summary>
    /// Reads a required integer within a range.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="min">The lowest accepted value.</param>
    /// <param name="max">The highest accepted value.</param>
    /// <returns>The value.</returns>
    public int Integer(string name, int min, int max)
    {
        if (!TryGet(name, out JsonElement value) || !value.TryGetInt32(out int number) || number < min || number > max)
        {
            throw new ArgumentException($"'{name}' must be a whole number from {min} to {max}.");
        }

        return number;
    }

    /// <summary>
    /// Reads an optional list of strings.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <returns>The values, or null when the argument is missing.</returns>
    public List<string>? OptionalStringList(string name)
    {
        if (!TryGet(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            throw new ArgumentException($"'{name}' must be a list of strings.");
        }

        return [.. value.EnumerateArray().Select(item => item.GetString()!.Trim())];
    }

    /// <summary>
    /// Releases the parsed arguments.
    /// </summary>
    public void Dispose()
    {
        _document.Dispose();
    }

    /// <summary>
    /// Looks up an argument.
    /// </summary>
    /// <param name="name">The argument name.</param>
    /// <param name="value">The value.</param>
    /// <returns>True when the argument is present.</returns>
    private bool TryGet(string name, out JsonElement value)
    {
        value = default;
        return _document.RootElement.ValueKind == JsonValueKind.Object && _document.RootElement.TryGetProperty(name, out value);
    }
}
