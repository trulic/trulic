using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A member written without its error takes the error of the slot it fills,
/// as any bare variant takes its slot's union (language reference §3.15.4,
/// §4.2). A function's or an extern's <c>rejects</c> clause is the slot of
/// its checks and of each <c>reject</c> in its body. A transitions block
/// declares no error type, so a bare member in a command's check, its
/// <c>otherwise</c> or a fact's check names none (TRULIC2095). A constrained
/// alias's or a record's own check declares its bare names instead, so there
/// the clash with a member of a declared error is TRULIC2003. The end-to-end
/// run of the legal cells, and the clause shapes, are <c>BareRejectionHeadGridTests</c>.
/// </summary>
public class BareRejectionMemberTests
{
    /// <summary>The slot errors, excluding obligations from templates
    /// that exercise one member of a whole error.</summary>
    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification
                    or DiagnosticCodes.DeadContractMember))
            .ToList();

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var position in RejectionPositions.Names)
            foreach (var form in new[] { "Zero", "Neg(0)", "Range { Lo: 0, Hi: 1 }" })
                cells.Add(position, form);
        return cells;
    }

    /// <summary>The code a position gives a bare member, or null where its
    /// slot resolves it.</summary>
    private static string? CodeAt(string position) => position switch
    {
        "function check" or "reject statement" => null,
        "alias check" or "shape check" => DiagnosticCodes.DuplicateDeclaration,
        _ => DiagnosticCodes.ProjectionRejectionWithoutContract,
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void ABareMember_ResolvesInItsSlot_OrIsOneErrorAtTheMember(string position, string form)
    {
        var errors = Errors(RejectionPositions.Module(position, form));
        if (CodeAt(position) is not { } code)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(code, error.Code);
        Assert.Equal(RejectionPositions.LocationOf(position, form), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A member with fields written bare and without them is no
    /// value in its slot either (TRULIC2157, the payload rule). The message
    /// names the member as its slot resolved it.</summary>
    [Theory]
    [InlineData("function check")]
    [InlineData("reject statement")]
    public void ABareMemberWithFields_OwesItsPayloadInItsSlot(string position)
    {
        var error = Assert.Single(Errors(RejectionPositions.Module(position, "Range")));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal("`E.Range` carries a payload, so it is no value on its own: write `E.Range { Lo: …, Hi: … }`", error.Message);
        Assert.Equal(RejectionPositions.LocationOf(position, "Range"), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ABareMemberInATransition_NamesTheTypeToWrite()
    {
        var error = Assert.Single(Errors(RejectionPositions.Module("arrow check", "Zero")));
        Assert.Equal(
            "transition 'Go' rejects 'Zero', which names no error type; a member of a declared error is written with its type",
            error.Message);
        Assert.Equal("write `E.Zero`", error.Help);
    }

    /// <summary>Two visible errors declare the member: the slot decides, so
    /// the clause's error is taken and nothing is ambiguous. Where there is
    /// no slot, the member still names no error type.</summary>
    [Theory]
    [InlineData("function check", null)]
    [InlineData("reject statement", null)]
    [InlineData("arrow check", DiagnosticCodes.ProjectionRejectionWithoutContract)]
    public void TwoErrorsDeclaringTheMember_TheSlotDecides(string position, string? code)
    {
        var source = RejectionPositions.Module(position, "Zero") + """

            error Other {
              Zero
            }
            """;
        var errors = Errors(source);
        if (code is null)
            Assert.Empty(errors);
        else
            Assert.Equal(code, Assert.Single(errors).Code);
    }

    public static TheoryData<string, string> TransitionCells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var position in new[] { "arrow check", "otherwise", "decorating check", "fact check" })
            foreach (var name in new[] { "OutOfRange", "NotAllowed", "Nope" })
                cells.Add(position, name);
        return cells;
    }

    /// <summary>A transition refuses every bare form, as a fact does
    /// (TRULIC2095): an alias's own rejection, the block's
    /// <c>NotAllowed</c>, and a name nothing declares reach the host as bare
    /// names otherwise.</summary>
    [Theory]
    [MemberData(nameof(TransitionCells))]
    public void ATransition_RefusesEveryBareForm(string position, string name)
    {
        var source = RejectionPositions.Module(position, name) + """

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              verify "w" {
                (1) == 1
                (-1) rejects OutOfRange
              }
            """;
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.ProjectionRejectionWithoutContract, error.Code);
        Assert.Equal(RejectionPositions.LocationOf(position, name), (error.Location.Line, error.Location.Column));
    }

    /// <summary>The help writes each declared error that has the member, and
    /// the general fix where none has.</summary>
    [Theory]
    [InlineData("", "write `E.Zero`")]
    [InlineData("error Other { Zero }", "write one of `E.Zero`, `Other.Zero`")]
    public void ATransitionsHelp_NamesEachErrorThatDeclaresTheMember(string other, string help)
    {
        var source = RejectionPositions.Module("arrow check", "Zero") + "\n\n" + other + "\n";
        Assert.Equal(help, Assert.Single(Errors(source)).Help);
    }

    [Fact]
    public void ATransitionsHelp_WithNoDeclaringError_NamesTheFix()
    {
        var error = Assert.Single(Errors(RejectionPositions.Module("arrow check", "Nope")));
        Assert.Equal("name the error the member belongs to, `rejects SomeError.Nope`, or drop the check", error.Help);
    }

    [Theory]
    [MemberData(nameof(RejectionPositions.All), MemberType = typeof(RejectionPositions))]
    public void AQualifiedMember_IsNoBareMember(string position)
    {
        var codes = Errors(RejectionPositions.Module(position, "E.Zero")).Select(d => d.Code);
        Assert.DoesNotContain(DiagnosticCodes.ProjectionRejectionWithoutContract, codes);
        Assert.DoesNotContain(DiagnosticCodes.DuplicateDeclaration, codes);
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

    /// <summary>
    /// A qualified owner the qualifier does not bring in is no error type: the
    /// head says so, at the head, and names the import that would (D-R20).
    /// </summary>
    [Fact]
    public void AQualifiedOwnerNoImportBringsIn_IsUndefinedAtTheHead()
    {
        var errors = Errors("""
            module Probe.Use

            error E {
              Zero
            }

            pure F(a: Integer): Integer
              rejects E
              check a >= 0 rejects Nope.Zero
              verify "f" {
                (1) == 1
                (2) == 2
              }
            { return a; }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndefinedType, error.Code);
        Assert.Equal((9, 24), (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// <c>Unexpected</c> is an <c>ExternFault</c> member only where a rejection
    /// is written; a body value of that name builds no type (D-R25).
    /// </summary>
    [Fact]
    public void ABodyValueNamedForABuiltInMember_IsStillNoType()
    {
        var errors = Errors("""
            module Probe.Use

            shape Box {
              N: Integer
            }

            pure F(a: Integer): Integer
              verify "f" {
                (1) == 1
              }
            {
              let x = Unexpected { Detail: "x" };
              return a;
            }
            """);
        Assert.Contains(errors, e => e.Code == DiagnosticCodes.UndefinedType && e.Message.Contains("'Unexpected'"));
    }

    /// <summary>
    /// A qualified head whose owner does not declare the member names nothing
    /// to raise. Where no clause closes the set — a command's check or
    /// <c>otherwise</c>, a decorating block's, an alias's or a record's check —
    /// the head is judged on its own (D-R26): TRULIC3004 at the head, where it
    /// reached the host before. Under a clause the closed set reports it.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionNames))]
    public void AQualifiedHeadOfAMemberItsOwnerLacks_IsOneErrorAtTheHead(string position)
    {
        var error = Assert.Single(Errors(RejectionPositions.Module(position, "E.Nope")));
        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, error.Code);
        Assert.Equal(RejectionPositions.LocationOf(position, "E.Nope"), (error.Location.Line, error.Location.Column));
    }

    public static TheoryData<string> PositionNames() =>
        new("arrow check", "otherwise", "decorating check", "alias check", "shape check");
}
