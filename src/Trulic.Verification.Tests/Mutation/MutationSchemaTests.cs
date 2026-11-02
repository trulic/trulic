using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// <see cref="MutationSchema"/> over hand-written emitted C#: which variant
/// differences splice, which are refused and why, and that the built schema
/// dispatches each variant id to its own method and id 0 to the baseline.
/// </summary>
public sealed class MutationSchemaTests
{
    private const string Hint = "Probe.g.cs";

    private const string BaselineText = """
        namespace Probe
        {
            /// <summary>value &gt; 0</summary>
            public class Functions
            {
                private static readonly int Seed = Start();

                private static readonly int[] Eager = System.Linq.Enumerable.ToArray(
                    System.Linq.Enumerable.Select(new[] { 1 }, n => Square(n)));

                public static int Start() => Base();

                public static int Base() => 1;

                public static int Square(int n) => n * n;

                private static readonly Holder Held = new();

                private static readonly Rounded Cast = (Rounded)3;

                public static int Halve(int n) => n / 2;

                public static int Clamp(int n) => n < 0 ? 0 : n;

                private static readonly Derived Kid = new();

                private static readonly int Boxed = new Box()[0];

                public static int Triple(int n) => n * 3;

                public static int Decrement(int n) => n - 1;

                public static int Grade(int n)
                {
                    if (n < 10) return 0;
                    return 1;
                }

                public static int Twice(int n) => n * 2;

                public static int ReadSeed() => Seed;

                public static void Fill(ref int n) { n = 1; }

                public static System.Collections.Generic.IEnumerable<int> Items() { yield return 1; }

                public int Instance() => 1;
            }

            public sealed class Holder
            {
                public int Half { get; } = Functions.Halve(4);
            }

            public class Parent
            {
                public int Tripled { get; } = Functions.Triple(1);
            }

            public sealed class Derived : Parent
            {
            }

            public sealed class Box
            {
                public int this[int i] => Functions.Decrement(i);
            }

            public readonly struct Rounded
            {
                public Rounded(int value) { Value = value; }

                public int Value { get; }

                public static explicit operator Rounded(int value) => new(Functions.Clamp(value));
            }

            public static class __TrulicVerificationManifest
            {
                public static readonly System.Func<int, int> Run = n => Functions.Twice(n);
            }
        }
        """;

    private static IReadOnlyList<(string HintName, string SourceText)> Files(string text) => [(Hint, text)];

    private static MutationSchema.Splice? Find(string variant, out MutationSchema.Refusal refusal) =>
        MutationSchema.Find(new MutationSchema.Baseline(Files(BaselineText)), Files(variant), out refusal);

    private static string Edit(params (string From, string To)[] edits) =>
        edits.Aggregate(BaselineText, (text, e) =>
        {
            Assert.Contains(e.From, text, StringComparison.Ordinal);
            return text.Replace(e.From, e.To, StringComparison.Ordinal);
        });

    [Fact]
    public void OneChangedMethod_SplicesThatMethod()
    {
        var splice = Find(Edit(("n < 10", "n <= 10")), out var refusal);

        Assert.Equal(MutationSchema.Refusal.None, refusal);
        var edit = Assert.Single(splice!.Edits);
        Assert.Equal(Hint, edit.HintName);
        Assert.Equal("Probe.Functions.Grade(int)", edit.MethodKey);
    }

