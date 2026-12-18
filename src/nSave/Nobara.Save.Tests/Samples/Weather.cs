// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Save.Tests.Schemas;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on save participants: a module of a farming game
// saves the weather of each dimension.

/// <summary>A frozen copy of the weather of a dimension.</summary>
/// <param name="Rain">From 0, dry, to 1, pouring.</param>
/// <param name="Storms">The storms since the world was created.</param>
public readonly record struct WeatherState(float Rain, uint Storms);

/// <summary>Saves the weather of each dimension.</summary>
/// <param name="weather">The weather of the game.</param>
public sealed class WeatherParticipant(FarmWeather weather) : ISaveParticipant<WeatherState, WeatherRecord>
{
    /// <inheritdoc/>
    public WeatherState Capture(SaveDomain domain) => weather.Get(domain.Dimension);

    /// <inheritdoc/>
    public WeatherRecord Serialize(WeatherState state) =>
        new() { Rain = state.Rain, Storms = state.Storms };

    /// <inheritdoc/>
    public void Load(SaveDomain domain, WeatherRecord message, uint version) =>
        weather.Restore(domain.Dimension, new WeatherState(Math.Clamp(message.Rain, 0, 1), message.Storms));
}

/// <summary>The weather of the game, and the part of its module that uses nSave.</summary>
[UsesOptionalDependency("nobara.save")]
public sealed class FarmWeather
{
    private readonly Dictionary<DimensionId, WeatherState> _states = [];
    private SaveParticipant? _participant;

    /// <summary>Registers the participant on the server.</summary>
    /// <param name="context">The context of the module.</param>
    public void Initialize(ModuleContext context)
    {
        // nSave runs on servers only: a module that runs on both sides registers its participants where nSave is.
        if (context.TryResolve(out ISaveParticipants? participants))
        {
            _participant = participants.Add(context, SaveDomainKind.Dimension, "weather", new WeatherParticipant(this));
        }
    }

    /// <summary>Gets the weather of a dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The weather; dry before it first changes.</returns>
    public WeatherState Get(DimensionId dimension) => _states.GetValueOrDefault(dimension);

    /// <summary>Changes the weather of a dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="state">The weather.</param>
    public void Set(DimensionId dimension, WeatherState state)
    {
        _states[dimension] = state;
        _participant?.MarkChanged(SaveDomain.Of(dimension));
    }

    /// <summary>Takes the weather of a dimension from a save.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="state">The weather.</param>
    internal void Restore(DimensionId dimension, WeatherState state) => _states[dimension] = state;
}
