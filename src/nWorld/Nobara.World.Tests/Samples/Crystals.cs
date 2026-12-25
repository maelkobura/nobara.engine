// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World.Tests.Samples;

// The code of the guide "Add a feature".
public static class Crystals
{
    public static void Register(ModuleContext context) =>
        context.Resources.RegisterDecoder("crystalsettings", data => new CrystalSettings(data));

    public static void Initialize(ModuleContext context) =>
        context.Resolve<IGeneratorRegistry>().RegisterFeatureType(
            context,
            new FeatureType("example.terrain.crystal", feature => new Crystal(feature)).WithSettings<CrystalSettings>("crystalsettings"));
}

public sealed class CrystalSettings : IFeatureSettings
{
    public CrystalSettings(ResourceData resource)
    {
        Schemas.CrystalSettings content = Schemas.CrystalSettings.Parser.ParseFrom(resource.Content.Span);
        ObjectId = resource.ObjectId;
        FeatureId = content.Feature;
        Block = content.Block;
        Length = content.Length;
    }

    public string ObjectId { get; }

    public string FeatureId { get; }

    public string Block { get; }

    public int Length { get; }
}

public sealed class Crystal : IFeatureShape
{
    private readonly uint _block;
    private readonly int _length;

    public Crystal(FeatureShapeContext context)
    {
        if (context.Settings is not CrystalSettings settings) throw new ArgumentException("a crystal needs a <CrystalSettings>");
        _block = context.Blocks.Get(settings.Block).DefaultState;
        _length = settings.Length;
        Extent = new FeatureExtent(1, _length - 1, 0);
    }

    public FeatureExtent Extent { get; }

    [HotPath]
    public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
    {
        for (int y = 0; y < _length; y++) canvas.Place(0, y, 0, _block);

        // One splinter on each side out of two, where there is room.
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(1, 0, 0, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(-1, 0, 0, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(0, 0, 1, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(0, 0, -1, _block);
    }
}