    [Fact]
    public void SeveralChangedMethods_SpliceTogether_AndADocCommentChangeIsIgnored()
    {
        var splice = Find(Edit(
            ("n < 10", "n <= 10"),
            ("n * 2", "n + 2"),
            ("value &gt; 0", "value &gt;= 0")), out var refusal);

        Assert.Equal(MutationSchema.Refusal.None, refusal);
        Assert.Equal(
            ["Probe.Functions.Grade(int)", "Probe.Functions.Twice(int)"],
            splice!.Edits.Select(e => e.MethodKey).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("public static int Start() => Base();", "public static int Start() => 2;", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("public static int Base() => 1;", "public static int Base() => 2;", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("n * n", "n + n", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("n / 2", "n * 2", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("n * 3", "n + 3", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("n - 1", "n + 1", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("n < 0 ? 0 : n", "n <= 0 ? 0 : n", nameof(MutationSchema.Refusal.ReachedFromStaticState))]
    [InlineData("private static readonly int Seed = Start();", "private static readonly int Seed = 2;", nameof(MutationSchema.Refusal.OutsideMethods))]
    [InlineData("{ n = 1; }", "{ n = 2; }", nameof(MutationSchema.Refusal.UnsupportedMethod))]
    [InlineData("yield return 1;", "yield return 2;", nameof(MutationSchema.Refusal.UnsupportedMethod))]
    [InlineData("public int Instance() => 1;", "public int Instance() => 2;", nameof(MutationSchema.Refusal.UnsupportedMethod))]
    [InlineData("public static int Twice(int n)", "public static int Thrice(int n)", nameof(MutationSchema.Refusal.MethodSetDiffers))]
    [InlineData("value &gt; 0", "value &gt;= 0", nameof(MutationSchema.Refusal.NoEmittedChange))]
    public void ADifferenceTheSchemaCannotCarry_IsRefusedWithItsReason(string from, string to, string expected)
    {
        Assert.Null(Find(Edit((from, to)), out var refusal));
        Assert.Equal(Enum.Parse<MutationSchema.Refusal>(expected), refusal);
    }

    [Fact]
    public void ABaselineThatAlreadyUsesTheCopyName_IsRefused()
    {
        var taken = Edit(("public static int Twice(int n) => n * 2;",
            "public static int Twice(int n) => n * 2;\n\n        public static int Grade__mv1(object n) => 7;"));

        Assert.Null(MutationSchema.Find(
            new MutationSchema.Baseline(Files(taken)),
            Files(taken.Replace("n < 10", "n <= 10", StringComparison.Ordinal)), out var refusal));
        Assert.Equal(MutationSchema.Refusal.CopyNameInUse, refusal);
    }

    [Fact]
    public void ADifferentFileSet_IsRefused()
    {
        var variant = new List<(string, string)> { (Hint, BaselineText), ("Extra.g.cs", "namespace Extra { }") };

        Assert.Null(MutationSchema.Find(new MutationSchema.Baseline(Files(BaselineText)), variant, out var refusal));
        Assert.Equal(MutationSchema.Refusal.FileSetDiffers, refusal);
    }

    [Fact]
    public void TheBuiltSchema_DispatchesEachIdToItsVariant_AndZeroToTheBaseline()
    {
        var baseline = new MutationSchema.Baseline(Files(BaselineText));
        var lessOrEqual = MutationSchema.Find(baseline, Files(Edit(("n < 10", "n <= 10"))), out _)!;
        var two = MutationSchema.Find(baseline, Files(Edit(("return 0;", "return 2;"))), out _)!;
        var sources = MutationSchema.Build(baseline.Sources, [(1, lessOrEqual), (2, two)]);

        var assembly = Compile(sources);
        var active = assembly.GetType(MutationSchema.SwitchTypeName)!.GetField("Active")!;
        var grade = assembly.GetType("Probe.Functions")!.GetMethod("Grade")!;
        int GradeOf(int variant, int n)
        {
            active.SetValue(null, variant);
            try { return (int)grade.Invoke(null, [n])!; }
            finally { active.SetValue(null, 0); }
        }

        Assert.Equal([0, 1, 1], new[] { GradeOf(0, 5), GradeOf(0, 10), GradeOf(0, 20) });
        Assert.Equal([0, 0, 1], new[] { GradeOf(1, 5), GradeOf(1, 10), GradeOf(1, 20) });
        Assert.Equal([2, 1, 1], new[] { GradeOf(2, 5), GradeOf(2, 10), GradeOf(2, 20) });
    }

    [Fact]
    public void AnExpressionBodiedMethod_DispatchesFromTheBodyItBecomes()
    {
        // The dispatcher turns `=> n * 2` into a block; `return` lost its space, so the schema did not compile.
        var baseline = new MutationSchema.Baseline(Files(BaselineText));
        var plus = MutationSchema.Find(baseline, Files(Edit(("n * 2", "n + 2"))), out _)!;

        var assembly = Compile(MutationSchema.Build(baseline.Sources, [(1, plus)]));
        var active = assembly.GetType(MutationSchema.SwitchTypeName)!.GetField("Active")!;
        var twice = assembly.GetType("Probe.Functions")!.GetMethod("Twice")!;
        int TwiceOf(int variant, int n)
        {
            active.SetValue(null, variant);
            try { return (int)twice.Invoke(null, [n])!; }
            finally { active.SetValue(null, 0); }
        }

        Assert.Equal([10, 7], new[] { TwiceOf(0, 5), TwiceOf(1, 5) });
    }

    [Fact]
    public void AVariantIdOfZero_IsRefused()
    {
        var baseline = new MutationSchema.Baseline(Files(BaselineText));
        var splice = MutationSchema.Find(baseline, Files(Edit(("n < 10", "n <= 10"))), out _)!;

        Assert.Throws<ArgumentException>(() => MutationSchema.Build(baseline.Sources, [(0, splice)]));
    }

    private static Assembly Compile(IEnumerable<(string HintName, string SourceText)> sources)
    {
        var compilation = CSharpCompilation.Create(
            "Schema_" + Guid.NewGuid().ToString("N"),
            sources.Select(s => CSharpSyntaxTree.ParseText(s.SourceText, path: s.HintName)),
            VerificationPipeline.BuildReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return Assembly.Load(pe.ToArray());
    }
}
