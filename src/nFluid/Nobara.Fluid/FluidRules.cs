// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Fluid.Schemas;

namespace Nobara.Fluid;

/// <summary>A problem in the content of a <c>Fluid</c> resource.</summary>
/// <param name="Code">The diagnostic code.</param>
/// <param name="Message">What is wrong, without a final period.</param>
/// <param name="Path">The elements from <c>&lt;Content&gt;</c>, separated by slashes, then the field.</param>
internal sealed record FluidRuleProblem(string Code, string Message, string Path);

/// <summary>
/// The rules of the <c>Fluid</c> resources that the schema cannot declare. The
/// plugin applies them when a resource is built, and the module when it is
/// loaded, since an override may break them.
/// </summary>
internal static class FluidRules
{
    public const string InvalidColor = "NFLD001";
    public const string LevelsOnly = "NFLD002";
    public const string OutOfRange = "NFLD003";

    public const int DefaultViscosity = 5;
    public const int DefaultFlowDistance = 7;
    public const float DefaultDensity = 1000;
    public const float DefaultFogDistance = 16;

    public static void Check(Schemas.Fluid content, List<FluidRuleProblem> problems)
    {
        if (content.HasFlowDistance && content.Mode != Schemas.FluidMode.Levels)
        {
            problems.Add(new FluidRuleProblem(LevelsOnly, "only a fluid whose mode is 'Levels' has a flow distance", "FlowDistance"));
        }

        if (content.HasFormsSources && content.Mode != Schemas.FluidMode.Levels)
        {
            problems.Add(new FluidRuleProblem(LevelsOnly, "only a fluid whose mode is 'Levels' forms sources", "FormsSources"));
        }

        CheckRange(content.HasViscosity, content.Viscosity, 1, 1200, "Viscosity", problems);
        CheckRange(content.HasFlowDistance, content.FlowDistance, 1, 64, "FlowDistance", problems);
        CheckPositive(content.HasDensity, content.Density, "Density", problems);
        if (content.Appearance is not { } appearance)
        {
            return;
        }

        CheckColor(appearance.Color, optional: true, "Appearance/Color", problems);
        if (appearance.Fog is { } fog)
        {
            CheckColor(fog.Color, optional: false, "Appearance/Fog/Color", problems);
            CheckPositive(fog.HasDistance, fog.Distance, "Appearance/Fog/Distance", problems);
        }
    }

    private static void CheckColor(string color, bool optional, string path, List<FluidRuleProblem> problems)
    {
        if (!(optional && color.Length == 0) && !FluidColor.TryParse(color, out _))
        {
            problems.Add(new FluidRuleProblem(InvalidColor, $"'{color}' is not a color, such as '#3F76E4'", path));
        }
    }

    // The schema declares these bounds: only an override breaks them.
    private static void CheckRange(bool present, int value, int minimum, int maximum, string path, List<FluidRuleProblem> problems)
    {
        if (present && (value < minimum || value > maximum))
        {
            problems.Add(new FluidRuleProblem(OutOfRange, $"the value {value} is not from {minimum} to {maximum}", path));
        }
    }

    // The schema accepts 0, which nothing can weigh or see through.
    private static void CheckPositive(bool present, float value, string path, List<FluidRuleProblem> problems)
    {
        if (present && !(value > 0 && float.IsFinite(value)))
        {
            problems.Add(new FluidRuleProblem(OutOfRange, "the value must be above 0", path));
        }
    }
}
