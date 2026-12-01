using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A rejection head that writes no owner, crossed by what declares its name,
/// how it is written, and the declaration that writes it (language reference
/// §4.2, "A bare rejection head"). A <c>reject</c> in a function with no
/// <c>rejects</c> clause has no channel, so a bare name or a call to a member
/// is TRULIC3004 at the head; a head written as a call on a value
/// (<c>n.Worse()</c>) is that call, and where no function answers it, it is
/// TRULIC2002, as the same call in a body is. Each cell states every error the
/// build reports, at its line and column, and a cell that builds runs its rows.
/// The forms written with their owner, braced, or as a value are the controls
/// below the grid.
/// <para>
/// The axes are hand-kept, not derived: an owner kind, a spelling or a
/// declaration the language adds is not crossed until a row names it. The
/// private owners are <c>RejectionOwnerSiteGridTests</c>'.
/// </para>
/// </summary>
public sealed class ClauseFreeRejectionHeadGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-clause-free-head-" + Guid.NewGuid().ToString("N"));

    public ClauseFreeRejectionHeadGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string AliasCode = """
        type Code: Integer
          check value > 0 rejects Worse
          verify "code" {
            (1) == 1
            (0) rejects Worse
          }
        """;

    /// <summary>What declares <c>Worse</c>: its declarations, the library
    /// that declares them where they are imported, and the clause that carries
    /// it, or <c>Other</c> where no clause can.</summary>
    private sealed record Owner(string Name, string Declarations, bool Imported, string Clause, string Row);

    private const string UnionCase = "union case";
    private const string ErrorCase = "error case";
    private const string LocalAlias = "local alias";
    private const string ImportedAlias = "imported public alias";
    private const string Record = "record";
    private const string NoOwner = "none";
    private const string Function = "function";

    private static readonly Owner[] Owners =
    [
        new(UnionCase, "union Mood {\n  Calm\n  Worse\n}\n", false, "Other", "Other.Spare"),
        new(ErrorCase, "error E {\n  Worse\n}\n", false, "E", "E.Worse"),
        new(LocalAlias, AliasCode, false, "Code.Worse", "Code.Worse"),
        new(ImportedAlias, AliasCode, true, "Code.Worse", "Code.Worse"),
        new(Record, """
            shape Account {
              Balance: Integer
              check Balance >= 0 rejects Worse
            }

            pure Open(b: Integer): Integer
              rejects Account.Worse
              verify "open" {
                (1) == 1
                (-1) rejects Account.Worse
              }
            {
              return Account { Balance: b }.Balance;
            }
            """, false, "Account.Worse", "Account.Worse"),
        new(NoOwner, "", false, "Other", "Other.Spare"),
        new(Function, """
            pure Worse(x: Integer): String
              verify "w" {
                (1) == "custom"
              }
            {
              return "custom";
            }
            """, false, "Other", "Other.Spare"),
    ];

    private const string Bare = "bare";
    private const string Message = "message";
    private const string Ufcs = "call on a value";
    private const string Call = "call";
    private static readonly string[] Heads = [Bare, Message, Ufcs, Call];

    private const string NoClauseCheck = "check, no clause";
    private const string NoClauseReject = "reject, no clause";
    private const string ClauseCheck = "check under a clause";
    private const string ClauseReject = "reject under a clause";
    private const string Transition = "command check";
    private const string Fact = "fact check";
    private static readonly string[] Shapes = [NoClauseCheck, NoClauseReject, ClauseCheck, ClauseReject, Transition, Fact];

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var owner in Owners)
            foreach (var head in Heads)
                foreach (var shape in Shapes)
                    cells.Add(owner.Name, head, shape);
        return cells;
    }

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(7, Owners.Length);
        Assert.Equal(4, Heads.Length);
        Assert.Equal(6, Shapes.Length);
        Assert.Equal(7 * 4 * 6, Cells().Count);
    }

    /// <summary>The head as written: a fact reads its record's field <c>N</c>,
    /// and the other declarations the parameter <c>n</c>.</summary>
    private static string HeadOf(string head, string shape)
    {
        var value = shape == Fact ? "N" : "n";
        return head switch
        {
            Bare => "Worse",
            Message => "Worse(\"m\")",
            Ufcs => $"{value}.Worse()",
            _ => $"Worse({value})",
        };
    }

    private static bool IsReject(string shape) => shape is NoClauseReject or ClauseReject;

    private static bool IsClauseFree(string shape) => shape is NoClauseCheck or NoClauseReject;

    /// <summary>The modules of one cell: the consumer, and the library that
    /// declares an imported owner.</summary>
    private static List<(string File, string Source)> Modules(Owner owner, string head, string shape)
    {
        var written = HeadOf(head, shape);
        var modules = new List<(string, string)>();
        var source = "module Test.Grid\n\n";
        if (owner.Imported)
        {
            modules.Add(("Lib.trulic", "module Test.Lib\n\n" + owner.Declarations + "\n"));
            source += "import Test.Lib\n\n";
        }
        else if (owner.Declarations.Length > 0)
            source += owner.Declarations + "\n\n";
        source += "error Other {\n  Spare\n}\n\n";

        if (shape == Transition)
            source += "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n    Go(n: Integer): Open => Paid\n"
                + $"      check n != 7 rejects {written}\n  }}\n}}\n";
        else if (shape == Fact)
            source += "union Ev {\n  Hit\n}\n\nshape Box {\n  N: Integer\n\n  transitions {\n    init { N: 0 }\n\n"
                + $"    Ev {{\n      Hit: _ => with {{ N: N + 1 }}\n        check N < 1 rejects {written}\n    }}\n\n"
                + "    verify \"facts\" {\n      [Ev.Hit] is { N: 1 }\n    }\n  }\n}\n";
        else
        {
            var clause = "";
            // A row cannot take the false side of a check no clause closes:
            // the input throws, and the row is Unverified (§6.6.1).
            var rows = "    (1) == 1\n    (7) == 7\n";
            if (!IsClauseFree(shape))
            {
                clause = owner.Clause == "Other"
                    ? "  rejects Other\n  check n != 5 rejects Other.Spare\n"
                    : $"  rejects {owner.Clause}\n";
                rows = owner.Clause == "Other"
                    ? "    (1) == 1\n    (5) rejects Other.Spare\n"
                    : $"    (1) == 1\n    (7) rejects {owner.Row}\n";
            }
            source += IsReject(shape)
                ? $"pure Pick(n: Integer): Integer\n{clause}  verify \"pick\" {{\n{rows}  }}\n"
                    + $"{{\n  if (n == 7) {{\n    reject {written};\n  }}\n  return n;\n}}\n"
                : $"pure Pick(n: Integer): Integer\n{clause}  check n != 7 rejects {written}\n"
                    + $"  verify \"pick\" {{\n{rows}  }}\n{{\n  return n;\n}}\n";
        }
        modules.Add(("Grid.trulic", source));
        return modules;
    }

    /// <summary>One error a cell expects: its code, and the text it stands at
    /// with the column offset into it.</summary>
    private sealed record Expected(string Code, string Marker, int Offset = 0);

    private static bool IsCase(Owner owner) => owner.Name is UnionCase or ErrorCase;

    private static bool IsOwnRejection(Owner owner) => owner.Name is LocalAlias or ImportedAlias or Record;

    /// <summary>The errors a cell's build reports, none for a cell that builds
    /// and runs its rows. Each shape has a default, and the refusals are
    /// listed.</summary>
    private static List<Expected> ErrorsOf(Owner owner, string head, string shape)
    {
        var written = HeadOf(head, shape);
        var at = IsReject(shape) ? "reject " : shape == Fact ? "N < 1 rejects " : "n != 7 rejects ";
        Expected AtHead(string code) => new(code, at + written, at.Length);
        // A message where a function takes an Integer.
        var atMessage = new Expected(DiagnosticCodes.ScalarSlotTypeMismatch, at + written, at.Length + "Worse(".Length);
        var appliedToFieldless = AtHead(DiagnosticCodes.PositionalVariantArity);
        // Only a function answers a call on a value; it reads as `Worse(n)`.
        if (head == Ufcs && owner.Name != Function)
            return shape is ClauseCheck or ClauseReject && owner.Clause != "Other"
                ? [AtHead(DiagnosticCodes.UndefinedSymbol), new(DiagnosticCodes.DeadContractMember, "pure Pick(")]
                : [AtHead(DiagnosticCodes.UndefinedSymbol)];
        var readsAsCall = head is Ufcs or Call && owner.Name == Function;

        // #1535: a body reject with a channel uses the same member as a check.
        if (IsOwnRejection(owner) && head is Message or Call && shape is NoClauseCheck or ClauseCheck or ClauseReject)
            return [AtHead(DiagnosticCodes.RejectionMessageAsPayload)];
        if (owner.Name == Function && shape is ClauseCheck or ClauseReject)
        {
            if (readsAsCall)
                return [AtHead(DiagnosticCodes.ClosedRejectionSetViolation)];
            if (head == Message)
                return [AtHead(DiagnosticCodes.ClosedRejectionSetViolation), atMessage];
        }

        switch (shape)
        {
            case Transition or Fact:
                // A transition declares no channel (TRULIC2095).
                List<Expected> refused = [AtHead(DiagnosticCodes.ProjectionRejectionWithoutContract)];
                if (IsCase(owner) && head is Message or Call)
                    refused.Add(appliedToFieldless);
                if (owner.Name == Function && head == Message)
                    refused.Add(atMessage);
                return refused;
            case NoClauseCheck:
                if (readsAsCall)
                    return [];
                if (owner.Name == Function && head == Message)
                    return [atMessage];
                if (owner.Name is NoOwner or Function)
                    return [AtHead(DiagnosticCodes.UndefinedType)];
                return IsCase(owner) && head is Message or Call ? [appliedToFieldless] : [];
            case NoClauseReject:
                if (readsAsCall)
                    return [];
                if (owner.Name == Function && head == Message)
                    return [atMessage];
                // No channel carries a bare member (TRULIC3004).
                return IsCase(owner) && head is Message or Call
                    ? [AtHead(DiagnosticCodes.ClosedRejectionSetViolation), appliedToFieldless]
                    : [AtHead(DiagnosticCodes.ClosedRejectionSetViolation)];
            default:
                // The clause names `Other`, which does not carry the name.
                if (owner.Clause == "Other")
                    return
                    [
                        new(DiagnosticCodes.MissingRejectionVerification, "pure Pick("),
                        new(DiagnosticCodes.ClosedRejectionSetViolation, "pure Pick("),
                    ];
                return owner.Name == ErrorCase && head is Message or Call ? [appliedToFieldless] : [];
        }
    }

    /// <summary>The text the rejection a clause-free head throws prints.</summary>
    private static string ThrownOf(Owner owner) => owner.Name switch
    {
        UnionCase or ErrorCase => "Worse { }",
        Function => "custom",
        _ => "Worse",
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void AHeadWithoutItsOwner_HasTheOutcomeItsOwnerAndDeclarationGiveIt(string ownerName, string head, string shape)
    {
        var owner = Owners.Single(o => o.Name == ownerName);
        var modules = Modules(owner, head, shape);
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source);
        var grid = modules.Single(m => m.File == "Grid.trulic").Source;

        var run = VerifyRunner.Run(_root);

        var errors = ErrorsOf(owner, head, shape);
        // A clause-free head that builds throws: no row takes its false side (§6.6.1).
        var untaken = errors.Count == 0 && IsClauseFree(shape)
            ? new Expected(DiagnosticCodes.UntakenOutcome, IsReject(shape) ? "if (n == 7) {" : "check n != 7", IsReject(shape) ? "if (n == 7) ".Length : "check ".Length)
            : null;
        Assert.Equal(
            errors.Concat(untaken is null ? [] : [untaken])
                .Select(e => $"{e.Code}@{Position(grid, e.Marker, e.Offset)}").Order(StringComparer.Ordinal),
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}").Order(StringComparer.Ordinal));
        if (errors.Count > 0)
            return;

        var rows = run.Results.Where(r => r.SourceFile.EndsWith("Grid.trulic", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(rows);
        if (untaken is null)
        {
            Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
            return;
        }
        Assert.Equal(
            [
                $"{VerificationState.Verified}@{Line(grid, "    (1) == 1\n    (7)")}",
                $"{VerificationState.Unverified}@{Line(grid, "    (7) == 7")}: Unexpected rejection: {ThrownOf(owner)}",
            ],
            rows.Where(r => r.Line > Line(grid, "pure Pick("))
                .Select(r => r.State == VerificationState.Verified ? $"{r.State}@{r.Line}" : $"{r.State}@{r.Line}: {r.Message}"));
        Assert.All(rows.Where(r => r.Line < Line(grid, "pure Pick(")), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>The outcome families have these sizes, so a cell that moves
    /// from one family to another fails here as well as at its own row.</summary>
    [Fact]
    public void TheOutcomeFamilies_HaveTheirSizes()
    {
        var families = Cells()
            .Select(row => ErrorsOf(Owners.Single(o => o.Name == (string)row[0]), (string)row[1], (string)row[2]))
            .GroupBy(errors => string.Join(" ", errors.Select(e => e.Code).Order(StringComparer.Ordinal)))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        static string Family(params string[] codes) => string.Join(" ", codes.Order(StringComparer.Ordinal));
        // Owners: two cases, three own rejections, none, and the function.
        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                // Bare owned rejections and the existing legal call/value controls.
                [""] = 17,
                [Family(DiagnosticCodes.RejectionMessageAsPayload)] = 18,
                // A call on a value no function answers, in every declaration.
                [Family(DiagnosticCodes.UndefinedSymbol)] = 28,
                [Family(DiagnosticCodes.UndefinedSymbol, DiagnosticCodes.DeadContractMember)] = 8,
                // A reject with no clause: a bare case, an own rejection in
                // any form, no owner in any form, and the function's bare name.
                [Family(DiagnosticCodes.ClosedRejectionSetViolation)] = 19,
                // ...and a case applied to an argument.
                [Family(DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticCodes.PositionalVariantArity)] = 2 * 2,
                // A case applied to an argument in a clause-free check, and
                // the error's case under its own clause, in a check or a reject.
                [Family(DiagnosticCodes.PositionalVariantArity)] = 2 * 2 + 2 * 2,
                // A clause-free check over no owner in any form, and the
                // function's bare name.
                [Family(DiagnosticCodes.UndefinedType)] = 3 + 1,
                // A message to the function, in a clause-free check or reject.
                [Family(DiagnosticCodes.ScalarSlotTypeMismatch)] = 2,
                // Forms outside Other: union cases, unknown owners, and a bare function name.
                [Family(DiagnosticCodes.MissingRejectionVerification, DiagnosticCodes.ClosedRejectionSetViolation)] = 14,
                [Family(DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticCodes.ScalarSlotTypeMismatch)] = 2,
                // A transition or a fact: every head that is no call on a
                // value no function answers, but a case applied to an argument
                // and a message to the function.
                [Family(DiagnosticCodes.ProjectionRejectionWithoutContract)] = 2 * (7 * 3 + 1 - 2 * 2 - 1),
                [Family(DiagnosticCodes.ProjectionRejectionWithoutContract, DiagnosticCodes.PositionalVariantArity)] = 2 * 2 * 2,
                [Family(DiagnosticCodes.ProjectionRejectionWithoutContract, DiagnosticCodes.ScalarSlotTypeMismatch)] = 2,
            },
            families);
    }

    /// <summary>The declarations of the controls: a union, an error, an
    /// alias of the error, and a record whose check rejects with
    /// <c>Worse</c>.</summary>
    private const string ControlDeclarations = """
        union Mood {
          Calm
          Hit(Level: Integer)
        }

        error E {
          Bad
          Why(Reason: String)
        }

        type Copy: E

        shape Account {
          Balance: Integer
          check Balance >= 0 rejects Worse
        }

        pure Open(b: Integer): Integer
          rejects Account.Worse
          verify "open" {
            (1) == 1
            (-1) rejects Account.Worse
          }
        {
          return Account { Balance: b }.Balance;
        }

        """;

    /// <summary>
    /// Qualified and braced heads, values and constructor calls in a function
    /// with no clause. A positional argument to an owned rejection is #1535.
    /// </summary>
    [Theory]
    [InlineData("reject", "E.Bad", "Bad { }")]
    [InlineData("reject", "E.Why(\"x\")", "Why { Reason = x }")]
    [InlineData("reject", "Mood.Hit(1)", "Hit { Level = 1 }")]
    [InlineData("reject", "Code.Worse", "Worse")]
    [InlineData("reject", "L.Code.Worse", "Worse")]
    [InlineData("reject", "Code.Worse(\"x\")", null)]
    [InlineData("reject", "L.Code.Worse(\"x\")", null)]
    [InlineData("reject", "Account.Worse(\"x\")", null)]
    [InlineData("reject", "Hit { Level: 1 }", "Hit { Level = 1 }")]
    [InlineData("reject", "Why { Reason: \"x\" }", "Why { Reason = x }")]
    [InlineData("reject", "e", "Why { Reason = v }")]
    [InlineData("reject", "Copy(e)", "Why(\"v\")")]
    [InlineData("check", "E.Bad", "Bad { }")]
    [InlineData("check", "Mood.Hit(1)", "Hit { Level = 1 }")]
    [InlineData("check", "Code.Worse", "Worse")]
    [InlineData("check", "L.Code.Worse", "Worse")]
    public void QualifiedOrComputedHead_InAFunctionWithNoClause(string site, string head, string? thrown)
    {
        var imported = head.StartsWith("L.", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\n\n" + AliasCode + "\n");
        var body = site == "check"
            ? "{\n  return n;\n}\n"
            : $"{{\n  if (n == 7) {{\n    reject {head};\n  }}\n  return n;\n}}\n";
        var source = $"module Test.Grid\n\n{(imported ? "import Test.Lib as L" : "import Test.Lib")}\n\n{ControlDeclarations}"
            + "pure Pick(n: Integer, e: E): Integer\n"
            + (site == "check" ? $"  check n != 7 rejects {head}\n" : "")
            + "  verify \"pick\" {\n    (1, E.Bad) == 1\n    (7, E.Why(\"v\")) == 7\n  }\n"
            + body;
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var run = VerifyRunner.Run(_root);

        if (thrown is null)
        {
            var owner = head.Split('.')[^2];
            var at = Position(source, $"reject {head}", "reject ".Length);
            Assert.Equal(new[]
            {
                $"TRULIC2172@{at}: '{owner}.Worse' gets its message from the check that declares it. Write the member alone, without arguments.",
            }, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}"));
            Assert.Empty(run.Results);
            return;
        }

        var untaken = site == "check" ? Position(source, "check n != 7", "check ".Length) : Position(source, "if (n == 7) {", "if (n == 7) ".Length);
        Assert.Equal([$"{DiagnosticCodes.UntakenOutcome}@{untaken}"],
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        var rows = run.Results.Where(r => r.SourceFile.EndsWith("Grid.trulic", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [$"{VerificationState.Verified}", $"{VerificationState.Unverified}: Unexpected rejection: {thrown}"],
            rows.Where(r => r.Line > Line(source, "pure Pick("))
                .Select(r => r.State == VerificationState.Verified ? $"{r.State}" : $"{r.State}: {r.Message}"));
        Assert.All(rows.Where(r => r.Line < Line(source, "pure Pick(")), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    private const string ConstructorDeclarations = "module Test.Grid\n\nerror E {\n  Bad\n}\n\ntype Copy: E\n\n";

    /// <summary>
    /// A call to an alias's constructor, <c>Copy(e)</c> over
    /// <c>type Copy: E</c>, is no rejection member in any head context: a
    /// <c>reject</c> with no clause builds the error value and throws it. The
    /// other contexts keep the outcome they had at c0d9e5c58: a clause-free
    /// check refuses it as naming no union or error (TRULIC2001), a clause as
    /// no member of its error (TRULIC3004 with TRULIC3002), and a transition as
    /// naming no error type (TRULIC2095).
    /// </summary>
    [Theory]
    [InlineData(NoClauseCheck)]
    [InlineData(NoClauseReject)]
    [InlineData(ClauseCheck)]
    [InlineData(ClauseReject)]
    [InlineData(Transition)]
    [InlineData(Fact)]
    public void AConstructorCallHead_IsNoRejectionMember(string shape)
    {
        var rows = IsClauseFree(shape) ? "    (1, E.Bad) == 1\n    (7, E.Bad) == 7\n" : "    (1, E.Bad) == 1\n    (7, E.Bad) rejects E.Bad\n";
        var clause = IsClauseFree(shape) ? "" : "  rejects E\n";
        var source = ConstructorDeclarations + shape switch
        {
            Transition => "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n    Go(n: Integer, e: E): Open => Paid\n"
                + "      check n != 7 rejects Copy(e)\n  }\n}\n",
            Fact => "union Ev {\n  Hit\n}\n\nshape Box {\n  N: Integer\n  F: E\n\n  transitions {\n    init { N: 0, F: E.Bad }\n\n"
                + "    Ev {\n      Hit: _ => with { N: N + 1 }\n        check N < 1 rejects Copy(F)\n    }\n\n"
                + "    verify \"facts\" {\n      [Ev.Hit] is { N: 1 }\n    }\n  }\n}\n",
            _ when IsReject(shape) => $"pure Pick(n: Integer, e: E): Integer\n{clause}  verify \"pick\" {{\n{rows}  }}\n"
                + "{\n  if (n == 7) {\n    reject Copy(e);\n  }\n  return n;\n}\n",
            _ => $"pure Pick(n: Integer, e: E): Integer\n{clause}  check n != 7 rejects Copy(e)\n  verify \"pick\" {{\n{rows}  }}\n{{\n  return n;\n}}\n",
        };
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var run = VerifyRunner.Run(_root);

        var head = shape == Fact ? "Copy(F)" : "Copy(e)";
        var at = Position(source, (IsReject(shape) ? "reject " : "rejects ") + head, (IsReject(shape) ? "reject " : "rejects ").Length);
        string[] expected = shape switch
        {
            NoClauseCheck => [$"{DiagnosticCodes.UndefinedType}@{at}"],
            NoClauseReject => [$"{DiagnosticCodes.UntakenOutcome}@{Position(source, "if (n == 7) {", "if (n == 7) ".Length)}"],
            ClauseCheck or ClauseReject =>
            [
                $"{DiagnosticCodes.MissingRejectionVerification}@{Position(source, "pure Pick(", 0)}",
                $"{DiagnosticCodes.DeadContractMember}@{Position(source, "pure Pick(", 0)}",
                $"{DiagnosticCodes.ClosedRejectionSetViolation}@{Position(source, "pure Pick(", 0)}",
            ],
            _ => [$"{DiagnosticCodes.ProjectionRejectionWithoutContract}@{at}"],
        };
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}").Order(StringComparer.Ordinal));
        if (shape == NoClauseReject)
            Assert.Equal("Unexpected rejection: Bad", Assert.Single(run.Results, r => r.State != VerificationState.Verified).Message);
    }

    /// <summary>
    /// A constructor named like an alias's rejection: <c>type Worse: E</c>
    /// beside <c>Code</c>'s <c>rejects Worse</c>, local or imported. A
    /// clause-free <c>reject Worse(e);</c> is the call the binder resolves, so
    /// it throws the error value it builds. A clause-free check's head keeps
    /// the alias's rejection (#1497).
    /// </summary>
    [Theory]
    [InlineData("reject", false, "Bad")]
    [InlineData("reject", true, "Bad")]
    [InlineData("check", false, "Worse")]
    [InlineData("check", true, "Worse")]
    public void AConstructorNamedLikeAnAliasRejection_IsTheCallInAReject(string site, bool imported, string thrown)
    {
        var header = "module Test.Grid\n\n";
        if (imported)
        {
            File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\n\n" + AliasCode + "\n");
            header += "import Test.Lib\n\n";
        }
        else
            header += AliasCode + "\n\n";
        var source = header + "error E {\n  Bad\n}\n\ntype Worse: E\n\npure Pick(n: Integer, e: E): Integer\n"
            + (site == "check" ? "  check n != 7 rejects Worse(e)\n" : "")
            + "  verify \"pick\" {\n    (1, E.Bad) == 1\n    (7, E.Bad) == 7\n  }\n"
            + (site == "check" ? "{\n  return n;\n}\n" : "{\n  if (n == 7) {\n    reject Worse(e);\n  }\n  return n;\n}\n");
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var run = VerifyRunner.Run(_root);

        if (site == "check")
        {
            Assert.Equal([$"{DiagnosticCodes.RejectionMessageAsPayload}@{Position(source, "rejects Worse(e)", "rejects ".Length)}"],
                run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
            return;
        }
        var untaken = Position(source, "if (n == 7) {", "if (n == 7) ".Length);
        Assert.Equal([$"{DiagnosticCodes.UntakenOutcome}@{untaken}"],
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        Assert.Equal($"Unexpected rejection: {thrown}", Assert.Single(run.Results, r => r.State != VerificationState.Verified).Message);
    }

    private const string CopyLib = """
        module Test.Lib

        error E {
          Bad
        }

        type Copy: E

        pure Use(e: E): Copy
          verify "u" {
            (E.Bad) == Copy(E.Bad)
          }
        {
          return Copy(e);
        }

        """;

    /// <summary>
    /// A constructor call is a value however it is spelled: bare, under the
    /// import qualifier, or under the module's name. Under
    /// <c>import Test.Lib as L</c>, a local owner named <c>L</c> or
    /// <c>Code</c> whose check rejects with <c>Copy</c> shares the spelling,
    /// so a clause-free <c>reject</c> still throws the error the call builds,
    /// wherever it is written. In a clause-free check, a
    /// bare head, or one under the owner it spells, names the owner's
    /// rejection and refuses the argument (TRULIC2172); any other is TRULIC2001.
    /// </summary>
    [Theory]
    [InlineData("Copy(L.E.Bad)", "")]
    [InlineData("Copy(L.E.Bad)", "L")]
    [InlineData("Copy(L.E.Bad)", "Code")]
    [InlineData("L.Copy(L.E.Bad)", "")]
    [InlineData("L.Copy(L.E.Bad)", "L")]
    [InlineData("L.Copy(L.E.Bad)", "Code")]
    [InlineData("Test.Lib.Copy(L.E.Bad)", "")]
    [InlineData("Test.Lib.Copy(L.E.Bad)", "L")]
    [InlineData("Test.Lib.Copy(L.E.Bad)", "Code")]
    public void AConstructorCall_IsAValueInAReject_HoweverItIsSpelled(string head, string owner)
    {
        foreach (var site in new[] { "reject", "check" })
        {
            File.WriteAllText(Path.Combine(_root, "Lib.trulic"), CopyLib);
            var declaration = owner.Length == 0 ? ""
                : $"type {owner}: Integer\n  check value > 0 rejects Copy\n  verify \"o\" {{\n    (1) == 1\n    (0) rejects Copy\n  }}\n\n";
            var source = $"module Test.Grid\n\nimport Test.Lib as L\n\n{declaration}pure Pick(n: Integer): Integer\n"
                + (site == "check" ? $"  check n != 7 rejects {head}\n" : "")
                + "  verify \"pick\" {\n    (1) == 1\n    (7) == 7\n  }\n"
                + (site == "check" ? "{\n  return n;\n}\n" : $"{{\n  if (n == 7) {{\n    reject {head};\n  }}\n  return n;\n}}\n");
            File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

            var run = VerifyRunner.Run(_root);

            var namesTheOwner = site == "check" && owner.Length > 0 && (head.StartsWith("Copy", StringComparison.Ordinal) || head.StartsWith(owner + ".", StringComparison.Ordinal));
            var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}");
            if (site == "check" && !namesTheOwner)
            {
                Assert.Equal([$"{DiagnosticCodes.UndefinedType}@{Position(source, "rejects " + head, "rejects ".Length)}"], errors);
                continue;
            }
            if (site == "check")
            {
                Assert.Equal([$"{DiagnosticCodes.RejectionMessageAsPayload}@{Position(source, "rejects " + head, "rejects ".Length)}"], errors);
                continue;
            }
            var untaken = Position(source, "if (n == 7) {", "if (n == 7) ".Length);
            Assert.Equal([$"{DiagnosticCodes.UntakenOutcome}@{untaken}"], errors);
            Assert.Equal($"Unexpected rejection: {(site == "check" ? "Copy" : "Bad")}",
                Assert.Single(run.Results, r => r.State != VerificationState.Verified).Message);
        }
    }

    /// <summary>
    /// A constructor call whose name another module's private alias also
    /// rejects with is the call in a clause-free <c>reject</c>, public or
    /// private alias alike, so it is no private reference. The clause-free
    /// check names the alias's rejection (#1497): over the private alias that
    /// is TRULIC2176, and over the public one its argument is TRULIC2172.
    /// </summary>
    [Theory]
    [InlineData("reject", true)]
    [InlineData("reject", false)]
    [InlineData("check", true)]
    [InlineData("check", false)]
    public void AConstructorCall_NamedLikeAPrivateAliasRejection_IsNoPrivateReferenceInAReject(string site, bool privateAlias)
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\n\nerror E {\n  Bad\n}\n\ntype Worse: E\n\n"
            + (privateAlias ? "private " : "") + AliasCode + "\n");
        var source = "module Test.Grid\n\nimport Test.Lib\n\npure Pick(n: Integer, e: E): Integer\n"
            + (site == "check" ? "  check n != 7 rejects Worse(e)\n" : "")
            + "  verify \"pick\" {\n    (1, E.Bad) == 1\n    (7, E.Bad) == 7\n  }\n"
            + (site == "check" ? "{\n  return n;\n}\n" : "{\n  if (n == 7) {\n    reject Worse(e);\n  }\n  return n;\n}\n");
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var run = VerifyRunner.Run(_root);

        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}");
        if (site == "check" && privateAlias)
        {
            Assert.Equal([$"{DiagnosticCodes.PrivateDeclarationImported}@{Position(source, "rejects Worse(e)", "rejects ".Length)}"], errors);
            return;
        }
        if (site == "check")
        {
            Assert.Equal([$"{DiagnosticCodes.RejectionMessageAsPayload}@{Position(source, "rejects Worse(e)", "rejects ".Length)}"], errors);
            return;
        }
        var untaken = Position(source, "if (n == 7) {", "if (n == 7) ".Length);
        Assert.Equal([$"{DiagnosticCodes.UntakenOutcome}@{untaken}"], errors);
        Assert.Equal($"Unexpected rejection: {(site == "check" ? "Worse" : "Bad")}",
            Assert.Single(run.Results, r => r.State != VerificationState.Verified).Message);
    }

    /// <summary>
    /// A check head written as a call on a value is the call it spells, also
    /// where the member exists on the emitted C# type and not in Trulic: it is
    /// TRULIC2002, as <c>let x = n.ToString();</c> is. At c0d9e5c58 three of
    /// these built and threw the value's text (BREAKING): the function's
    /// <c>n.ToString()</c> and <c>n.GetHashCode()</c>, and the alias's
    /// <c>value.ToString()</c>. The alias's
    /// <c>value.Worse()</c> failed in the host (CS1061). A record's check
    /// already refused a call on its field.
    /// </summary>
    [Theory]
    [InlineData("function", "n.ToString()")]
    [InlineData("function", "n.GetHashCode()")]
    [InlineData("alias", "value.ToString()")]
    [InlineData("alias", "value.Worse()")]
    [InlineData("record", "Balance.Worse()")]
    public void ACheckHead_CalledOnAValue_NamesATrulicMember(string owner, string head)
    {
        var source = "module Test.Grid\n\n" + owner switch
        {
            "function" => $"pure Pick(n: Integer): Integer\n  check n != 7 rejects {head}\n  verify \"pick\" {{\n    (1) == 1\n    (7) == 7\n  }}\n{{\n  return n;\n}}\n",
            "alias" => $"type Code: Integer\n  check value > 0 rejects {head}\n  verify \"code\" {{\n    (1) == 1\n  }}\n",
            _ => $"shape Account {{\n  Balance: Integer\n  check Balance >= 0 rejects {head}\n}}\n\n"
                + "pure Open(b: Integer): Integer\n  verify \"o\" {\n    (1) == 1\n  }\n{\n  return Account { Balance: b }.Balance;\n}\n",
        };
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var refused = Assert.Single(VerifyRunner.Run(_root).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.UndefinedSymbol, refused.Code);
        Assert.Equal(Position(source, "rejects " + head, "rejects ".Length), $"{refused.Location.Line}:{refused.Location.Column}");
        var member = head[(head.IndexOf('.') + 1)..head.IndexOf('(')];
        Assert.Equal($"Member call '{member}' is not a Trulic intrinsic or a known function", refused.Message);
    }

    /// <summary>A bare call head that names only another module's private
    /// function is TRULIC2176 at the head, in a <c>reject</c> as in a check
    /// (#1497), and nothing else: the call is refused, not a missing
    /// clause.</summary>
    [Theory]
    [InlineData("reject")]
    [InlineData("check")]
    public void ACallHead_ToAnotherModulesPrivateFunction_IsTRULIC2176(string site)
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), """
            module Test.Lib

            error LE {
              Bad
            }

            private pure Prv(n: Integer): LE
              verify "p" {
                (1) == LE.Bad
              }
            {
              return LE.Bad;
            }

            pure UseP(n: Integer): LE
              verify "u" {
                (1) == LE.Bad
              }
            {
              return Prv(n);
            }

            """);
        var source = "module Test.Grid\n\nimport Test.Lib\n\npure Pick(n: Integer): Integer\n"
            + (site == "check" ? "  check n != 7 rejects Prv(n)\n" : "")
            + "  verify \"pick\" {\n    (1) == 1\n    (7) == 7\n  }\n"
            + (site == "check" ? "{\n  return n;\n}\n" : "{\n  if (n == 7) {\n    reject Prv(n);\n  }\n  return n;\n}\n");
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), source);

        var refused = Assert.Single(VerifyRunner.Run(_root).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.PrivateDeclarationImported, refused.Code);
        Assert.Equal(Position(source, (site == "check" ? "rejects " : "reject ") + "Prv(n)", (site == "check" ? "rejects " : "reject ").Length),
            $"{refused.Location.Line}:{refused.Location.Column}");
        Assert.Equal("'Prv' is private to module 'Test.Lib': another module cannot use it", refused.Message);
    }

    /// <summary>
    /// The refusal of a bare <c>reject</c> with no clause names the member and
    /// the function, and its help writes the clause that carries the owner the
    /// name resolves to; a union's case or a name nothing declares has no such
    /// clause. A call on a value no function answers is refused in the words a
    /// body's call gets.
    /// </summary>
    [Theory]
    [InlineData(ErrorCase, "Worse", "Declare `rejects E.Worse`.")]
    [InlineData(LocalAlias, "Worse", "Declare `rejects Code.Worse`.")]
    [InlineData(ImportedAlias, "Worse", "Declare `rejects Code.Worse`.")]
    [InlineData(Record, "Worse", "Declare `rejects Account.Worse`.")]
    [InlineData(UnionCase, "Worse", "Declare a `rejects` clause that carries it.")]
    [InlineData(NoOwner, "Worse", "Declare a `rejects` clause that carries it.")]
    [InlineData(LocalAlias, "Worse(\"m\")", "Declare `rejects Code.Worse`.")]
    [InlineData(LocalAlias, "n.Worse()", null)]
    public void ARefusedHead_SaysWhatItNamesAndHowToFixIt(string ownerName, string head, string? help)
    {
        var owner = Owners.Single(o => o.Name == ownerName);
        var shape = head.Contains('.', StringComparison.Ordinal) ? NoClauseCheck : NoClauseReject;
        var modules = Modules(owner, head == "n.Worse()" ? Ufcs : head == "Worse" ? Bare : Message, shape);
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source);

        var refused = Assert.Single(VerifyRunner.Run(_root).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        if (help is null)
        {
            Assert.Equal(DiagnosticCodes.UndefinedSymbol, refused.Code);
            Assert.Equal("Member call 'Worse' is not a Trulic intrinsic or a known function", refused.Message);
            return;
        }
        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, refused.Code);
        Assert.Equal("Rejection 'Worse' in function 'Pick' is carried by no channel: the function declares no `rejects` clause", refused.Message);
        Assert.Equal(help, refused.Help);
    }

    /// <summary>Where the module's import list leaves the owner out, the clause
    /// the help writes would not resolve (TRULIC2171), so the help names the
    /// import to widen as well.</summary>
    [Fact]
    public void TheHelp_NamesTheImport_WhenTheImportListLeavesTheOwnerOut()
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\n\n" + AliasCode + "\n\ntype Free: Integer\n");
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), "module Test.Grid\n\nimport Test.Lib { Free }\n\npure Pick(n: Integer): Integer\n"
            + "  verify \"pick\" {\n    (1) == 1\n    (7) == 7\n  }\n{\n  if (n == 7) {\n    reject Worse;\n  }\n  return n;\n}\n");

        var refused = Assert.Single(VerifyRunner.Run(_root).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, refused.Code);
        Assert.Equal("Add `Code` to the import of `Test.Lib`, and declare `rejects Code.Worse`.", refused.Help);
    }

    private static string Position(string source, string marker, int offset)
    {
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == source.LastIndexOf(marker, StringComparison.Ordinal), $"'{marker}' is written once.");
        at += offset;
        return $"{source[..at].Count(c => c == '\n') + 1}:{at - source.LastIndexOf('\n', at)}";
    }

    private static int Line(string source, string marker) =>
        int.Parse(Position(source, marker, 0).Split(':')[0], System.Globalization.CultureInfo.InvariantCulture);
}
