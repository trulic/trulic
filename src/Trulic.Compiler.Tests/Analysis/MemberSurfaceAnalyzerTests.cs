using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class MemberSurfaceAnalyzerTests
{
    [Theory]
    [InlineData("return e.At.LocalDateTime.Hour;", "LocalDateTime", 6)]
    public void HostMembers_AreRejectedAtTheFirstUndeclaredHop(
        string expression, string member, int line)
    {
        var source = $$"""
                module Test.MemberSurface
                shape Event { At: Instant }
                pure Read(e: Event): Integer {
                  let padding = 0;
                  let morePadding = 0;
                  {{expression}}
                }
                """;

        var errors = Analyze(source);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2123");
        Assert.Contains($"'{member}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(line, error.Location.Line);
        Assert.Equal(15, error.Location.Column);
    }

    [Theory]
    [InlineData("ToUpper", "toUpper")]
    [InlineData("GetHashCode", null)]
    public void UnknownHostCalls_KeepTheUndefinedReferenceDiagnostic(
        string member, string? suggestion)
    {
        var errors = Analyze($$"""
            module Test.MemberSurface
            pure Read(s: String): String {
              return s.{{member}}();
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains($"'{member}'", error.Message, StringComparison.Ordinal);
        if (suggestion is not null)
            Assert.Contains($"'{suggestion}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(errors, d => d.Code == "TRULIC2123");
    }

    [Fact]
    public void ExecutableAndMetadataRoots_RejectEveryUndeclaredMember()
    {
        var errors = Analyze("""
            module Test.MemberRoots

            tag Note { Value: Integer }

            shape Item {
              @Note(Value: "x".HostLength)
              Name: String

              example Bad {
                Name: "x".HostText
              }
            }

            pure Read(s: String): String
              verify "closed" {
                ("x".HostLength) == 0
              }
            {
              return s.HostText;
            }
            """);

        var members = errors
            .Where(d => d.Code == "TRULIC2123")
            .Select(d => d.Message)
            .ToList();
        Assert.Equal(4, members.Count);
        Assert.Equal(2, members.Count(message => message.Contains("'HostLength'", StringComparison.Ordinal)));
        Assert.Equal(2, members.Count(message => message.Contains("'HostText'", StringComparison.Ordinal)));
    }

    [Fact]
    public void QuantifiedRoots_RejectEveryUndeclaredMember()
    {
        var errors = Analyze("""
            module Test.MemberClaims

            pure Read(): Integer
              proof "proof" forall (x) {
                (x.ProofHost) == 0
              }
              conjecture "conjecture" forall (x) {
                (x.ConjectureHost) == 0
              }
            {
              return 0;
            }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .OrderBy(message => message, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(2, members.Count);
        Assert.Contains("'ConjectureHost'", members[0], StringComparison.Ordinal);
        Assert.Contains("'ProofHost'", members[1], StringComparison.Ordinal);
    }

    [Fact]
    public void LambdaAndPatternBindings_UseTheirDeclaredTypes()
    {
        var errors = Analyze("""
            module Test.MemberBindings

            shape Item { Name: String }

            pure Names(items: List<Item>): List<String> {
              return items.map(item => item.Name);
            }

            pure Read(item: Option<Item>): String {
              return match item {
                Some(value) => value.Name
                None => ""
              };
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void ProjectionState_UsesItsDeclaredInitFields()
    {
        var errors = Analyze("""
            module Test.MemberProjection
            union Event { Added(Amount: Integer) }
            projection Counter handles Event {
              init { Total: 0 }
              when Added(evt) {
                return state with { Total: state.Total + evt.Amount };
              }
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void SeparateUndeclaredMembers_AreAllReported()
    {
        var errors = Analyze("""
            module Test.MemberAggregation
            pure Read(left: String, right: String): String {
              let a = left.HostOne;
              return right.HostTwo;
            }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .ToList();
        Assert.Equal(2, members.Count);
        Assert.Single(members, message => message.Contains("'HostOne'", StringComparison.Ordinal));
        Assert.Single(members, message => message.Contains("'HostTwo'", StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredFields_Intrinsics_AndResolvedFunctionsRemainLegal()
    {
        var errors = Analyze("""
            module Test.MemberSurface

            shape Inner { Name: String }
            shape Outer { Inner: Inner }

            pure Normalize(s: String): String { return s.toUpper(Locale.Invariant); }
            pure Read(o: Outer): String {
              return o.Inner.Name.Normalize().text;
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == "TRULIC2123");
    }

    [Fact]
    public void QualifiedValuePath_RejectsTheFirstUndeclaredHop()
    {
        var errors = Analyze("""
            module Test.MemberSurface
            shape Event { At: Instant }
            pure Read(e: Event): Integer {
              return e.At.LocalDateTime.Hour;
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UntypedBinder_DoesNotOpenMemberPassthrough()
    {
        var errors = Analyze("""
            module Test.MemberSurface
            pure Read(): Integer
              proof "closed" forall (x) {
                (x.HostValue) == 0
              }
            {
              return 0;
            }
            """);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2123");
        Assert.Contains("'HostValue'", error.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }
}
