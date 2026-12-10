// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// SPDX-License-Identifier: MIT-0

using System.Globalization;
using System.Text.Json;

namespace DinnerPlanner.Domain;

/// <summary>
/// A request from the orchestrator to the Planner or the Critic.
/// </summary>
public abstract record AgentRequest
{
    /// <summary>
    /// How long the orchestrator waits for an agent's result.
    /// </summary>
    public static readonly TimeSpan CallbackTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long an agent may work. Shorter than the callback timeout, so the agent reports the failure first.
    /// </summary>
    public static readonly TimeSpan RunTimeLimit = CallbackTimeout - TimeSpan.FromMinutes(5);

    /// <summary>
    /// The durable execution callback the agent completes with its result. Set by the orchestrator once
    /// the callback exists.
    /// </summary>
    public string? CallbackId { get; set; }

    /// <summary>
    /// The alternative being planned, or null for the weekly plan.
    /// </summary>
    public AlternativeRequest? Alternative { get; set; }

    /// <summary>
    /// Serializes the request as the InvokeAgentRuntime payload.
    /// </summary>
    /// <returns>The JSON payload.</returns>
    public MemoryStream ToJson()
    {
        // GetType(), not AgentRequest: serializing the base type would drop the derived properties.
        return new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(this, GetType(), JsonSerializerOptions.Web));
    }
}

/// <summary>
/// Asks the Planner for a week's dinner plan, optionally revising it after a review.
/// </summary>
/// <param name="Week">The Monday of the week to plan, YYYY-MM-DD.</param>
/// <param name="Critique">The Critic's review of the previous plan, or null for a first draft.</param>
public sealed record PlanRequest(string Week, CriticOutput? Critique = null) : AgentRequest;

/// <summary>
/// Asks the Critic to review a plan.
/// </summary>
/// <param name="Week">The Monday of the planned week, YYYY-MM-DD.</param>
/// <param name="Plan">The plan to review.</param>
public sealed record ReviewRequest(string Week, PlannerOutput Plan) : AgentRequest;

/// <summary>
/// The family's request for an alternative to the current plan.
/// </summary>
/// <param name="ChangeRequest">What the family wants changed.</param>
/// <param name="BasePlan">The current plan the alternative starts from.</param>
public sealed record AlternativeRequest(string ChangeRequest, PlannerOutput BasePlan);

/// <summary>
/// Starts a planning run: the weekly plan, or an alternative when an alternative id is set.
/// </summary>
/// <param name="Week">The Monday of the week to plan, YYYY-MM-DD.</param>
/// <param name="AlternativeId">The alternative to produce, or null for the weekly plan.</param>
/// <param name="ChangeRequest">What the family wants changed, for an alternative.</param>
public sealed record PlanningEvent(string Week, string? AlternativeId = null, string? ChangeRequest = null)
{
    /// <summary>
    /// Returns the durable execution name of this run.
    /// </summary>
    /// <returns>For example "plan-2026-W49" for the weekly plan, or "plan-2026-W49-alt-deb5f8ee" for an alternative.</returns>
    public string ExecutionName()
    {
        DateTime monday = DateOnly.ParseExact(Week, Weeks.DateFormat, CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue);
        string name = string.Create(CultureInfo.InvariantCulture, $"plan-{ISOWeek.GetYear(monday)}-W{ISOWeek.GetWeekOfYear(monday):D2}");
        return AlternativeId is null ? name : $"{name}-{AlternativeId}";
    }
}

/// <summary>
/// The Planner's dinner plan for one week.
/// </summary>
/// <param name="Meals">One dinner per day, Monday to Sunday.</param>
/// <param name="EstimatedTotalCost">The estimated grocery cost for the week.</param>
/// <param name="Summary">Why the plan fits the family.</param>
public sealed record PlannerOutput(List<Meal> Meals, decimal EstimatedTotalCost, string Summary);

/// <summary>
/// One planned dinner.
/// </summary>
/// <param name="Day">The weekday name, Monday to Sunday.</param>
/// <param name="Name">The dish.</param>
/// <param name="Rationale">Why this dinner was chosen for this day.</param>
/// <param name="Ingredients">The main ingredients, marking the ones on offer.</param>
public sealed record Meal(string Day, string Name, string Rationale, List<Ingredient> Ingredients);

/// <summary>
/// A main ingredient of a dinner.
/// </summary>
/// <param name="Item">The ingredient.</param>
/// <param name="OnOffer">True when it's in this week's offers.</param>
/// <param name="OfferPrice">The offer price, when on offer.</param>
/// <param name="DealText">The multi-buy deal, such as "2 for USD $9.90", when the offer has one.</param>
public sealed record Ingredient(string Item, bool OnOffer, decimal? OfferPrice = null, string? DealText = null);

/// <summary>
/// The Critic's review of a plan.
/// </summary>
/// <param name="Score">The quality score, 0 to 100.</param>
/// <param name="Feedback">What works and what doesn't.</param>
/// <param name="SuggestedChanges">Concrete changes for the Planner, each naming the dinner to change.</param>
public sealed record CriticOutput(int Score, List<string> Feedback, List<string> SuggestedChanges);
