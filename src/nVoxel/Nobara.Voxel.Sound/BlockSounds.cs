// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.Voxel.Sound;

/// <summary>
/// The sounds of each state of the blocks, resolved when the module
/// initializes: when a block of it is placed or broken, and when a character
/// walks or lands on it or a body hits it.
/// </summary>
internal sealed class BlockSounds
{
    /// <summary>The name of the free property of the sound of a block that is placed.</summary>
    public const string PlaceProperty = "PlaceSound";

    /// <summary>The name of the free property of the sound of a block that breaks.</summary>
    public const string BreakProperty = "BreakSound";

    /// <summary>The name of the free property of the sound of a step on a block.</summary>
    public const string StepProperty = "StepSound";

    /// <summary>The name of the free property of the sound of a character that lands on a block.</summary>
    public const string FallProperty = "FallSound";

    /// <summary>The name of the free property of the sound of a body that hits a block, a grid that hits the terrain or another grid first of all.</summary>
    public const string ImpactProperty = "ImpactSound";

    private BlockSounds(SoundEvent?[] place, SoundEvent?[] @break, SoundEvent?[] step, SoundEvent?[] fall, SoundEvent?[] impact, BlockType[] types)
    {
        Place = place;
        Break = @break;
        Step = step;
        Fall = fall;
        Impact = impact;
        Types = types;
    }

    /// <summary>Gets the sound of each state when a block of it is placed, or <see langword="null"/> for silence.</summary>
    public SoundEvent?[] Place { get; }

    /// <summary>Gets the sound of each state when a block of it is broken, or <see langword="null"/> for silence.</summary>
    public SoundEvent?[] Break { get; }

    /// <summary>Gets the sound of each state when a character walks on a block of it, or <see langword="null"/> for silence.</summary>
    public SoundEvent?[] Step { get; }

    /// <summary>Gets the sound of each state when a character lands on a block of it, or <see langword="null"/> for silence.</summary>
    public SoundEvent?[] Fall { get; }

    /// <summary>Gets the sound of each state when a body hits a block of it, or <see langword="null"/> for silence.</summary>
    public SoundEvent?[] Impact { get; }

    /// <summary>Gets the types of blocks with a sound in at least one state when placed or broken: the only ones the module subscribes to.</summary>
    public BlockType[] Types { get; }

    /// <summary>Builds the tables from the registries of the context.</summary>
    /// <param name="context">The module, for its qualified properties.</param>
    /// <param name="blocks">The blocks, frozen.</param>
    /// <param name="sounds">The sound events.</param>
    /// <param name="place">The property of the sound of placement.</param>
    /// <param name="break">The property of the sound of breaking.</param>
    /// <param name="step">The property of the sound of steps.</param>
    /// <param name="fall">The property of the sound of landing.</param>
    /// <param name="impact">The property of the sound of impacts.</param>
    /// <returns>The tables.</returns>
    /// <exception cref="BlockSoundException">A property names a sound event that no module provides.</exception>
    public static BlockSounds Build(
        ModuleContext context,
        IBlockRegistry blocks,
        ISoundRegistry sounds,
        FreeProperty place,
        FreeProperty @break,
        FreeProperty step,
        FreeProperty fall,
        FreeProperty impact)
    {
        var problems = new List<string>();
        SoundEvent?[] placed = Resolve(blocks.ResolveProperty(context, place), sounds, problems);
        SoundEvent?[] broken = Resolve(blocks.ResolveProperty(context, @break), sounds, problems);
        SoundEvent?[] steps = Resolve(blocks.ResolveProperty(context, step), sounds, problems);
        SoundEvent?[] falls = Resolve(blocks.ResolveProperty(context, fall), sounds, problems);
        SoundEvent?[] impacts = Resolve(blocks.ResolveProperty(context, impact), sounds, problems);
        if (problems.Count > 0)
        {
            throw new BlockSoundException(problems);
        }

        var withSound = new bool[blocks.Types.Count];
        for (uint state = 0; state < (uint)placed.Length; state++)
        {
            if (placed[state] is not null || broken[state] is not null)
            {
                withSound[blocks.TypeOf(state).Index] = true;
            }
        }

        BlockType[] types = [.. blocks.Types.Where(t => withSound[t.Index])];
        return new BlockSounds(placed, broken, steps, falls, impacts, types);
    }

    private static SoundEvent?[] Resolve(GenericElement?[] values, ISoundRegistry sounds, List<string> problems)
    {
        var table = new SoundEvent?[values.Length];
        var found = new Dictionary<string, SoundEvent?>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        for (int state = 0; state < values.Length; state++)
        {
            GenericElement? value = values[state];
            string id = value?.Value?.Text ?? string.Empty;
            if (value is null || id.Length == 0)
            {
                continue;
            }

            if (!found.TryGetValue(id, out SoundEvent? sound))
            {
                sounds.TryGet(id, out sound);
                found.Add(id, sound);
            }

            if (sound is null)
            {
                // A property and its variants share one source: report each source once.
                if (reported.Add($"{value.Source}|{id}"))
                {
                    problems.Add($"{value.Source}: <{value.Name}> names the sound '{id}', which no loaded module provides.");
                }

                continue;
            }

            table[state] = sound;
        }

        return table;
    }
}
