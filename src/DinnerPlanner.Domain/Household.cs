// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Text.Json;

namespace DinnerPlanner.Domain;

/// <summary>
/// The fictional household's profile.
/// </summary>
public static class Household
{
    /// <summary>
    /// The profile: household, budget, dislikes, preferences and weekly routines.
    /// </summary>
    public static JsonElement Profile { get; } = LoadProfile();

    /// <summary>
    /// Reads the embedded profile.
    /// </summary>
    /// <returns>The parsed profile.</returns>
    private static JsonElement LoadProfile()
    {
        using Stream stream = typeof(Household).Assembly.GetManifestResourceStream("profile.json")
            ?? throw new InvalidOperationException("The embedded profile.json was not found.");
        using JsonDocument document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}
