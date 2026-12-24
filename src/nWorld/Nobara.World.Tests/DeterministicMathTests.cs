// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.World.Tests;

/// <summary>
/// The bits of the reference values are frozen: a generated world depends on
/// them. A test that fails here means that existing worlds would change.
/// </summary>
public sealed class DeterministicMathTests
{
    [Theory]
    [InlineData(0.5, 0x3FDEAEE8744B05F0, 0x3FEC1528065B7D50)]
    [InlineData(1, 0x3FEAED548F090CEE, 0x3FE14A280FB5068C)]
    [InlineData(2.5, 0x3FE326AF0DCFCAB0, 0xBFE9A2F7EF858B7D)]
    [InlineData(-7, 0xBFE50608C26D0A08, 0x3FE81FF79ED92017)]
    [InlineData(100, 0xBFE03425B78C4DB8, 0x3FEB981DBF665FDF)]
    [InlineData(1000000, 0xBFD6664B2568D867, 0x3FEDF9DF9906D32C)]
    [InlineData(1000000000, 0x3FE1778CAE83C69B, 0x3FEACFF8C7364233)]
    [InlineData(-1E+22, 0x3FEB453AB76BF397, 0x3FE0BE2CEF01C8F4)]
    public void SineAndCosineKeepTheirBits(double x, ulong sine, ulong cosine)
    {
        Assert.Equal(sine, Bits(DeterministicMath.Sin(x)));
        Assert.Equal(cosine, Bits(DeterministicMath.Cos(x)));
    }

    [Theory]
    [InlineData(0.1, 0x3FF1AEC7B35A00D4)]
    [InlineData(1, 0x4005BF0A8B145769)]
    [InlineData(-1, 0x3FD78B56362CEF38)]
    [InlineData(10, 0x40D5829DCF950560)]
    [InlineData(-20.5, 0x3E157A3AFEED00AB)]
    [InlineData(300, 0x5AFC05C0A7166B4A)]
    [InlineData(700, 0x7F0D945DF4F8EC8E)]
    [InlineData(-740, 0x0000000000000055)]
    public void ExponentialKeepsItsBits(double x, ulong expected) => Assert.Equal(expected, Bits(DeterministicMath.Exp(x)));

    [Theory]
    [InlineData(5E-324, 0xC0874385446D71C3)]
    [InlineData(1E-10, 0xC037069E2AA2AA5B)]
    [InlineData(0.5, 0xBFE62E42FEFA39EF)]
    [InlineData(0.999, 0xBF5064670D979B73)]
    [InlineData(1.001, 0x3F5060354F8C3CC4)]
    [InlineData(2, 0x3FE62E42FEFA39EF)]
    [InlineData(10, 0x40026BB1BBB55516)]
    [InlineData(1000000000, 0x4034B927F32BFFB8)]
    [InlineData(1E+300, 0x4085963447F87FB5)]
    public void LogarithmKeepsItsBits(double x, ulong expected) => Assert.Equal(expected, Bits(DeterministicMath.Log(x)));

    [Theory]
    [InlineData(2, 0.5, 0x3FF6A09E667F3BCD)]
    [InlineData(10, -3, 0x3F50624DD2F1A9FC)]
    [InlineData(0.3, 1.7, 0x3FC08819F76D9F8D)]
    [InlineData(1.0001, 1000000, 0x48F330AB10A37AA5)]
    [InlineData(-3, 5, 0xC06E600000000000)]
    [InlineData(1000000000, 0.25, 0x40663A7E7E21D783)]
    [InlineData(0.001, 100, 0x01A56E1FC2F8F365)]
    [InlineData(1.4034916682284397, 2075.5735302560524, 0x7F5FF4ACEBED2CCA)]
    public void PowerKeepsItsBits(double x, double y, ulong expected) => Assert.Equal(expected, Bits(DeterministicMath.Pow(x, y)));

    [Fact]
    public void InterpolationsKeepTheirBits()
    {
        Assert.Equal(0x3FD1EB851EB851EBUL, Bits(DeterministicMath.Lerp(0.1, 0.7, 0.3)));
        Assert.Equal(0xC1CA22FA9FCC0B78UL, Bits(DeterministicMath.Lerp(-1e9, 3.3, 0.123)));
        Assert.Equal(0x3FCBA5E353F7CED9UL, Bits(DeterministicMath.SmoothStep(0.3)));
        Assert.Equal(0x3FC4DFCE3150DAE5UL, Bits(DeterministicMath.SmootherStep(0.3)));
        Assert.Equal(0x3E8F5C29U, BitConverter.SingleToUInt32Bits(DeterministicMath.Lerp(0.1f, 0.7f, 0.3f)));
        Assert.Equal(0x3E5D2F1CU, BitConverter.SingleToUInt32Bits(DeterministicMath.SmoothStep(0.3f)));
        Assert.Equal(0x3E26FE73U, BitConverter.SingleToUInt32Bits(DeterministicMath.SmootherStep(0.3f)));
    }

