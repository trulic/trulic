using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ReservedVariantNameAnalyzer"/> (#402): a union or error
/// variant named <c>Variants</c> collides with the compiler-generated
/// backing-record holder, so it is rejected with a located TRULIC2058
/// diagnostic instead of emitting C# that fails to compile.
/// </summary>
public class ReservedVariantNameAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src) =>
        ReservedVariantNameAnalyzer.Analyze(TrulicParser.Parse(src));

    [Fact]
    public void Flags_UnionVariantNamedVariants()
    {
        var d = Analyze("""
            module T

            union Shape {
              Circle
              Variants
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Variants", hit.Message);
        Assert.Contains("Shape", hit.Message);
        // Location points at the offending variant, not (0,0).
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Flags_ErrorVariantNamedVariants()
    {
        var d = Analyze("""
            module T

            error PayError {
              Declined
              Variants(Reason: String)
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, hit.Code);
        Assert.Contains("PayError", hit.Message);
    }

    [Fact]
    public void Allows_OtherVariantNames()
    {
        var d = Analyze("""
            module T

            union Shape {
              Circle
              Square(Side: Integer)
            }

            error PayError {
              Declined
            }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Flags_UnionVariantNamedAfterItsOwnUnion()
    {
        // #502: `union Foo { Foo }` — the nested backing record and static
        // factory member both collide with the enclosing generated type.
        var d = Analyze("""
            module T

            union Foo {
              Foo
              Bar
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.SelfNamedVariant, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Foo", hit.Message);
        Assert.Contains("union", hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Flags_ErrorVariantNamedAfterItsOwnError()
    {
        var d = Analyze("""
            module T

            error PayError {
              Declined
              PayError(Reason: String)
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.SelfNamedVariant, hit.Code);
        Assert.Contains("PayError", hit.Message);
        Assert.Contains("error", hit.Message);
    }

    [Fact]
    public void Reports_EverySelfNamedVariant_NotJustTheFirst()
    {
        var d = Analyze("""
            module T

            union Foo {
              Foo
            }

            error Bar {
              Bar
            }
            """);

        Assert.Equal(2, d.Count);
        Assert.All(d, x => Assert.Equal(DiagnosticCodes.SelfNamedVariant, x.Code));
    }

    [Fact]
    public void Allows_VariantNamedAfterADifferentUnion()
    {
        // Only the *own* union name collides; reusing another union's name is
        // fine in the generated C# (distinct enclosing types).
        var d = Analyze("""
            module T

            union Foo {
              Bar
            }

            union Bar {
              Baz
            }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Allows_NameContainingButNotEqualToVariants()
    {
        // Only the exact generated holder name `Variants` collides; a distinct
        // name that merely contains it emits its own member and is left alone.
        var d = Analyze("""
            module T

            union Shape {
              VariantsExtra
            }
            """);

        Assert.Empty(d);
    }
}
