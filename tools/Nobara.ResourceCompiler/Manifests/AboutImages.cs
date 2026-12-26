// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.ResourceCompiler.Manifests;

/// <summary>Reads the images that <c>module.nobara</c> names in <c>&lt;About&gt;</c>, and checks their format and size.</summary>
/// <remarks>
/// An image only decorates a list, so it never fails a build: a missing file
/// counts as no image, and an invalid one is left out with a warning.
/// </remarks>
public static class AboutImages
{
    /// <summary>The largest side of a logo, which is square, and the largest height of a banner, in pixels.</summary>
    public const int MaximumHeight = 256;

    /// <summary>How many times wider than high a banner is.</summary>
    public const int BannerRatio = 4;

    /// <summary>Reads the logo of a module: a square PNG image of at most 256x256 pixels.</summary>
    /// <param name="manifest">The manifest, read from a file.</param>
    /// <param name="diagnostics">Receives the problem found, at the position of <c>&lt;Logo&gt;</c>.</param>
    /// <returns>The bytes of the file, or <see langword="null"/> when there is no logo, no such file, or an invalid image.</returns>
    public static byte[]? ReadLogo(ModuleManifest manifest, DiagnosticBag diagnostics) =>
        Read(manifest.About?.Logo, "logo", 1, diagnostics);

    /// <summary>Reads the banner of a module: a PNG image four times wider than high, of at most 1024x256 pixels.</summary>
    /// <param name="manifest">The manifest, read from a file.</param>
    /// <param name="diagnostics">Receives the problem found, at the position of <c>&lt;Banner&gt;</c>.</param>
    /// <returns>The bytes of the file, or <see langword="null"/> when there is no banner, no such file, or an invalid image.</returns>
    public static byte[]? ReadBanner(ModuleManifest manifest, DiagnosticBag diagnostics) =>
        Read(manifest.About?.Banner, "banner", BannerRatio, diagnostics);

    private static byte[]? Read(AboutImage? image, string what, int ratio, DiagnosticBag diagnostics)
    {
        if (image is null)
        {
            return null;
        }

        byte[] content;
        try
        {
            content = File.ReadAllBytes(image.FullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception is FileNotFoundException or DirectoryNotFoundException ? null : Refuse(exception.Message);
        }

        if (!PngHeader.TryReadSize(content, out int width, out int height))
        {
            return Refuse("it is not a PNG image");
        }

        if (height is < 1 or > MaximumHeight || width != height * ratio)
        {
            string shape = ratio == 1 ? "square" : $"{ratio} times wider than high";
            return Refuse($"it is {width}x{height} pixels; a {what} is {shape}, at most {MaximumHeight * ratio}x{MaximumHeight}");
        }

        return content;

        byte[]? Refuse(string cause)
        {
            diagnostics.Warning(ManifestCodes.InvalidImage, $"the {what} '{image.Path}' is left out: {cause}", image.Location);
            return null;
        }
    }
}
