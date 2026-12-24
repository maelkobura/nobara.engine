// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Reflection;

namespace Nobara.Analyzers.Tests;

public sealed class DeterministicMathAnalyzerTests
{
    private const string Usings = """
        using System; using System.Numerics; using System.Runtime.Intrinsics; using System.Runtime.Intrinsics.X86; using System.Runtime.Intrinsics.Arm;

        """;

    private const string Mark = "[assembly: Nobara.Core.DeterministicGeneration]\n";

    private static void Verify(string body) =>
        AnalyzerVerifier.Verify(new DeterministicMathAnalyzer(), Usings + Mark + "public static class Relief { " + body + " }");

    [Theory]
    [InlineData("Math.Sin(x)", "'DeterministicMath.Sin'")]
    [InlineData("Math.Cos(x)", "'DeterministicMath.Cos'")]
    [InlineData("Math.Tan(x)", "'DeterministicMath.Sin' and 'DeterministicMath.Cos'")]
    [InlineData("Math.Exp(x)", "'DeterministicMath.Exp'")]
    [InlineData("Math.Log2(x)", "'DeterministicMath.Log'")]
    [InlineData("Math.Pow(x, 2)", "'DeterministicMath.Pow'")]
    [InlineData("Math.Cbrt(x)", "'DeterministicMath.Pow'")]
    [InlineData("Math.Atan2(x, x)", "basic operations or 'DeterministicMath'")]
    [InlineData("Math.Round(x, 2)", "a rounding to an integer")]
    [InlineData("Math.FusedMultiplyAdd(x, x, x)", "a multiplication followed by an addition")]
    [InlineData("Math.ReciprocalEstimate(x)", "a division")]
    [InlineData("Math.ReciprocalSqrtEstimate(x)", "a division by the square root")]
    [InlineData("MathF.Sin((float)x)", "'DeterministicMath.Sin'")]
    [InlineData("double.Sin(x)", "'DeterministicMath.Sin'")]
    [InlineData("double.Lerp(x, x, x)", "'DeterministicMath.Lerp'")]
    [InlineData("double.MultiplyAddEstimate(x, x, x)", "a multiplication followed by an addition")]
    [InlineData("double.MaxNative(x, x)", "'Max'")]
    [InlineData("double.Round(x, 2)", "a rounding to an integer")]
    [InlineData("(double)Half.Exp((Half)x)", "'DeterministicMath.Exp'")]
    [InlineData("new Complex(x, 1).Phase", "basic operations or 'DeterministicMath'")]
    [InlineData("new Complex(x, 1).Magnitude", "basic operations or 'DeterministicMath'")]
    [InlineData("BigInteger.Log(new BigInteger(3))", "'DeterministicMath.Log'")]
    public void Reports_functions_that_are_not_exact_and_names_their_replacement(string expression, string replacement)
    {
        var diagnostic = Assert.Single(AnalyzerVerifier.Run(
            new DeterministicMathAnalyzer(),
            Usings + Mark + $"public static class Relief {{ public static double Of(double x) => {expression}; }}"));

        Assert.Equal("NOB701", diagnostic.Id);
        Assert.EndsWith($"can give another result on another processor; use {replacement} instead", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_basic_operations_and_the_exact_members_of_Math()
    {
        Verify("""
            public static double Of(double a, double b, float c, int d)
            {
                double x = ((a * b) + c - (a / b)) % 3.0;
                x += Math.Sqrt(Math.Abs(x)) + Math.Floor(a) + Math.Ceiling(a) + Math.Truncate(a) + Math.PI;
                x += Math.Min(a, b) + Math.Max(a, b) + Math.MinMagnitude(a, b) + Math.MaxMagnitude(a, b) + Math.Clamp(a, 0, 1) + Math.Sign(a);
                x += Math.Round(a) + Math.Round(a, MidpointRounding.AwayFromZero) + Math.CopySign(a, b) + Math.IEEERemainder(a, b);
                x += Math.ScaleB(a, d) + Math.ILogB(a) + Math.BitIncrement(a) + Math.BitDecrement(a) + MathF.Sqrt(c) + MathF.Floor(c);
                x += double.Sqrt(b) + float.Floor(c) + double.Max(a, b) + Math.Max(d, 2) + Math.DivRem(d, 3, out int rest) + rest + int.Log2(7) + BitOperations.Log2(9u);
                return x + (int)a + (long)b;
            }
            """);
    }

    [Fact]
    public void Accepts_decimal_and_Half_whose_operations_are_exact()
    {
        Verify("""
            public static decimal Price(decimal a, decimal b) => Math.Round((a * b) + (a / b), 2) + decimal.Floor(a) + (decimal)1.5;
            public static Half Small(Half a, Half b) => Half.Sqrt((a * b) + a - b) / Half.Max(a, b);
            """);
    }

    [Fact]
    public void Lists_only_members_that_Math_has()
    {
        HashSet<string> members = typeof(Math).GetMethods(BindingFlags.Public | BindingFlags.Static).Select(method => method.Name).ToHashSet();
        Assert.Subset(members, DeterministicMathAnalyzer.ExactMath.ToHashSet());
    }

    [Fact]
    public void Reports_method_groups_static_imports_initializers_and_generic_math()
    {
        AnalyzerVerifier.Verify(new DeterministicMathAnalyzer(), "using System; using System.Numerics; using static System.Math;\n" + Mark + """
            public sealed class Relief
            {
                private readonly Func<double, double> _wave = {|NOB701:Math.Sin|};
                private readonly double _slope = {|NOB701:Cos(0.5)|};
                public double Slope => _slope + _wave(1);
                public static T Of<T>(T x) where T : ITrigonometricFunctions<T> => {|NOB701:T.Sin(x)|};
                public static T Largest<T>(T a, T b) where T : INumber<T> => T.Max(a, b) + T.Abs(a);
                public static string Name => nameof(Math.Sin);
            }
            """);
    }

    [Fact]
    public void Reports_vector_operations_that_may_be_fused_or_approximated()
    {
        Verify("""
            public static void Of(Vector3 a, Vector3 b, Vector4 c, Matrix4x4 m, Quaternion q, Vector128<float> v)
            {
                a = {|NOB701:Vector3.Lerp(a, b, 0.5f)|};
                a = {|NOB701:Vector3.Transform(a, m)|};
                a = {|NOB701:Vector3.Cross(a, b)|};
                a = {|NOB701:Vector3.Reflect(a, b)|};
                c = {|NOB701:Vector4.Sin(c)|};
                m = {|NOB701:m * m|};
                {|NOB701:m *= m|};
                q = {|NOB701:Quaternion.Slerp(q, q, 0.5f)|};
                v = {|NOB701:Vector128.MultiplyAddEstimate(v, v, v)|};
                v = {|NOB701:Vector128.FusedMultiplyAdd(v, v, v)|};
                v = {|NOB701:Vector128.MinNative(v, v)|};
            }
            """);
    }

    [Fact]
    public void Accepts_vector_operations_that_work_element_by_element()
    {
        Verify("""
            public static Vector3 Of(Vector3 a, Vector3 b) => Vector3.Max((a * b) + new Vector3(1, 2, 3), Vector3.SquareRoot(Vector3.Abs(a / 2f))) - Vector3.UnitX;
            public static Vector128<float> Of(Vector128<float> a) => Vector128.Floor((a * a) + Vector128.Create(1f)) - Vector128.Sqrt(a);
            public static float Of(Matrix4x4 m) => m.M11 + Matrix4x4.Identity.M22 + new Quaternion(1, 2, 3, 4).X;
            """);
    }

    [Fact]
    public void Reports_fused_and_estimated_instructions_but_not_those_on_integers()
    {
        Verify("""
            public static void Of(Vector128<float> f, Vector128<double> d, Vector128<short> s, Vector64<int> i, Vector128<int> w)
            {
                f = {|NOB701:Fma.MultiplyAdd(f, f, f)|};
                d = {|NOB701:Fma.MultiplySubtractNegated(d, d, d)|};
                f = {|NOB701:Sse.Reciprocal(f)|};
                f = {|NOB701:Sse.ReciprocalSqrt(f)|};
                f = {|NOB701:AdvSimd.FusedMultiplyAdd(f, f, f)|};
                f = {|NOB701:AdvSimd.ReciprocalEstimate(f)|};
                w = Sse2.MultiplyAddAdjacent(s, s);
                i = AdvSimd.MultiplyAdd(i, i, i);
                f = Sse.Add(f, f);
                if (Fma.IsSupported) f = Sse.Multiply(f, f);
            }
            """);
    }

    [Fact]
    public void Reports_the_width_of_Vector_and_reductions()
    {
        Verify("""
            public static float Of(ReadOnlySpan<float> x, Vector3 a)
            {
                float sum = 0;
                for (int i = 0; i + {|NOB702:Vector<float>.Count|} <= x.Length; i += {|NOB702:Vector<float>.Count|})
                {
                    sum += {|NOB702:Vector.Sum(new Vector<float>(x.Slice(i)))|};
                }

                sum += {|NOB702:Vector.Dot(Vector<int>.One, Vector<int>.One)|};
                sum += {|NOB702:Vector3.Dot(a, a)|} + {|NOB702:a.Length()|} + {|NOB702:Vector3.Distance(a, a)|} + {|NOB702:Vector3.Normalize(a)|}.X;
                return sum + {|NOB702:Vector128.Sum(Vector128<float>.One)|} + {|NOB702:Vector256.Dot(Vector256<float>.One, Vector256<float>.One)|};
            }

            public static T Of<T>(Vector128<T> x) => {|NOB702:Vector128.Sum(x)|};
            """);
    }

    [Fact]
    public void Accepts_the_reduction_of_integers_and_the_count_of_a_fixed_width()
    {
        Verify("public static int Of(Vector128<int> x) => Vector128.Sum(x) + Vector128.Dot(x, x) + Vector128<int>.Count;");
    }

    [Fact]
    public void Ignores_assemblies_that_are_not_marked()
    {
        AnalyzerVerifier.Verify(new DeterministicMathAnalyzer(), Usings + "public static class Relief { public static double Of(double x) => Math.Sin(x) + Vector<float>.Count; }");
    }
}
