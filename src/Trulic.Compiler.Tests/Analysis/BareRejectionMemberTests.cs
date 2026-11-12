using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A position that writes a rejection names a member of a declared error with
/// its type (language reference §4.2): <c>rejects E.Zero</c>. Written bare,
/// the member names no error type (TRULIC2095), where the emitted C# named an
/// identifier nothing declares. A constrained alias's or a record's own check
/// declares its bare names instead, so there the clash with the member is
/// TRULIC2003. A bare name an alias declares stays legal, and so does a bare
/// member in a row, which builds nothing (§6.1.3).
/// </summary>
public class BareRejectionMemberTests
{
    /// <summary>The errors, less the rows a position owes: each template's
    /// rows name one member, whatever member the position writes.</summary>
    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .ToList();

    /// <summary>The code each position gives a bare member: an alias's and a
    /// shape's check declare their bare names.</summary>
    private static string CodeAt(string position) =>
        position is "alias check" or "shape check"
            ? DiagnosticCodes.DuplicateDeclaration
            : DiagnosticCodes.ProjectionRejectionWithoutContract;

    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void ABareMemberOfADeclaredError_IsOneErrorAtTheMember(string position)
    {
        // A member with fields reports the bare spelling alone, not its
        // payload as well (TRULIC2157): naming the type comes first.
        foreach (var member in new[] { "Zero", "Range", "Neg(0)" })
        {
            var error = Assert.Single(Errors(RejectionPositions.Module(position, member)));
            Assert.Equal(CodeAt(position), error.Code);
            Assert.Equal(RejectionPositions.LocationOf(position, member), (error.Location.Line, error.Location.Column));
        }
    }

    /// <summary>A bare record literal is built in the error a function's
    /// <c>rejects</c> clause declares (#535), so it stays legal there. A
    /// transitions block's channel is the one its checks name, so a bare
    /// literal names no error type there either.</summary>
    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void ABareRecordLiteral_ResolvesOnlyUnderADeclaredClause(string position)
    {
        const string member = "Range { Lo: 0, Hi: 1 }";
        var errors = Errors(RejectionPositions.Module(position, member));
        if (position is "function check" or "reject statement")
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(CodeAt(position), error.Code);
        Assert.Equal(RejectionPositions.LocationOf(position, member), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void AQualifiedMember_IsNoBareMember(string position)
    {
        var codes = Errors(RejectionPositions.Module(position, "E.Zero")).Select(d => d.Code);
        Assert.DoesNotContain(DiagnosticCodes.ProjectionRejectionWithoutContract, codes);
        Assert.DoesNotContain(DiagnosticCodes.DuplicateDeclaration, codes);
    }

    [Fact]
    public void ABareMemberInAFunctionCheck_NamesTheTypeToWrite()
    {
        var error = Assert.Single(Errors(RejectionPositions.Module("function check", "Zero")));
        Assert.Equal(
            "function 'F' rejects 'Zero', which names no error type; a member of a declared error is written with its type",
            error.Message);
        Assert.Equal("write `E.Zero`", error.Help);
    }

    [Fact]
    public void ABareMemberInAnExternCheck_IsRefused()
    {
        var error = Assert.Single(Errors("""
            extern module Test.Rejection impl "Rejection.impl.cs"

            error E {
              Zero
            }

            public extern F(a: Integer): Result<Integer, E>
              check a >= 0 rejects Zero
              verify "vector" {
                (1) == 1
              }
            """));
        Assert.Equal(DiagnosticCodes.ProjectionRejectionWithoutContract, error.Code);
        Assert.Equal((8, 24), (error.Location.Line, error.Location.Column));
    }

    /// <summary>The bare name of an alias's rejection names that rejection,
    /// in a check, a <c>reject</c> and a row alike (#751).</summary>
    [Fact]
    public void ABareAliasRejection_StaysLegal()
    {
        Assert.Empty(Errors("""
            module Test.Rejection

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              verify "w" {
                (1) == 1
                (-1) rejects OutOfRange
              }

            pure Checked(a: Integer): Integer
              rejects WireId.OutOfRange
              check a >= 0 rejects OutOfRange
              verify "c" {
                (1) == 1
                (2) == 2
                (-1) rejects OutOfRange
              }
            { return a; }

            pure Raised(a: Integer): Integer
              rejects WireId.OutOfRange
              verify "r" {
                (1) == 1
                (2) == 2
                (-1) rejects OutOfRange
              }
            {
              if (a < 0) {
                reject OutOfRange;
              }
              return a;
            }
            """));
    }
}
