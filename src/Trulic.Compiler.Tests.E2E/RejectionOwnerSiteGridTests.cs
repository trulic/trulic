using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A rejection head crossed by the owner it names, the form it is written in,
/// the shape of the function that writes it and the site (language reference
/// §4.2, "A bare rejection head", and §3.3, "Alias rejections"). Each cell
/// states its whole outcome: the errors the build reports, each at its line
/// and column, and the state of each row that runs.
/// <para>
/// The axes are hand-kept, not derived: an owner kind or a site the language
/// adds is not crossed until a row names it. The transition site is a fact's
/// check; a command's check takes the same rule (§4.2) and is
/// <c>BareRejectionMemberTests</c>'.
/// </para>
/// </summary>
public sealed class RejectionOwnerSiteGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-owner-site-" + Guid.NewGuid().ToString("N"));

    public RejectionOwnerSiteGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>One rejection owner: its declarations, whether another module
    /// declares them, the member's name, the owner a qualified head writes,
    /// the payload form, and the C# value the thrown rejection prints.</summary>
    private sealed record Owner(
        string Name, string Declarations, bool Imported, string Member, string Qualifier, string Payload);

    private const string AliasCode = """
        type Code: Integer
          check value > 0 rejects Worse
          verify "code" {
            (1) == 1
            (0) rejects Worse
          }
        """;

    private const string LocalAlias = "local alias";
    private const string ImportedAlias = "imported alias";
    private const string AliasOverAlias = "alias over alias";
    private const string TwoAliases = "two aliases";
    private const string RecordRejection = "record rejection";
    private const string ErrorMember = "error member";
    private const string UnionCase = "union case";

    private static readonly Owner[] Owners =
    [
        new(LocalAlias, AliasCode, false, "Worse", "Code", "Worse(\"x\")"),
        new(ImportedAlias, AliasCode, true, "Worse", "L.Code", "Worse(\"x\")"),
        new(AliasOverAlias, AliasCode + """


            type Narrow: Code
              check value < 100 rejects TooBig
              verify "narrow" {
                (1) == 1
                (100) rejects TooBig
              }
            """, false, "TooBig", "Narrow", "TooBig(\"x\")"),
        new(TwoAliases, AliasCode + """


            type Rank: Integer
              check value < 100 rejects Worse
              verify "rank" {
                (1) == 1
                (100) rejects Worse
              }
            """, false, "Worse", "Code", "Worse(\"x\")"),
        new(RecordRejection, """
            shape Account {
              Balance: Integer
              check Balance >= 0 rejects Negative
            }

            pure Open(b: Integer): Integer
              rejects Account.Negative
              verify "open" {
                (1) == 1
                (-1) rejects Account.Negative
              }
            {
              return Account { Balance: b }.Balance;
            }
            """, false, "Negative", "Account", "Negative(\"x\")"),
        new(ErrorMember, """
            error E {
              Bad
              Why(Reason: String)
            }
            """, false, "Bad", "E", "Why(\"x\")"),
        new(UnionCase, """
            union Mood {
              Calm
              Hit(Level: Integer)
            }
            """, false, "Calm", "Mood", "Hit(1)"),
    ];

    private const string Bare = "bare";
    private const string Qualified = "qualified";
    private const string Payload = "payload";
    private static readonly string[] Forms = [Bare, Qualified, Payload];

    private const string NoClause = "no clause";
    private const string OwnerClause = "clause names the owner";
    private const string OtherClause = "clause names another error";
    private static readonly string[] Shapes = [NoClause, OwnerClause, OtherClause];

    private const string FunctionCheck = "function check";
    private const string FactCheck = "fact check";
    private const string RecordCheck = "record check";
    private static readonly string[] Sites = [FunctionCheck, FactCheck, RecordCheck];

    public static TheoryData<string, string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string, string>();
        foreach (var owner in Owners)
            foreach (var form in Forms)
                foreach (var site in Sites)
                    foreach (var shape in site == FunctionCheck ? Shapes : ["-"])
                        cells.Add(owner.Name, form, site, shape);
        return cells;
    }

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(7, Owners.Length);
        Assert.Equal(3, Forms.Length);
        Assert.Equal(3, Shapes.Length);
        Assert.Equal(3, Sites.Length);
        Assert.Equal(7 * 3 * (3 + 1 + 1), Cells().Count);
    }

    private static string Head(Owner owner, string form) => form switch
    {
        Bare => owner.Member,
        Qualified => $"{owner.Qualifier}.{owner.Member}",
        _ => owner.Payload,
    };

    /// <summary>The name the head's member has: the payload form names its
    /// own member.</summary>
    private static string MemberOf(Owner owner, string form) =>
        form == Payload ? owner.Payload[..owner.Payload.IndexOf('(')] : owner.Member;

    /// <summary>The clause that names the head's rejection as its one channel,
    /// and the rejection a row expects of it.</summary>
    private static (string Clause, string Row) ChannelOf(Owner owner, string form) =>
        owner.Name == ErrorMember && form == Payload
            ? ("E.Why", "E.Why(\"x\")")
            : ($"{owner.Qualifier}.{MemberOf(owner, form)}", $"{owner.Qualifier}.{MemberOf(owner, form)}");

    /// <summary>The modules of one cell: the consumer, and the library that
    /// declares an imported owner.</summary>
    private static List<(string File, string Source)> Modules(Owner owner, string form, string site, string shape)
    {
        var head = Head(owner, form);
        var modules = new List<(string, string)>();
        var header = "module Test.Grid\n\n";
        if (owner.Imported)
        {
            modules.Add(("Lib.trulic", "module Test.Lib\n\n" + owner.Declarations + "\n"));
            header += "import Test.Lib as L\n\n";
        }
        else
            header += owner.Declarations + "\n\n";
        header += "error Other {\n  Spare\n}\n\n";

        string body;
        if (site == FunctionCheck)
        {
            var (channel, row) = ChannelOf(owner, form);
            var clause = shape switch
            {
                NoClause => "",
                OwnerClause => $"  rejects {channel}\n",
                _ => "  rejects Other\n  check n != 5 rejects Other.Spare\n",
            };
            // A row cannot take the false side of a check no clause closes:
            // the input throws, and the row is Unverified (§6.6.1).
            var rows = shape switch
            {
                NoClause => "    (1) == 1\n    (7) == 7\n",
                OwnerClause => $"    (1) == 1\n    (7) rejects {row}\n",
                _ => "    (1) == 1\n    (5) rejects Other.Spare\n",
            };
            body = $"pure Pick(n: Integer): Integer\n{clause}  check n != 7 rejects {head}\n"
                + $"  verify \"pick\" {{\n{rows}  }}\n{{\n  return n;\n}}\n";
        }
        else if (site == FactCheck)
        {
            var legal = owner.Name == ErrorMember && form == Qualified;
            body = "union Ev {\n  Hit\n}\n\nshape Box {\n  N: Integer\n\n  transitions {\n    init { N: 0 }\n\n"
                + $"    Ev {{\n      Hit: _ => with {{ N: N + 1 }}\n        check N < 1 rejects {head}\n    }}\n\n"
                + "    verify \"facts\" {\n      [Ev.Hit] is { N: 1 }\n"
                + (legal ? "      [Ev.Hit, Ev.Hit] rejects E.Bad\n" : "")
                + "    }\n  }\n}\n";
        }
        else
        {
            body = $"shape Box {{\n  N: Integer\n  check N >= 0 rejects {head}\n}}\n\n";
            // A bare head declares the record's own rejection, which a clause
            // carries as `Box.<name>`; a qualified one raises the owner's. A
            // union case is no channel a clause can name.
            var (clause, row) = form == Qualified ? ChannelOf(owner, form) : ($"Box.{MemberOf(owner, form)}", $"Box.{MemberOf(owner, form)}");
            if (owner.Name == UnionCase && form == Qualified)
                body += "pure Size(n: Integer): Integer\n  verify \"size\" {\n    (0) == 1\n  }\n{\n  return Box { N: 1 }.N + n;\n}\n";
            else if (!(owner.Name == ErrorMember && form != Qualified))
                body += $"pure Size(n: Integer): Integer\n  rejects {clause}\n  verify \"size\" {{\n    (1) == 1\n    (-1) rejects {row}\n  }}\n"
                    + "{\n  return Box { N: n }.N;\n}\n";
        }
        modules.Add(("Grid.trulic", header + body));
        return modules;
    }

    /// <summary>One error a cell expects: its code, and the text it stands at
    /// with the column offset into it.</summary>
    private sealed record Expected(string Code, string Marker, int Offset = 0);

    private static bool Ambiguous(Owner owner, string form, string site, string shape) =>
        site == FunctionCheck && shape == NoClause && owner.Name == TwoAliases && form != Qualified;

    /// <summary>The errors a cell's build reports, none for a legal cell. Each
    /// site and shape has a default, and the refusals are listed.</summary>
    private static List<Expected> ErrorsOf(Owner owner, string form, string site, string shape)
    {
        var condition = site switch
        {
            FunctionCheck => "n != 7 rejects ",
            FactCheck => "N < 1 rejects ",
            _ => "N >= 0 rejects ",
        };
        Expected AtHead(string code) => new(code, condition + Head(owner, form) + "\n", condition.Length);
        return site switch
        {
            FunctionCheck => shape switch
            {
                // Two aliases declare the bare name, and no clause picks one.
                NoClause when Ambiguous(owner, form, site, shape) => [AtHead(DiagnosticCodes.AmbiguousRejection)],
                // No row can take the false side of a check no clause closes:
                // the input throws (§6.6.1).
                NoClause => [new(DiagnosticCodes.UntakenOutcome, "check n != 7", "check ".Length)],
                // A union is no error, so a clause cannot name its case.
                OwnerClause when owner.Name == UnionCase =>
                    [new(DiagnosticCodes.UnknownRejectionChannel, $"  rejects {ChannelOf(owner, form).Clause}\n", "  rejects ".Length)],
                OwnerClause => [],
                _ =>
                [
                    new(DiagnosticCodes.MissingRejectionVerification, "pure Pick("),
                    form == Qualified
                        ? AtHead(DiagnosticCodes.ClosedRejectionSetViolation)
                        : new(DiagnosticCodes.ClosedRejectionSetViolation, "pure Pick("),
                ],
            },
            FactCheck when owner.Name == ErrorMember && form == Qualified => [],
            FactCheck when form == Qualified => [AtHead(DiagnosticCodes.TypeMismatch)],
            FactCheck => [AtHead(DiagnosticCodes.ProjectionRejectionWithoutContract)],
            // A record's own rejection may not be named like a member of a visible error.
            _ when owner.Name == ErrorMember && form != Qualified => [AtHead(DiagnosticCodes.DuplicateDeclaration)],
            // A union case is no channel, so no row reaches the false side.
            _ when owner.Name == UnionCase && form == Qualified => [new(DiagnosticCodes.UntakenOutcome, "check N >= 0", "check ".Length)],
            _ => [],
        };
    }

    /// <summary>The text an Unverified row prints for the rejection that the
    /// check of a function with no clause throws.</summary>
    private static string ThrownOf(Owner owner, string form) => (owner.Name, form) switch
    {
        (ErrorMember, Payload) => "Why { Reason = x }",
        (ErrorMember, _) => "Bad { }",
        (UnionCase, Payload) => "Hit { Level = 1 }",
        (UnionCase, _) => "Calm { }",
        _ => owner.Member,
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void AHead_HasTheOutcomeItsOwnerAndSiteGiveIt(string ownerName, string form, string site, string shape)
    {
        var owner = Owners.Single(o => o.Name == ownerName);
        var modules = Modules(owner, form, site, shape);
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source);
        var grid = modules.Single(m => m.File == "Grid.trulic").Source;

        var run = VerifyRunner.Run(_root);

        var errors = ErrorsOf(owner, form, site, shape);
        Assert.Equal(
            errors.Select(e => $"{e.Code}@{Position(grid, e.Marker, e.Offset)}").Order(StringComparer.Ordinal),
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}").Order(StringComparer.Ordinal));

        var rows = run.Results.Where(r => r.SourceFile.EndsWith("Grid.trulic", StringComparison.Ordinal)).ToList();
        if (Ambiguous(owner, form, site, shape))
        {
            var refused = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.AmbiguousRejection);
            Assert.Equal("Rejection 'Worse' in function 'Pick' names a rejection that 'Code' and 'Rank' each declare.", refused.Message);
            Assert.Equal("Write Code.Worse or Rank.Worse.", refused.Help);
        }
        else if (site == FunctionCheck && shape == NoClause)
        {
            // The module builds: the row the check passes is Verified, and the
            // row it fails throws the rejection the head names.
            Assert.Equal(
                [
                    $"{VerificationState.Verified}@{Line(grid, "    (1) == 1\n    (7)")}",
                    $"{VerificationState.Unverified}@{Line(grid, "    (7) == 7")}: Unexpected rejection: {ThrownOf(owner, form)}",
                ],
                rows.Where(r => r.Line > Line(grid, "pure Pick("))
                    .Select(r => r.State == VerificationState.Verified ? $"{r.State}@{r.Line}" : $"{r.State}@{r.Line}: {r.Message}"));
            Assert.All(rows.Where(r => r.Line < Line(grid, "pure Pick(")), r => Assert.Equal(VerificationState.Verified, r.State));
        }
        else if (errors.Count == 0)
        {
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        }
    }

    /// <summary>The outcome families have these sizes, so a cell that moves
    /// from one family to another fails here as well as at its own row.</summary>
    [Fact]
    public void TheOutcomeFamilies_HaveTheirSizes()
    {
        var families = Cells()
            .Select(row => ErrorsOf(Owners.Single(o => o.Name == (string)row[0]), (string)row[1], (string)row[2], (string)row[3]))
            .GroupBy(errors => string.Join(" ", errors.Select(e => e.Code).Order(StringComparer.Ordinal)))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                // The owner's clause (but a union's), the error's fact, and
                // the record check but an error's inline name and a union case.
                [""] = (7 - 1) * 3 + 1 + (7 * 3 - 2 - 1),
                // A check no clause closes, but two aliases' bare name; and a
                // record check raising a union case.
                [DiagnosticCodes.UntakenOutcome] = 7 * 3 - 2 + 1,
                [DiagnosticCodes.AmbiguousRejection] = 2,
                [DiagnosticCodes.UnknownRejectionChannel] = 3,
                [$"{DiagnosticCodes.MissingRejectionVerification} {DiagnosticCodes.ClosedRejectionSetViolation}"] = 7 * 3,
                [DiagnosticCodes.TypeMismatch] = 7 - 1,
                [DiagnosticCodes.ProjectionRejectionWithoutContract] = 7 * 2,
                [DiagnosticCodes.DuplicateDeclaration] = 2,
            },
            families);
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
