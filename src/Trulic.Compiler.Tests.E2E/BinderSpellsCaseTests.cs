using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A pattern is read by the case of its first letter (ADR-0040), so
/// <c>draft =&gt;</c> over a <c>Status</c> that declares <c>Draft</c> binds every
/// value. <c>TRULIC2190</c> warns at such a name (#1364): at the top of an arm
/// of <c>match</c> in both forms, at the top of a <c>table</c> cell, below the
/// top, over each owner of cases, and at the top of an arm of the handling
/// form against the callee's kinds. Each warned program still compiles and
/// its rows pass; a name that spells no case of its position is silent.
/// </summary>
public sealed class BinderSpellsCaseTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-binder-case-" + Guid.NewGuid().ToString("N"));

    public BinderSpellsCaseTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    [AxisWithNoOwner(
        "the pattern positions a lowercase name binds in, from §4.7.6: the top of an arm of match "
        + "in the expression and the statement form, the top of a table cell, the payload of "
        + "Some in an arm and in a cell, a positional payload, a field of a by-name payload, and "
        + "a field of a shape pattern")]
    public enum BinderPosition
    {
        MatchExpression,
        MatchStatement,
        TableCell,
        OptionPayload,
        OptionPayloadInACell,
        VariantPayload,
        FieldPayload,
        ShapeField,
    }

    [AxisWithNoOwner(
        "the owners of cases a pattern position can have, from §3.5 and §4.7.6: a union, an enum, "
        + "an error value, an alias of a union, a generic union, a union with a type case, a union "
        + "another module declares, a built-in union, and Option")]
    public enum BinderOwner { Union, Enum, ErrorValue, AliasOfUnion, GenericUnion, TypeCase, ImportedUnion, BuiltInUnion, Option }

    private const string Status = """
        union Status {
          Draft
          Paid
        }
        """;

    private const string StatusWarning =
        "`draft` binds the value, so it matches every `Status`; the variant is `Draft`. "
        + "Write `Draft` to match the variant, or rename `draft` to keep the binding.";

    /// <summary>One owner of cases: its declarations, the type a position
    /// holds, a value of it for a row, the name that spells one of its cases,
    /// and the words the warning uses.</summary>
    private sealed record OwnerOf(string Decls, string Type, string Value, string Binder, string Case, string Noun, string? Lib = null);

    private static OwnerOf Of(BinderOwner owner) => owner switch
    {
        BinderOwner.Union => new(Status, "Status", "Status.Draft", "draft", "Draft", "variant"),
        BinderOwner.Enum => new("enum Tier {\n  Gold\n  Silver\n}", "Tier", "Tier.Gold", "gold", "Gold", "member"),
        BinderOwner.ErrorValue => new("error Fault {\n  Empty\n  Full\n}", "Fault", "Fault.Empty", "empty", "Empty", "kind"),
        BinderOwner.AliasOfUnion => new(Status + "\n\ntype St: Status", "St", "Status.Draft", "draft", "Draft", "variant"),
        BinderOwner.GenericUnion => new("union Hold<T> {\n  Full(V: T)\n  Empty\n}", "Hold<Integer>", "Hold.Empty", "empty", "Empty", "variant"),
        BinderOwner.TypeCase => new("shape Card {\n  N: Integer\n}\n\nunion Payment(Card) {\n  Cash\n}", "Payment", "Payment.Cash", "card", "Card", "case"),
        BinderOwner.ImportedUnion => new("import B.L { Status }", "Status", "Status.Draft", "draft", "Draft", "variant", "module B.L\n\n" + Status),
        BinderOwner.BuiltInUnion => new("", "DayOfWeek", "DayOfWeek.Monday", "monday", "Monday", "variant"),
        BinderOwner.Option => new("", "Option<Integer>", "None", "none", "None", "case"),
        _ => throw new ArgumentOutOfRangeException(nameof(owner)),
    };

    public static TheoryData<BinderPosition, BinderOwner> Cells()
    {
        var data = new TheoryData<BinderPosition, BinderOwner>();
        foreach (var position in Enum.GetValues<BinderPosition>())
            foreach (var owner in Enum.GetValues<BinderOwner>())
                data.Add(position, owner);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ANameThatSpellsACase_WarnsWithItsOwnersNoun_AndTheProgramRuns(BinderPosition position, BinderOwner owner)
    {
        var of = Of(owner);
        var sources = Sources(position, of, of.Binder);

        var (line, column) = FindName(sources[^1], of.Binder);
        Assert.Equal(
            [$"TRULIC2190 {line}:{column} " + Warning(of.Binder, of.Type, of.Noun, of.Case)],
            Analyze(sources).Select(Render));
        AssertRuns(sources);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ANameThatSpellsNoCase_IsSilent_AndTheProgramRuns(BinderPosition position, BinderOwner owner)
    {
        var sources = Sources(position, Of(owner), "other");

        Assert.Empty(Analyze(sources));
        AssertRuns(sources);
    }

    /// <summary><c>some</c> spells the other case of an <c>Option</c>.</summary>
    [Fact]
    public void SomeOverAnOption_NamesTheCase()
    {
        var sources = Sources(BinderPosition.MatchExpression, Of(BinderOwner.Option) with { Value = "Some(1)" }, "some");

        var (line, column) = FindName(sources[^1], "some");
        Assert.Equal(
            [$"TRULIC2190 {line}:{column} " + Warning("some", "Option<Integer>", "case", "Some")],
            Analyze(sources).Select(Render));
        AssertRuns(sources);
    }

    /// <summary>The handling form compares a name at the top of an arm with
    /// the callee's kinds first, then the cases of its success value.</summary>
    [Fact]
    public void AnArmOfTheHandlingForm_NamesTheKind()
    {
        var source = Handling("empty");

        var (line, column) = Find(source, "empty =>");
        Assert.Equal(
            [
                $"TRULIC2190 {line}:{column} `empty` binds the success value; the kind of `Fault` is `Empty`. "
                + "Write `Empty` to handle the kind, or rename `empty` to keep the binding.",
            ],
            Analyze(source).Where(d => d.Code == DiagnosticCodes.BinderSpellsCase).Select(Render));
    }

    [Fact]
    public void AnArmOfTheHandlingForm_NamesACaseOfTheSuccessValue()
    {
        var source = Handling("draft");

        var (line, column) = Find(source, "draft =>");
        Assert.Equal(
            [$"TRULIC2190 {line}:{column} {StatusWarning}"],
            Analyze(source).Where(d => d.Code == DiagnosticCodes.BinderSpellsCase).Select(Render));
    }

    /// <summary>A rename silences the warning, so no configuration turns it
    /// off, as for TRULIC2049.</summary>
    [Fact]
    public void TheWarning_IsNonOverridable() =>
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.BinderSpellsCase));

    /// <summary>The unreachable arm after the binder keeps its own warning.</summary>
    [Fact]
    public void TheLateUnreachableArm_StaysBesideTheWarning()
    {
        var source = $$"""
            module B.T

            {{Status}}

            pure F(s: Status): Integer
              verify "f" {
                (Status.Draft) == 1
              }
            {
              return match s {
                draft => 1
                Paid => 2
              };
            }
            """;

        var (line, column) = Find(source, "draft =>");
        Assert.Equal(
            [
                $"TRULIC2049 {line + 1}:5 Match arm 2 is unreachable because arm 1 binds 'draft', which matches all values",
                $"TRULIC2190 {line}:{column} {StatusWarning}",
            ],
            Analyze(source).Select(Render).Order(StringComparer.Ordinal));
    }

    /// <summary>Two names that each spell a case: both warn, and the second
    /// arm also keeps TRULIC2049.</summary>
    [Fact]
    public void TwoNamesThatSpellCases_BothWarn_BesideTheUnreachableArm()
    {
        var source = $$"""
            module B.T

            {{Status}}

            pure F(s: Status): Integer
              verify "f" {
                (Status.Draft) == 1
              }
            {
              return match s {
                draft => 1
                paid => 2
              };
            }
            """;

        var (line, column) = FindName(source, "draft");
        Assert.Equal(
            [
                $"TRULIC2049 {line + 1}:5 Match arm 2 is unreachable because arm 1 binds 'draft', which matches all values",
                $"TRULIC2190 {line}:{column} {StatusWarning}",
                $"TRULIC2190 {line + 1}:{column} " + Warning("paid", "Status", "variant", "Paid"),
            ],
            Analyze(source).Select(Render).Order(StringComparer.Ordinal));
    }

    /// <summary>A guard does not silence the rule, and an arm after the
    /// binder is read too, though it can never run.</summary>
    [Fact]
    public void AGuardedArmAndAnUnreachableArm_BothWarn()
    {
        var source = $$"""
            module B.G

            {{Status}}

            pure F(s: Status, b: Boolean): Integer
              verify "f" {
                (Status.Draft, true) == 1
                (Status.Draft, false) == 2
              }
            {
              return match s {
                draft when b => 1
                paid => 2
              };
            }
            """;

        var (line, column) = Find(source, "draft when");
        Assert.Equal(
            [
                $"TRULIC2190 {line}:{column} {StatusWarning}",
                $"TRULIC2190 {line + 1}:{column} " + Warning("paid", "Status", "variant", "Paid"),
            ],
            Analyze(source).Select(Render));
        AssertRuns(source);
    }

    /// <summary>The unreachable row after the binder keeps its own warning.</summary>
    [Fact]
    public void TheLateUnreachableRow_StaysBesideTheWarning()
    {
        var source = $$"""
            module B.T

            {{Status}}

            pure F(s: Status): Integer
              verify "f" {
                (Status.Draft) == 1
              }
            {
              return table (s) {
                (draft) => 1
                (Paid) => 2
              };
            }
            """;

        var (line, column) = Find(source, "draft)");
        Assert.Equal(
            [
                $"TRULIC2013 {line + 1}:5 Table row 2 is unreachable because row 1 matches all cases",
                $"TRULIC2190 {line}:{column} {StatusWarning}",
            ],
            Analyze(source).Select(Render).Order(StringComparer.Ordinal));
    }

    /// <summary>A name that differs by more than the
    /// case of a letter, a name over a union that does not declare the case,
    /// a name like a field or a type of the payload, and a name over a
    /// position with no cases stay silent, and each program runs.</summary>
    [Theory]
    [InlineData("drafts => 1", "Status", "Status.Draft")]
    [InlineData("_draft => 1", "Status", "Status.Draft")]
    [InlineData("draft => 1", "Integer", "1")]
    [InlineData("draft => 1", "Other", "Other.Ready")]
    [InlineData("Sent(channel) => 1", "Message", "Message.Sent(Channel.Email)")]
    public void ANameThatSpellsNoCaseOfItsPosition_IsSilent_AndTheProgramRuns(string arm, string type, string value)
    {
        var source = $$"""
            module B.S

            {{Status}}

            union Other {
              Ready
              Done
            }

            union Channel {
              Email
              Sms
            }

            union Message {
              Sent(Channel: Channel)
            }

            pure F(s: {{type}}): Integer
              verify "f" {
                ({{value}}) == 1
              }
            {
              return match s {
                {{arm}}
              };
            }
            """;

        Assert.Empty(Analyze(source));
        AssertRuns(source);
    }

    [Fact]
    public void ANameAfterACase_IsSilent_AndTheProgramRuns()
    {
        var source = $$"""
            module B.C

            {{Status}}

            pure F(s: Status): Integer
              verify "f" {
                (Status.Draft) == 1
                (Status.Paid) == 0
              }
            {
              return match s {
                Draft draft => 1
                Paid => 0
              };
            }
            """;

        Assert.Empty(Analyze(source));
        AssertRuns(source);
    }

    [Fact]
    public void ANameAfterANestedCase_IsSilent_AndTheProgramRuns()
    {
        var source = Sources(BinderPosition.OptionPayload, Of(BinderOwner.Union), "Draft d")[0]
            .Replace("None => 0", "_ => 0", StringComparison.Ordinal);

        Assert.Empty(Analyze(source));
        AssertRuns(source);
    }

    /// <summary>A subject the typing pass gives no type has no cases to
    /// compare with. The program is refused for its own reason, so it does
    /// not run.</summary>
    [Fact]
    public void ANameOverAnUntypedSubject_IsSilent()
    {
        var source = $$"""
            module B.U

            {{Status}}

            pure F(n: Integer): Integer
              verify "f" {
                (1) == 1
              }
            {
              return match Nothing(n) {
                draft => 1
              };
            }
            """;

        var diagnostics = Analyze(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BinderSpellsCase);
    }

    /// <summary>A name that spells both a kind and a case of the success
    /// value names the kind: the arm is read as the handling form's arm
    /// first.</summary>
    [Fact]
    public void AnArmOfTheHandlingForm_NamesTheKindBeforeACaseOfTheSuccessValue()
    {
        var source = """
            module B.H

            union Status {
              Draft
              Empty
            }

            error Fault {
              Empty
            }

            pure Risky(n: Integer): Status
              rejects Fault
              verify "risky" {
                (1) == Status.Draft
                (-1) rejects Fault.Empty
              }
            {
              if (n < 0) {
                reject Fault.Empty;
              }
              return Status.Draft;
            }

            pure F(n: Integer): Integer
              verify "f" {
                (1) == 1
                (-1) == 0
              }
            {
              return match Risky(n) {
                Empty => 0
                empty => 1
              };
            }
            """;

        var (line, column) = FindName(source, "empty");
        Assert.Equal(
            [
                $"TRULIC2190 {line}:{column} `empty` binds the success value; the kind of `Fault` is `Empty`. "
                + "Write `Empty` to handle the kind, or rename `empty` to keep the binding.",
            ],
            Analyze(source).Where(d => d.Code == DiagnosticCodes.BinderSpellsCase).Select(Render));
    }

    /// <summary>An explicit alias call whose checks reject on two owners is
    /// the handling form too (§4.7.6): the kinds of each owner are read and
    /// the message names the owner of the kind. Where both owners declare the
    /// name, the bare kind is refused (TRULIC2170), so the message names each
    /// qualified spelling.</summary>
    [Theory]
    [InlineData("Bad", "Over", "over",
        "`over` binds the success value; the kind of `High` is `Over`. Write `Over` to handle the kind, or rename `over` to keep the binding.")]
    [InlineData("Bad", "Over", "bad",
        "`bad` binds the success value; the kind of `Low` is `Bad`. Write `Bad` to handle the kind, or rename `bad` to keep the binding.")]
    [InlineData("Bad", "Bad", "bad",
        "`bad` binds the success value; `Low` and `High` each declare the kind `Bad`. Write `Low.Bad` or `High.Bad` to handle a kind, or rename `bad` to keep the binding.")]
    public void AnAliasCallOfTwoOwners_NamesTheOwnerOfTheKind(string lowKind, string highKind, string binder, string message)
    {
        var source = $$"""
            module B.A

            error Low {
              {{lowKind}}
            }

            error High {
              {{highKind}}
            }

            type Band: Integer
              check value >= 0 rejects Low.{{lowKind}}
              check value < 10 rejects High.{{highKind}}

            pure F(i: Integer): Integer
              verify "f" {
                (0) == 0
                (9) == 9
                (-1) == -100
                (10) == -200
              }
            {
              return match Band(i) {
                Low.{{lowKind}} => -100
                High.{{highKind}} => -200
                {{binder}} => {{binder}}.Value
              };
            }
            """;

        var (line, column) = FindName(source, binder + " =>");
        Assert.Equal(
            [$"TRULIC2190 {line}:{column} {message}"],
            Analyze(source).Select(Render));
        AssertRuns(source);
    }

    /// <summary>A name below the head of another union's variant has no slot
    /// (TRULIC2098 refuses the arm), so it is silent: the arm can never
    /// match, and the rename it would ask for fixes nothing.</summary>
    [Fact]
    public void ANameBelowTheHeadOfAnotherUnion_IsSilent()
    {
        var source = $$"""
            module B.O

            {{Status}}

            enum Tier {
              Gold
              Silver
            }

            union Wrap {
              Holds(S: Status)
              Gone
            }

            union Other {
              Keeps(T: Tier)
              Nada
            }

            pure F(x: Wrap): Integer
              verify "f" {
                (Wrap.Gone) == 0
              }
            {
              return match x {
                Keeps(gold) => 1
                _ => 0
              };
            }
            """;

        var diagnostics = Analyze(source);
        Assert.Contains(diagnostics, d => d.Code == "TRULIC2098");
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BinderSpellsCase);
    }

    /// <summary>The operand of a comparison or a sign binds nothing, so a
    /// lowercase operand that spells a case is refused for its own reason and
    /// gets no warning.</summary>
    [Theory]
    [InlineData("< silver => 1")]
    [InlineData("-gold => 1")]
    [InlineData(">= gold => 1")]
    public void AnOperandOfAComparisonOrASign_IsNotABinder(string arm)
    {
        var source = $$"""
            module B.C

            enum Tier {
              Gold
              Silver
            }

            pure F(t: Tier): Integer
              verify "f" {
                (Tier.Gold) == 0
              }
            {
              return match t {
                {{arm}}
                _ => 0
              };
            }
            """;

        var diagnostics = Analyze(source);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.BinderSpellsCase);
    }

    /// <summary>The kinds are read at the top of a handling arm only: a name
    /// below `Some` binds the payload of the success value, so a kind it
    /// spells is not named.</summary>
    [Fact]
    public void ANameBelowTheTopOfAHandlingArm_DoesNotNameAKind()
    {
        var source = """
            module B.K

            error Fault {
              Empty
            }

            pure Risky(n: Integer): Option<Integer>
              rejects Fault
              verify "risky" {
                (1) == Some(1)
                (0) == None
                (-1) rejects Fault.Empty
              }
            {
              if (n < 0) {
                reject Fault.Empty;
              }
              if (n == 0) {
                return None;
              }
              return Some(n);
            }

            pure F(n: Integer): Integer
              verify "f" {
                (1) == 1
                (0) == 2
                (-1) == 0
              }
            {
              return match Risky(n) {
                Fault.Empty => 0
                Some(empty) => empty
                _ => 2
              };
            }
            """;

        Assert.DoesNotContain(Analyze(source), d => d.Code == DiagnosticCodes.BinderSpellsCase);
    }

    /// <summary>A type case with type arguments is spelled by its type's
    /// name, and the message names the whole case.</summary>
    [Fact]
    public void ANameThatSpellsAGenericTypeCase_NamesTheWholeCase()
    {
        var source = """
            module B.G

            shape Money {
              Cents: Integer
            }

            union Amount(Money, List<Money>) {
              Nothing
            }

            pure F(a: Amount): Integer
              verify "f" {
                (Amount.Nothing) == 1
              }
            {
              return match a {
                list => 1
              };
            }
            """;

        var (line, column) = FindName(source, "list");
        Assert.Equal(
            [$"TRULIC2190 {line}:{column} " + Warning("list", "Amount", "case", "List<Money>")],
            Analyze(source).Select(Render));
    }

    private static string Warning(string binder, string type, string noun, string name) =>
        $"`{binder}` binds the value, so it matches every `{type}`; the {noun} is `{name}`. "
        + $"Write `{name}` to match the {noun}, or rename `{binder}` to keep the binding.";

    private static string[] Sources(BinderPosition position, OwnerOf of, string binder)
    {
        var main = $$"""
            module B.P

            {{of.Decls}}

            {{Body(position, of, binder)}}
            """;
        return of.Lib is null ? [main] : [of.Lib, main];
    }

    private static string Body(BinderPosition position, OwnerOf of, string binder) => position switch
    {
        BinderPosition.MatchExpression => $$"""
            pure F(s: {{of.Type}}): Integer
              verify "f" {
                ({{of.Value}}) == 1
              }
            {
              return match s {
                {{binder}} => 1
              };
            }
            """,
        BinderPosition.MatchStatement => $$"""
            pure F(s: {{of.Type}}): Integer
              verify "f" {
                ({{of.Value}}) == 1
              }
            {
              match s {
                {{binder}} => {
                  return 1;
                }
              };
            }
            """,
        BinderPosition.TableCell => $$"""
            pure F(s: {{of.Type}}): Integer
              verify "f" {
                ({{of.Value}}) == 1
              }
            {
              return table (s) {
                ({{binder}}) => 1
              };
            }
            """,
        BinderPosition.OptionPayload => $$"""
            pure F(o: Option<{{of.Type}}>): Integer
              verify "f" {
                (Some({{of.Value}})) == 1
                (None) == 0
              }
            {
              return match o {
                Some({{binder}}) => 1
                None => 0
              };
            }
            """,
        BinderPosition.OptionPayloadInACell => $$"""
            pure F(o: Option<{{of.Type}}>): Integer
              verify "f" {
                (Some({{of.Value}})) == 1
                (None) == 0
              }
            {
              return table (o) {
                (Some({{binder}})) => 1
                (None) => 0
              };
            }
            """,
        BinderPosition.VariantPayload => $$"""
            union Wrap {
              Holds(S: {{of.Type}})
              Gone
            }

            pure F(x: Wrap): Integer
              verify "f" {
                (Wrap.Holds({{of.Value}})) == 1
                (Wrap.Gone) == 0
              }
            {
              return match x {
                Holds({{binder}}) => 1
                Gone => 0
              };
            }
            """,
        BinderPosition.FieldPayload => $$"""
            union Wrap {
              Pair(S: {{of.Type}}, N: Integer)
              Gone
            }

            pure F(x: Wrap): Integer
              verify "f" {
                (Wrap.Pair { S: {{of.Value}}, N: 1 }) == 1
                (Wrap.Gone) == 0
              }
            {
              return match x {
                Pair { S: {{binder}}, N: _ } => 1
                Gone => 0
              };
            }
            """,
        BinderPosition.ShapeField => $$"""
            shape Order {
              S: {{of.Type}}
              N: Integer
            }

            pure F(o: Order): Integer
              verify "f" {
                (Order { S: {{of.Value}}, N: 1 }) == 1
              }
            {
              return match o {
                Order { S: {{binder}}, N: _ } => 1
              };
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    private static (int Line, int Column) FindName(string source, string name)
    {
        var lines = source.Split('\n');
        var pattern = new System.Text.RegularExpressions.Regex($@"(?<![A-Za-z_.]){name}(?![A-Za-z_])");
        for (var i = 0; i < lines.Length; i++)
            if (pattern.Match(lines[i]) is { Success: true } match)
                return (i + 1, match.Index + 1);
        throw new InvalidOperationException($"'{name}' is not in the module");
    }

    private static string Handling(string binder) => $$"""
        module B.H

        {{Status}}

        error Fault {
          Empty
        }

        pure Risky(n: Integer): Status
          rejects Fault
          verify "risky" {
            (1) == Status.Draft
            (-1) rejects Fault.Empty
          }
        {
          if (n < 0) {
            reject Fault.Empty;
          }
          return Status.Draft;
        }

        pure F(n: Integer): Integer
          verify "f" {
            (1) == 1
            (-1) == 0
          }
        {
          return match Risky(n) {
            Fault.Empty => 0
            {{binder}} => 1
          };
        }
        """;

    private void AssertRuns(params string[] sources)
    {
        foreach (var file in Directory.GetFiles(_root))
            File.Delete(file);
        for (var i = 0; i < sources.Length; i++)
            File.WriteAllText(Path.Combine(_root, $"M{i}.trulic"), sources[i]);

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // The decision-table encoder refuses the coverage claim of a table
        // whose cell binds a name, on main too; the rows still run.
        var rows = run.Results.Where(r => r.Claim != ModuleVcClaim.DecisionTableCoverage).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static (int Line, int Column) Find(string source, string text)
    {
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var at = lines[i].IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
                return (i + 1, at + 1);
        }
        throw new InvalidOperationException($"'{text}' is not in the module");
    }

    private static string Render(Diagnostic d) => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}";

    private static List<Diagnostic> Analyze(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics
            .Where(d => d.Code != "TRULIC9001")
            .ToList();
}