    [Fact]
    public void FunctionsAreCloseToThoseOfThePlatform()
    {
        // Each side is off by about one unit in the last place at most.
        var random = new Random(1);
        for (int i = 0; i < 100_000; i++)
        {
            double angle = Scaled(random, -30, 60);
            AssertClose(Math.Sin(angle), DeterministicMath.Sin(angle));
            AssertClose(Math.Cos(angle), DeterministicMath.Cos(angle));

            double power = (random.NextDouble() * 1400) - 700;
            AssertClose(Math.Exp(power), DeterministicMath.Exp(power));

            double number = Math.Abs(Scaled(random, -1022, 1023));
            AssertClose(Math.Log(number), DeterministicMath.Log(number));

            double nearOne = 1 + Scaled(random, -40, -2);
            AssertClose(Math.Log(nearOne), DeterministicMath.Log(nearOne));
            AssertClose(Math.Pow(nearOne, angle % 1000), DeterministicMath.Pow(nearOne, angle % 1000));

            double small = Math.Abs(Scaled(random, -6, 6));
            double exponent = Scaled(random, -4, 5);
            AssertClose(Math.Pow(small, exponent), DeterministicMath.Pow(small, exponent));
        }
    }

    [Fact]
    public void SingleFunctionsRoundTheDoubleResult()
    {
        var random = new Random(2);
        for (int i = 0; i < 10_000; i++)
        {
            float x = (float)Scaled(random, -20, 6);
            float positive = Math.Abs(x);
            Assert.Equal((float)DeterministicMath.Sin((double)x), DeterministicMath.Sin(x));
            Assert.Equal((float)DeterministicMath.Cos((double)x), DeterministicMath.Cos(x));
            Assert.Equal((float)DeterministicMath.Exp((double)x), DeterministicMath.Exp(x));
            Assert.Equal((float)DeterministicMath.Log((double)positive), DeterministicMath.Log(positive));
            Assert.Equal((float)DeterministicMath.Pow((double)positive, 1.5), DeterministicMath.Pow(positive, 1.5f));
        }
    }

    [Fact]
    public void PowerFollowsTheSpecialCasesOfThePlatform()
    {
        double[] values =
        [
            0, -0.0, 1, -1, 0.5, -0.5, 2, -2, 3, -3, 1e-300, 1e300, -1e300, 9007199254740991, 9007199254740992, double.Epsilon, double.MaxValue,
            double.PositiveInfinity, double.NegativeInfinity, double.NaN,
        ];
        foreach (double x in values)
        {
            foreach (double y in values)
            {
                double expected = Math.Pow(x, y);
                double actual = DeterministicMath.Pow(x, y);
                if (double.IsFinite(expected) && expected != 0)
                {
                    AssertClose(expected, actual);
                }
                else
                {
                    Assert.Equal(expected, actual);
                    Assert.True(double.IsNaN(expected) || double.IsNegative(expected) == double.IsNegative(actual), $"{x}^{y} has the wrong sign.");
                }
            }
        }
    }

    [Fact]
    public void FunctionsKeepTheirSpecialValues()
    {
        Assert.Equal(Bits(-0.0), Bits(DeterministicMath.Sin(-0.0)));
        Assert.Equal(1, DeterministicMath.Cos(0.0));
        Assert.Equal(double.NaN, DeterministicMath.Sin(double.PositiveInfinity));
        Assert.Equal(double.NaN, DeterministicMath.Cos(double.NaN));
        Assert.Equal(1, DeterministicMath.Exp(0.0));
        Assert.Equal(0, DeterministicMath.Exp(double.NegativeInfinity));
        Assert.Equal(double.PositiveInfinity, DeterministicMath.Exp(709.79));
        Assert.True(double.IsFinite(DeterministicMath.Exp(709.78)));
        Assert.Equal(double.Epsilon, DeterministicMath.Exp(-745.13));
        Assert.Equal(double.NaN, DeterministicMath.Exp(double.NaN));
        Assert.Equal(0, DeterministicMath.Log(1.0));
        Assert.Equal(double.NegativeInfinity, DeterministicMath.Log(0.0));
        Assert.Equal(double.PositiveInfinity, DeterministicMath.Log(double.PositiveInfinity));
        Assert.Equal(double.NaN, DeterministicMath.Log(-1.0));
    }

    [Fact]
    public void InterpolationsReachTheirEnds()
    {
        Assert.Equal(0.1, DeterministicMath.Lerp(0.1, 1e20, 0));
        Assert.Equal(0.1, DeterministicMath.Lerp(1e20, 0.1, 1));
        Assert.Equal(3, DeterministicMath.Lerp(2f, 4f, 0.5f));
        Assert.Equal(6, DeterministicMath.Lerp(2.0, 4.0, 2.0));
        foreach (Func<double, double> step in new Func<double, double>[] { DeterministicMath.SmoothStep, DeterministicMath.SmootherStep })
        {
            Assert.Equal(0, step(-1));
            Assert.Equal(0, step(0));
            Assert.Equal(0.5, step(0.5));
            Assert.Equal(1, step(1));
            Assert.Equal(1, step(2));
            Assert.InRange(step(0.001), 0, 0.0001);
            Assert.InRange(step(0.999), 0.9999, 1);
        }

        Assert.Equal(0.15625f, DeterministicMath.SmoothStep(0.25f));
        Assert.Equal(0.103515625f, DeterministicMath.SmootherStep(0.25f));
    }

    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);

    private static double Scaled(Random random, int minExponent, int maxExponent) =>
        Math.ScaleB(1 + random.NextDouble(), random.Next(minExponent, maxExponent)) * ((random.Next(2) * 2) - 1);

    private static void AssertClose(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= (Math.Abs(expected) * Math.ScaleB(1, -51)) + (2 * double.Epsilon), $"{actual:R}, not {expected:R}");
}
