using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A rejection head crossed by the owner it names, the form it is written in,
/// the shape of the function that writes it and the site (language reference
/// §4.2, "A bare rejection head", and §3.3, "Alias rejections"). Each cell
/// states its whole outcome: the errors the build reports, each at its line
/// and column, and the state of each row that runs. The owners include
/// another module's private alias and record (TRULIC2176), and the forms a
/// message written bare and under the owner.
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
    private const string PrivateAlias = "private imported alias";
    private const string PrivateRecord = "private imported record";
    private const string TwoPrivateOwners = "two private owners";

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
        // Another module's private owner: no import can reach it (TRULIC2176).
        new(PrivateAlias, "private " + AliasCode, true, "Worse", "L.Code", "Worse(\"x\")"),
        new(PrivateRecord, """
            private shape Account {
              Balance: Integer
              check Balance >= 0 rejects Negative
            }

            private pure Open(b: Integer): Integer
              rejects Account.Negative
              verify "open" {
                (1) == 1
                (-1) rejects Account.Negative
              }
            {
              return Account { Balance: b }.Balance;
            }
            """, true, "Negative", "L.Account", "Negative(\"x\")"),
        new(TwoPrivateOwners, "private " + AliasCode + """


            private type Rank: Integer
              check value < 100 rejects Worse
              verify "rank" {
                (1) == 1
                (100) rejects Worse
              }
            """, true, "Worse", "L.Code", "Worse(\"x\")"),
    ];

    private const string Bare = "bare";
    private const string Qualified = "qualified";
    private const string Payload = "payload";
    private const string QualifiedPayload = "qualified payload";
    private static readonly string[] Forms = [Bare, Qualified, Payload, QualifiedPayload];

    /// <summary>Whether the head writes its owner.</summary>
    private static bool WritesOwner(string form) => form is Qualified or QualifiedPayload;

    private static bool IsPrivate(Owner owner) => owner.Name is PrivateAlias or PrivateRecord or TwoPrivateOwners;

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
        Assert.Equal(10, Owners.Length);
        Assert.Equal(4, Forms.Length);
        Assert.Equal(3, Shapes.Length);
        Assert.Equal(3, Sites.Length);
        Assert.Equal(10 * 4 * (3 + 1 + 1), Cells().Count);
    }

    private static string Head(Owner owner, string form) => form switch
    {
        Bare => owner.Member,
        Qualified => $"{owner.Qualifier}.{owner.Member}",
        Payload => owner.Payload,
        _ => $"{owner.Qualifier}.{owner.Payload}",
    };

    /// <summary>The name the head's member has: a payload form names its own
    /// member.</summary>
    private static string MemberOf(Owner owner, string form) =>
        form is Payload or QualifiedPayload ? owner.Payload[..owner.Payload.IndexOf('(')] : owner.Member;

    /// <summary>The clause that names the head's rejection as its one channel,
    /// and the rejection a row expects of it.</summary>
    private static (string Clause, string Row) ChannelOf(Owner owner, string form) =>
        owner.Name == ErrorMember && form is Payload or QualifiedPayload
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
            var legal = owner.Name == ErrorMember && WritesOwner(form);
            var other = form == QualifiedPayload ? "E.Bad" : "E.Why(\"other\")";
            body = "union Ev {\n  Hit\n" + (legal ? "  Abort\n" : "") + "}\n\n"
                + "shape Box {\n  N: Integer\n\n  transitions {\n    init { N: 0 }\n\n"
                + $"    Ev {{\n      Hit: _ => with {{ N: N + 1 }}\n        check N < 1 rejects {head}\n"
                + (legal ? $"      Abort: _ => with {{ N: N + 1 }}\n        check N > 0 rejects {other}\n" : "")
                + "    }\n\n    verify \"facts\" {\n      [Ev.Hit] is { N: 1 }\n"
                + (legal ? $"      [Ev.Hit, Ev.Hit] rejects {ChannelOf(owner, form).Row}\n      [Ev.Abort] rejects {other}\n      [Ev.Hit, Ev.Abort] is {{ N: 2 }}\n" : "")
                + "    }\n  }\n}\n";
        }
        else
        {
            body = $"shape Box {{\n  N: Integer\n  check N >= 0 rejects {head}\n}}\n\n";
            // A bare head declares the record's own rejection, which a clause
            // carries as `Box.<name>`; a qualified one raises the owner's. A
            // union case is no channel a clause can name.
            var (clause, row) = WritesOwner(form) ? ChannelOf(owner, form) : ($"Box.{MemberOf(owner, form)}", $"Box.{MemberOf(owner, form)}");
            if ((owner.Name == UnionCase || IsPrivate(owner)) && WritesOwner(form))
                body += "pure Size(n: Integer): Integer\n  verify \"size\" {\n    (0) == 1\n  }\n{\n  return Box { N: 1 }.N + n;\n}\n";
            else if (!(owner.Name == ErrorMember && !WritesOwner(form)))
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
        site == FunctionCheck && shape == NoClause && owner.Name == TwoAliases && !WritesOwner(form);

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
        var atClause = new Expected(DiagnosticCodes.PrivateDeclarationImported, $"  rejects {ChannelOf(owner, form).Clause}\n", "  rejects ".Length);
        return site switch
        {
            // Another module's private owner is TRULIC2176 wherever a head or
            // a clause reaches it; a bare head two private owners declare names each.
            FunctionCheck when IsPrivate(owner) && shape == NoClause =>
                owner.Name == TwoPrivateOwners && !WritesOwner(form)
                    ? [AtHead(DiagnosticCodes.PrivateDeclarationImported), AtHead(DiagnosticCodes.PrivateDeclarationImported)]
                    : [AtHead(DiagnosticCodes.PrivateDeclarationImported)],
            FunctionCheck when IsPrivate(owner) && shape == OwnerClause => [atClause],
            FunctionCheck when IsPrivate(owner) && WritesOwner(form) =>
                [new(DiagnosticCodes.MissingRejectionVerification, "pure Pick("), AtHead(DiagnosticCodes.PrivateDeclarationImported)],
            FactCheck or RecordCheck when IsPrivate(owner) && WritesOwner(form) => [AtHead(DiagnosticCodes.PrivateDeclarationImported)],
            FunctionCheck when owner.Name is not (ErrorMember or UnionCase) && !IsPrivate(owner)
                && form is Payload or QualifiedPayload && shape is NoClause or OwnerClause
                && !Ambiguous(owner, form, site, shape) => [AtHead(DiagnosticCodes.RejectionMessageAsPayload)],
            FunctionCheck => shape switch
            {
                // Two aliases declare the bare name, and no clause picks one.
                NoClause when Ambiguous(owner, form, site, shape) => [AtHead(DiagnosticCodes.AmbiguousRejection)],
                NoClause when owner.Name == UnionCase => [AtHead(DiagnosticCodes.ClosedRejectionSetViolation)],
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
                    WritesOwner(form)
                        ? AtHead(DiagnosticCodes.ClosedRejectionSetViolation)
                        : new(DiagnosticCodes.ClosedRejectionSetViolation, "pure Pick("),
                ],
            },
            FactCheck when owner.Name == ErrorMember && WritesOwner(form) => [],
            FactCheck when WritesOwner(form) => [AtHead(DiagnosticCodes.TypeMismatch)],
            FactCheck => [AtHead(DiagnosticCodes.ProjectionRejectionWithoutContract)],
            // A record's own rejection may not be named like a member of a visible error.
            _ when owner.Name == ErrorMember && !WritesOwner(form) => [AtHead(DiagnosticCodes.DuplicateDeclaration)],
            // A union case is no channel, so no row reaches the false side.
            _ when owner.Name == UnionCase && WritesOwner(form) => [new(DiagnosticCodes.UntakenOutcome, "check N >= 0", "check ".Length)],
            _ => [],
        };
    }

    /// <summary>The text an Unverified row prints for the rejection that the
    /// check of a function with no clause throws. A message an alias's or a
    /// record's rejection writes is not kept.</summary>
    private static string ThrownOf(Owner owner, string form) => (owner.Name, form is Payload or QualifiedPayload) switch
    {
        (ErrorMember, true) => "Why { Reason = x }",
        (ErrorMember, false) => "Bad { }",
        (UnionCase, true) => "Hit { Level = 1 }",
        (UnionCase, false) => "Calm { }",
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
        else if (site == FunctionCheck && shape == NoClause && !IsPrivate(owner)
            && errors is [{ Code: DiagnosticCodes.UntakenOutcome }])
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
                // The owner's clause (but a union's or a private owner's), the
                // error's fact, and the record check but an error's inline name,
                // a union case and a private owner written with its owner.
                [""] = 46,
                [DiagnosticCodes.RejectionMessageAsPayload] = 19,
                // A check no clause closes over a reachable owner, but two
                // aliases' bare name; and a record check raising a union case.
                [DiagnosticCodes.UntakenOutcome] = 15,
                [DiagnosticCodes.ClosedRejectionSetViolation] = 4,
                [DiagnosticCodes.AmbiguousRejection] = 2,
                [DiagnosticCodes.UnknownRejectionChannel] = 4,
                // Another clause, but a private owner written with its owner.
                [$"{DiagnosticCodes.MissingRejectionVerification} {DiagnosticCodes.ClosedRejectionSetViolation}"] = 10 * 4 - 3 * 2,
                [$"{DiagnosticCodes.PrivateDeclarationImported} {DiagnosticCodes.MissingRejectionVerification}"] = 3 * 2,
                [DiagnosticCodes.TypeMismatch] = 6 * 2,
                [DiagnosticCodes.ProjectionRejectionWithoutContract] = 10 * 2,
                [DiagnosticCodes.DuplicateDeclaration] = 2,
                // A private owner: a clause-free head (but two owners' bare
                // name), a clause, and a fact or a record check written with its owner.
                [DiagnosticCodes.PrivateDeclarationImported] = (2 * 4 + 2) + 3 * 4 + 3 * 2 + 3 * 2,
                [$"{DiagnosticCodes.PrivateDeclarationImported} {DiagnosticCodes.PrivateDeclarationImported}"] = 2,
            },
            families);
    }

    /// <summary>The library of the cells below: one alias whose check rejects
    /// with <paramref name="name"/>, and a second declaration a selective
    /// import can name instead.</summary>
    private static string NamesakeLib(string name) => "module Test.Lib\n\n" + NamesakeDeclarations(name);

    /// <summary>The declarations of <see cref="NamesakeLib"/>, for a module
    /// that declares them itself or marks them private.</summary>
    private static string NamesakeDeclarations(string name) => $$"""
        type Code: Integer
          check value > 0 rejects {{name}}
          verify "code" {
            (1) == 1
            (0) rejects {{name}}
          }

        type Free: Integer

        """;

    /// <summary>A clause-free <c>Pick</c> whose check rejects with
    /// <paramref name="head"/>, after <paramref name="declarations"/>.</summary>
    private static string NamesakeConsumer(string import, string declarations, string head) => $$"""
        module Test.Grid

        {{import}}

        {{declarations}}
        pure Pick(n: Integer): Integer
          check n != 7 rejects {{head}}
          verify "pick" {
            (1) == 1
            (7) == 7
          }
        {
          return n;
        }

        """;

    private (List<string> Errors, string Thrown) RunNamesake(string lib, string consumer)
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), lib);
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), consumer);
        var run = VerifyRunner.Run(_root);
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        var thrown = run.Results.SingleOrDefault(r => r.State != VerificationState.Verified)?.Message ?? "";
        return (errors, thrown);
    }

    /// <summary>A bare call whose name is also a function the module calls is
    /// that call, also where an alias's rejection has the name (§4.2): the
    /// check judges the function's result type.</summary>
    [Fact]
    public void ABareCall_ToAFunctionNamedLikeAnAliasRejection_JudgesItsResultType()
    {
        var consumer = NamesakeConsumer("import Test.Lib", """
            pure Worse(x: Integer): String
              verify "w" {
                (1) == "custom"
              }
            {
              return "custom";
            }

            """, "Worse(n)");
        var (errors, thrown) = RunNamesake(NamesakeLib("Worse"), consumer);

        Assert.Equal([$"TRULIC3004 {Position(consumer, "rejects Worse(n)", "rejects ".Length)}"],
            errors.Select(e => string.Join(' ', e.Split(' ')[..2])));
        Assert.Empty(thrown);
    }

    /// <summary>A type case or a built-in case of the name is no case a bare
    /// head names, so the alias's rejection answers it; an alias a selective
    /// import leaves out is named by the refusal.</summary>
    [Theory]
    [InlineData("type case")]
    [InlineData("built-in case")]
    [InlineData("selective import")]
    public void AnAliasRejection_BesideANamesakeThatIsNoCase_OrHidden_HasItsOutcome(string beside)
    {
        var (name, import, declarations) = beside switch
        {
            "type case" => ("Item", "import Test.Lib", "shape Item {\n  X: Integer\n}\n\nunion Box(Item)\n"),
            "built-in case" => ("Monday", "import Test.Lib", ""),
            _ => ("Worse", "import Test.Lib { Free }", ""),
        };
        var consumer = NamesakeConsumer(import, declarations, name);
        var (errors, thrown) = RunNamesake(NamesakeLib(name), consumer);

        var at = Position(consumer, "check n != 7", "check ".Length);
        if (beside == "selective import")
        {
            Assert.Equal(
                [$"TRULIC2001 {Position(consumer, "rejects Worse", "rejects ".Length)} Rejection 'Worse' in function 'Pick' names no visible declaration: "
                    + "'Test.Lib.Code' declares it, and no import brings it in by name."],
                errors);
            return;
        }
        Assert.Equal([$"TRULIC3005 {at}"], errors.Select(e => string.Join(' ', e.Split(' ')[..2])));
        Assert.Equal($"Unexpected rejection: {name}", thrown);
    }

    private const string LibTwoAliases = """
        module Test.Lib

        type Code: Integer
          check value > 0 rejects Worse
          verify "code" {
            (1) == 1
            (0) rejects Worse
          }

        type Rank: Integer
          check value < 100 rejects Worse
          verify "rank" {
            (1) == 1
            (100) rejects Worse
          }

        """;

    /// <summary>A module of functions: <c>Worse</c>, public or private (then
    /// called by a public one), and <c>Other</c>, which an import list can
    /// name instead.</summary>
    private static string FnLib(bool privateWorse) => $$"""
        module Test.Fn

        {{(privateWorse ? "private " : "")}}pure Worse(x: Integer): String
          verify "w" {
            (1) == "{{(privateWorse ? "secret" : "custom")}}"
          }
        {
          return "{{(privateWorse ? "secret" : "custom")}}";
        }

        pure Other(x: Integer): String
          verify "o" {
            (1) == "{{(privateWorse ? "secret" : "custom")}}"
          }
        {
          return Worse(x);
        }

        """;

    /// <summary>
    /// A bare call head (§4.2) is the call to the function the module calls
    /// by that name, as the symbol table binds it: a function of an import
    /// with an alias counts, by its list where it gives one, and another
    /// module's private function does not. Where no function answers, the
    /// head names the alias's rejection; a call that names only a private
    /// function is TRULIC2176, as <c>return Worse(n);</c> is.
    /// </summary>
    [Theory]
    [InlineData("private function beside a public alias")]
    [InlineData("private function alone")]
    [InlineData("private function under the alias's clause")]
    [InlineData("private function beside a local inline name")]
    [InlineData("aliased import beside a public alias")]
    [InlineData("aliased import with an argument of another type")]
    [InlineData("aliased import beside two aliases")]
    [InlineData("aliased import beside a private alias")]
    [InlineData("aliased import alone")]
    [InlineData("aliased import listing the function")]
    [InlineData("aliased import listing another function")]
    [InlineData("aliased import beside a local inline name")]
    [InlineData("aliased import beside a local bare inline name")]
    public void ABareCallHead_IsTheFunctionTheModuleCallsBare(string cell)
    {
        var aliased = cell.StartsWith("aliased", StringComparison.Ordinal);
        var lib = cell switch
        {
            "aliased import beside two aliases" => LibTwoAliases,
            "aliased import beside a private alias" => "module Test.Lib\n\nprivate " + NamesakeDeclarations("Worse"),
            _ => NamesakeLib("Worse"),
        };
        var fnImport = cell switch
        {
            "aliased import listing the function" => "import Test.Fn as F { Worse }",
            "aliased import listing another function" => "import Test.Fn as F { Other }",
            _ when aliased => "import Test.Fn as F",
            _ => "import Test.Fn",
        };
        var libImport = cell.EndsWith("alone", StringComparison.Ordinal) || cell.EndsWith("inline name", StringComparison.Ordinal)
            ? "" : "import Test.Lib\n";
        var local = cell.EndsWith("inline name", StringComparison.Ordinal)
            ? "type Mine: Integer\n  check value > 0 rejects " + (cell.Contains("bare", StringComparison.Ordinal) ? "Worse" : "Worse(\"bad\")")
              + "\n  verify \"mine\" {\n    (1) == 1\n    (0) rejects Worse\n  }\n\n"
            : "";
        var head = cell.EndsWith("inline name", StringComparison.Ordinal) ? "Mine.Worse"
            : cell.EndsWith("another type", StringComparison.Ordinal) ? "Worse(\"x\")" : "Worse(n)";
        var consumer = NamesakeConsumer(libImport + fnImport, local, head);
        if (cell == "private function under the alias's clause")
            consumer = consumer.Replace("  check n != 7", "  rejects Code.Worse\n  check n != 7", StringComparison.Ordinal)
                .Replace("    (7) == 7", "    (7) rejects Code.Worse", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root, "Fn.trulic"), FnLib(privateWorse: !aliased));
        var (errors, thrown) = RunNamesake(lib, consumer);
        var codes = errors.Select(e => string.Join(' ', e.Split(' ')[..2])).ToList();

        var untaken = $"TRULIC3005 {Position(consumer, "check n != 7", "check ".Length)}";
        switch (cell)
        {
            case "private function alone":
                Assert.Equal([$"TRULIC2176 {Position(consumer, "rejects Worse(n)", "rejects ".Length)} 'Worse' is private to module 'Test.Fn': another module cannot use it"], errors);
                break;
            case "private function under the alias's clause":
            case "private function beside a public alias":
            case "aliased import listing another function":
                Assert.Equal([$"TRULIC2172 {Position(consumer, "rejects Worse(n)", "rejects ".Length)}"], codes);
                break;
            case "aliased import beside a local bare inline name":
                // Built clean at base b3e6d718b (BREAKING): the name is also a function F brings in bare.
                Assert.Equal([$"TRULIC2003 {Position(consumer, "value > 0 rejects Worse\n", "value > 0 rejects ".Length)}"], codes);
                break;
            case "aliased import beside a local inline name":
                // The inline name reads as a call to F's Worse (TRULIC2003), and the build stops there.
                Assert.Equal(
                    [$"TRULIC2003 {Position(consumer, "rejects Worse(\"bad\")", "rejects ".Length)}"],
                    codes.Order(StringComparer.Ordinal));
                break;
            case "aliased import with an argument of another type":
                // The call is typed as a call, so its argument is judged in Trulic.
                Assert.Equal([$"TRULIC2115 {Position(consumer, "Worse(\"x\")", "Worse(".Length)}"], codes);
                break;
            default:
                var called = aliased && cell != "aliased import listing another function";
                Assert.Equal([called ? $"TRULIC3004 {Position(consumer, "rejects Worse(n)", "rejects ".Length)}" : untaken], codes);
                Assert.Equal(called ? "" : "Unexpected rejection: Worse", thrown);
                break;
        }
    }


    /// <summary>
    /// An alias's or a record's rejection is named, never built: a braced head
    /// that names one (<c>RejectionHeads.OwnedRejectionAt</c>) is TRULIC2172
    /// wherever it is written, bare or under its owner: a function's check with
    /// or without a clause, a <c>reject</c>, a verify row, and an alias's or a
    /// record's check, also an inline name beside an unimported namesake shape.
    /// A fact's check refuses the owner first (TRULIC2004), since it is no
    /// error, and another module's private owner is TRULIC2176.
    /// </summary>
    [Theory]
    [InlineData("function check", "Code.Worse { Foo: 1 }", "")]
    [InlineData("function check", "Code.Worse {}", "")]
    [InlineData("function check", "Worse { Foo: 1 }", "")]
    [InlineData("function check", "Worse { Foo: 1 }", "unimported shape")]
    [InlineData("function check under a clause", "Code.Worse { Foo: 1 }", "")]
    [InlineData("function check under a clause", "Code.Worse {}", "")]
    [InlineData("function check under a clause", "Worse { Foo: 1 }", "unimported shape")]
    [InlineData("reject", "Code.Worse { Foo: 1 }", "")]
    [InlineData("reject", "Code.Worse {}", "")]
    [InlineData("reject", "Worse {}", "")]
    [InlineData("verify row", "Code.Worse {}", "")]
    [InlineData("verify row", "Worse { Foo: 1 }", "")]
    [InlineData("record check", "Code.Worse { Foo: 1 }", "")]
    [InlineData("record check", "Code.Worse {}", "")]
    [InlineData("record check", "Bad { Foo: 1 }", "unimported shape")]
    [InlineData("alias check", "Code.Worse { Foo: 1 }", "")]
    [InlineData("alias check", "Code.Worse {}", "")]
    [InlineData("alias check", "Bad { Foo: 1 }", "unimported shape")]
    [InlineData("fact check", "Code.Worse { Foo: 1 }", "")]
    [InlineData("fact check", "Code.Worse {}", "")]
    [InlineData("function check", "L.Code.Worse { Foo: 1 }", "private")]
    [InlineData("function check", "Code.Worse { Foo: 1 }", "private")]
    [InlineData("record check", "L.Code.Worse { Foo: 1 }", "private")]
    [InlineData("clause-free reject", "Worse { Foo: 1 }", "")]
    [InlineData("clause-free reject", "Code.Worse { Foo: 1 }", "")]
    [InlineData("clause-free reject", "Worse { Foo: 1 }", "private")]
    [InlineData("clause-free reject", "Worse {}", "private")]
    [InlineData("clause-free reject", "Code.Worse { Foo: 1 }", "private")]
    [InlineData("clause-free reject", "L.Code.Worse { Foo: 1 }", "private")]
    [InlineData("row outside the clause", "Code.Worse { Foo: 1 }", "")]
    [InlineData("alias row", "Big {}", "")]
    public void ABracedHead_OnAFieldlessOwnedRejection_IsRefused(string site, string head, string beside)
    {
        var clause = "  rejects Code.Worse\n  check n != 7 rejects Code.Worse\n";
        var body = site switch
        {
            "function check" => $"pure Pick(n: Integer): Integer\n  check n != 7 rejects {head}\n  verify \"p\" {{\n    (1) == 1\n  }}\n{{\n  return n;\n}}\n",
            "function check under a clause" => $"pure Pick(n: Integer): Integer\n  rejects Code.Worse\n  check n != 7 rejects {head}\n  verify \"p\" {{\n    (1) == 1\n    (7) rejects Code.Worse\n  }}\n{{\n  return n;\n}}\n",
            "reject" => $"pure Pick(n: Integer): Integer\n  rejects Code.Worse\n  verify \"p\" {{\n    (1) == 1\n    (7) rejects Code.Worse\n  }}\n{{\n  if (n == 7) {{\n    reject {head};\n  }}\n  return n;\n}}\n",
            "verify row" => $"pure Pick(n: Integer): Integer\n{clause}  verify \"p\" {{\n    (1) == 1\n    (7) rejects {head}\n  }}\n{{\n  return n;\n}}\n",
            "clause-free reject" => $"pure Pick(n: Integer): Integer\n  verify \"p\" {{\n    (1) == 1\n  }}\n{{\n  if (n == 7) {{\n    reject {head};\n  }}\n  return n;\n}}\n",
            // A foreign alias rejection is outside the clause (TRULIC3004).
            "row outside the clause" => $"error Fault {{\n  Bad\n}}\n\npure Pick(n: Integer): Integer\n  rejects Fault.Bad\n  check n != 7 rejects Fault.Bad\n"
                + $"  verify \"p\" {{\n    (1) == 1\n    (7) rejects Fault.Bad\n    (7) rejects {head}\n  }}\n{{\n  return n;\n}}\n",
            // An alias's row is TRULIC2004's, which refuses any payload on it.
            "alias row" => $"type Small: Integer\n  check value < 50 rejects Big\n  verify \"s\" {{\n    (1) == 1\n    (60) rejects {head}\n  }}\n",
            "record check" => $"shape Box {{\n  N: Integer\n  check N >= 0 rejects {head}\n}}\n",
            "alias check" => $"type Small: Integer\n  check value < 50 rejects {head}\n  verify \"s\" {{\n    (1) == 1\n  }}\n",
            _ => $"union Ev {{\n  Hit\n}}\n\nshape Box {{\n  N: Integer\n\n  transitions {{\n    init {{ N: 0 }}\n\n    Ev {{\n      Hit: _ => with {{ N: N + 1 }}\n        check N < 1 rejects {head}\n    }}\n  }}\n}}\n",
        };
        var code = NamesakeDeclarations("Worse");
        var modules = new List<string>();
        string source;
        if (beside == "private")
        {
            modules.Add("module Test.Lib\n\nprivate " + code);
            source = $"module Test.Grid\n\n{(head.StartsWith("L.", StringComparison.Ordinal) ? "import Test.Lib as L" : "import Test.Lib")}\n\n{body}";
        }
        else
            source = "module Test.Grid\n\n" + code + "\n" + body;
        if (beside == "unimported shape")
            modules.Add($"module Test.Other\n\nshape {head[..head.IndexOf(' ')]} {{\n  X: Integer\n}}\n");
        modules.Add(source);

        var diagnostics = SemanticAnalyzer.Analyze([.. modules.Select(TrulicParser.Parse)]).Diagnostics;
        var errors = diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && (!d.Code.StartsWith("TRULIC3", StringComparison.Ordinal) || site == "row outside the clause"))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}")
            .ToList();

        var at = site.EndsWith("reject", StringComparison.Ordinal) ? Position(source, $"reject {head};", "reject ".Length)
                        : Position(source, $"rejects {head}", "rejects ".Length);
        var expected = beside == "private" ? DiagnosticCodes.PrivateDeclarationImported
            : site is "fact check" or "alias row" ? DiagnosticCodes.TypeMismatch
            : site == "row outside the clause" ? DiagnosticCodes.ClosedRejectionSetViolation
            : DiagnosticCodes.RejectionMessageAsPayload;
        Assert.Equal([$"{expected} {at}"], errors);
        if (expected == DiagnosticCodes.RejectionMessageAsPayload)
        {
            var named = head[..head.IndexOf(' ')];
            var refused = diagnostics.Single(d => d.Code == DiagnosticCodes.RejectionMessageAsPayload);
            Assert.Equal($"Rejection '{named}' carries no fields: the rejection of an alias or a record is named, never built.", refused.Message);
            Assert.Equal($"Write `{named}`.", refused.Help);
        }
    }

    /// <summary>
    /// A function's row that writes a message on the alias rejection its
    /// clause carries is refused twice, as at base: the message is no payload
    /// (TRULIC2172), and the rejection takes no argument (TRULIC2096). A union
    /// that declares a case of the same name does not hide it: the clause
    /// decides what the row names.
    /// </summary>
    [Theory]
    [InlineData("beside a union namesake", "Worse(\"unchecked\")")]
    [InlineData("alone", "Worse(\"unchecked\")")]
    [InlineData("alone", "Code.Worse(\"unchecked\")")]
    public void AMessageOnTheClausesAliasRejection_InARow_IsRefused(string beside, string row)
    {
        var source = "module Test.Grid\n\n" + NamesakeDeclarations("Worse") + "\n"
            + (beside == "alone" ? "" : "union Mood {\n  Worse(Reason: String)\n}\n\n")
            + "pure Pick(n: Integer): Integer\n  rejects Code.Worse\n  check n != 7 rejects Code.Worse\n"
            + $"  verify \"pick\" {{\n    (1) == 1\n    (7) rejects {row}\n  }}\n{{\n  return n;\n}}\n";

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}")
            .Order(StringComparer.Ordinal);

        var at = Position(source, $"rejects {row}", "rejects ".Length);
        Assert.Equal([$"{DiagnosticCodes.PositionalVariantArity} {at}", $"{DiagnosticCodes.RejectionMessageAsPayload} {at}"], errors);
    }

    /// <summary>A clause-free function's <c>reject</c> over another module's
    /// private alias, with or without its owner or a message, is one
    /// TRULIC2176 at the head (it failed in the host).</summary>
    [Theory]
    [InlineData("Worse")]
    [InlineData("Code.Worse")]
    [InlineData("Worse(\"x\")")]
    [InlineData("Code.Worse(\"x\")")]
    public void AClauseFreeReject_OverAPrivateOwner_IsTRULIC2176(string head)
    {
        var lib = "module Test.Lib\n\nprivate " + NamesakeDeclarations("Worse");
        var source = "module Test.Grid\n\nimport Test.Lib\n\npure Pick(n: Integer): Integer\n  verify \"p\" {\n    (1) == 1\n  }\n"
            + $"{{\n  if (n == 7) {{\n    reject {head};\n  }}\n  return n;\n}}\n";

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(lib), TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}");

        Assert.Equal([$"{DiagnosticCodes.PrivateDeclarationImported} {Position(source, $"reject {head};", "reject ".Length)}"], errors);
    }

    /// <summary>The module's own private alias is no foreign owner: every form
    /// of a clause-free head over it throws its rejection. Text is TRULIC2172.</summary>
    [Theory]
    [InlineData("Worse")]
    [InlineData("Code.Worse")]
    [InlineData("Worse(\"x\")")]
    [InlineData("Code.Worse(\"x\")")]
    public void AHead_OverTheModulesOwnPrivateAlias_RespectsTheMessageBoundary(string head)
    {
        var consumer = NamesakeConsumer("", "private " + NamesakeDeclarations("Worse"), head);
        File.WriteAllText(Path.Combine(_root, "Grid.trulic"), consumer);
        var run = VerifyRunner.Run(_root);

        if (head.Contains('('))
        {
            Assert.Equal([$"TRULIC2172@{Position(consumer, $"rejects {head}", "rejects ".Length)}"],
                run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
            return;
        }
        Assert.Equal([$"TRULIC3005@{Position(consumer, "check n != 7", "check ".Length)}"],
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        Assert.Equal("Unexpected rejection: Worse", run.Results.Single(r => r.State != VerificationState.Verified).Message);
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
