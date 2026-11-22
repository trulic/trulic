using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Every pattern position crossed with every kind of subject and every
/// spelling of a pattern (#1108, #1130, #1134). A qualified name that is not a
/// variant of the position's type is refused with TRULIC2131. A variant of the
/// position's own union or enum, qualified or bare, and a literal or a
/// comparison over an alias of a number, compile and run.
/// <para>
/// The cells are derived from the axes. <see cref="OmissionOf"/> names each
/// cell the language cannot write, with the reason. A union or enum subject
/// takes its own variant; a variant of another union there is TRULIC2098, and a
/// value path there is TRULIC2131, at every position, the <c>Some(…)</c>
/// payloads and the field of a shape destructure included. A value path is
/// rooted at a declared example or at a parameter.
/// </para>
/// <para>
/// A refused cell also asserts that the host refuses the emitted program, so
/// the rule never turns away a program that compiles. The host code is not
/// pinned: it depends on the C# type at the position (a constant of that type
/// is expected, or a conversion to it fails), and not on the Trulic rule.
/// </para>
/// </summary>
public sealed partial class PatternPositionGridTests : IDisposable
{
    private const string Code = "TRULIC2131";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-pattern-position-" + Guid.NewGuid().ToString("N"));

    public PatternPositionGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>The library: a shape the application never imports with an
    /// alias over it that it does import, and a union with an alias over it.</summary>
    private const string Lib = """
        module Test.Lib

        shape Kept {
          Count: Integer

          example Sample {
            Count: 3
          }
        }

        type Hidden: Kept

        union Phase {
          Open
          Closed
        }

        type Tint: Phase
        """;

    private const string AppHeader = """
        module Test.App

        import Test.Lib { Hidden, Phase, Tint }

        shape Holder {
          Count: Integer
          Label: String

          example Sample {
            Count: 3
            Label: "abc"
          }
        }

        entity Ticket {
          Id: Uuid
          N: Integer
        }

        type Box: Holder

        type Amount: Integer

        union Status {
          Draft
          Live
        }

        type Mode: Status

        union Color {
          Red
          Blue
        }

        enum Channel {
          Web
          Store
          Phone
        }

        type Via: Channel


        """;

    /// <summary>What a kind of subject is: a type with no variants, which
    /// refuses a qualified name; a union, which takes its own variant; or an
    /// alias over a number, which takes a literal and a comparison.</summary>
    private enum Takes
    {
        Refusal,
        OwnVariant,
        Literal,
    }

    /// <summary>A kind of subject: the type a position declares, the type a
    /// refusal names (an alias names its base union or type), what it takes, the
    /// variant a union kind spells, two values for a verify row (one the
    /// pattern matches and one it does not), and a variant of another union
    /// with that union's name. A Color Color subject is named like its
    /// type.</summary>
    private sealed record SubjectKind(
        string Name,
        string Type,
        string MessageType,
        Takes Takes,
        string Variant = "",
        string Matching = "",
        string Other = "",
        bool Intrinsic = false,
        bool ColorColor = false,
        string Foreign = "Color.Red")
    {
        /// <summary>The variant without its union: a bare name at a payload
        /// position whose type declares it names that variant.</summary>
        public string Bare => Variant[(Variant.LastIndexOf('.') + 1)..];
    }

    private static IEnumerable<SubjectKind> Kinds()
    {
        yield return new("built-in scalar", "Integer", "Integer", Takes.Refusal);
        yield return new("shape", "Holder", "Holder", Takes.Refusal);
        yield return new("entity", "Ticket", "Ticket", Takes.Refusal);
        yield return new("alias with a visible base", "Box", "Holder", Takes.Refusal);
        yield return new("alias with a hidden base", "Hidden", "Kept", Takes.Refusal);
        yield return new("intrinsic result", "Integer", "Integer", Takes.Refusal, Intrinsic: true);
        yield return new("local union", "Status", "Status", Takes.OwnVariant,
            "Status.Draft", "Status.Draft", "Status.Live");
        yield return new("imported union", "Phase", "Phase", Takes.OwnVariant,
            "Phase.Open", "Phase.Open", "Phase.Closed", Foreign: "Status.Draft");
        yield return new("value spelled like its union", "Phase", "Phase", Takes.OwnVariant,
            "Phase.Open", "Phase.Open", "Phase.Closed", ColorColor: true, Foreign: "Status.Draft");
        yield return new("value spelled like its local union", "Status", "Status", Takes.OwnVariant,
            "Status.Draft", "Status.Draft", "Status.Live", ColorColor: true);
        yield return new("alias over a union", "Mode", "Status", Takes.OwnVariant,
            "Status.Draft", "Mode(Status.Draft)", "Mode(Status.Live)");
        yield return new("imported alias over an imported union", "Tint", "Phase", Takes.OwnVariant,
            "Phase.Open", "Tint(Phase.Open)", "Tint(Phase.Closed)", Foreign: "Status.Draft");
        yield return new("intrinsic union result", "Status", "Status", Takes.OwnVariant,
            "Status.Draft", "Status.Draft", "Status.Live", Intrinsic: true);
        yield return new("local enum", "Channel", "Channel", Takes.OwnVariant,
            "Channel.Web", "Channel.Web", "Channel.Store", Foreign: "Status.Draft");
        yield return new("alias over an enum", "Via", "Channel", Takes.OwnVariant,
            "Channel.Web", "Via(Channel.Web)", "Via(Channel.Store)", Foreign: "Status.Draft");
        foreach (var domain in VariantDomains.BuiltInUnionDomains)
        {
            var variant = $"{domain.Name}.{domain.EffectiveVariants[0].Name}";
            yield return new($"built-in union {domain.Name}", domain.Name, domain.Name, Takes.OwnVariant,
                variant, variant, $"{domain.Name}.{domain.EffectiveVariants[1].Name}", Foreign: "Status.Draft");
        }
        yield return new("alias over a number", "Amount", "", Takes.Literal);
    }

    /// <summary>A pattern position: its template over the subject <c>{s}</c>
    /// and the pattern <c>{p}</c>, the type of the parameter it matches and of
    /// the payload <c>V</c> of <c>Slot.S</c> over a kind's type <c>{t}</c>, how
    /// a refusal names it, whether it is a payload, and how a verify row builds
    /// a value from <c>{v}</c>.</summary>
    private sealed record Position(
        string Name,
        string Template,
        string ParameterType,
        string SlotType,
        string Describes,
        bool AtPayload,
        string Input,
        string ForeignText);

    private static readonly Position[] Positions =
    [
        new("arm", "match {s} {\n    {p} => 1\n    _ => 0\n  }", "{t}", "{t}",
            "the match subject '{s}'", false, "{v}", "match subject '{s}'"),
        new("table row", "table ({s}) {\n    ({p}) => 1\n    (_) => 0\n  }", "{t}", "{t}",
            "the table input '{s}'", false, "{v}", "table input '{s}'"),
        new("positional payload", "match {s} {\n    S({p}) => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S(1)'", true, "Slot.S({v})", Field),
        new("qualified payload", "match {s} {\n    Slot.S({p}) => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S(1)'", true, "Slot.S({v})", Field),
        new("named payload", "match {s} {\n    S { V: {p} } => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S.V'", true, "Slot.S({v})", Field),
        new("Option payload", "match {s} {\n    Some({p}) => 1\n    _ => 0\n  }", "Option<{t}>", "{t}",
            "the pattern position 'Some(…)'", true, "Some({v})", SomePayload),
        new("Option in a payload", "match {s} {\n    S(Some({p})) => 1\n    _ => 0\n  }", "Slot", "Option<{t}>",
            "the pattern position 'Some(…)'", true, "Slot.S(Some({v}))", Field),
        new("payload in an Option", "match {s} {\n    Some(S({p})) => 1\n    _ => 0\n  }", "Option<Slot>", "{t}",
            "the pattern position 'S(1)'", true, "Some(Slot.S({v}))", Field),
        new("Option of an Option", "match {s} {\n    Some(Some({p})) => 1\n    _ => 0\n  }",
            "Option<Option<{t}>>", "{t}", "the pattern position 'Some(…)'", true, "Some(Some({v}))",
            SomePayload),
        new("shape destructure", "match {s} {\n    Hold { V: {p} } => 1\n    _ => 0\n  }", "Hold", "{t}",
            "the pattern position 'Hold.V'", true, "Hold { V: {v} }", "field 'V' of 'Hold'"),
    ];

    /// <summary>How TRULIC2098 names a variant payload field, and the payload
    /// of an <c>Option</c> subject.</summary>
    private const string Field = "payload field 'V' of 'S'";

    private const string SomePayload = "the payload of match subject '{s}'";

    /// <summary>A value path rooted at a parameter: <c>h</c> is a
    /// <c>Hold</c>, whose field <c>V</c> has the type of the slot.</summary>
    private const string ParameterPath = "h.V";

    /// <summary>The spellings that name no variant of a type with no variants.</summary>
    private static readonly string[] RefusedSpellings =
        ["Holder.Sample.Count", "Holder.Sample.Label.Length", "Status.Draft", ParameterPath];

    /// <summary>The spellings an alias over a number takes, each with a value
    /// it matches and one it does not. A signed literal is one literal node. A
    /// comparison's operand that opens with a sign is a parse error
    /// (`> -2` is TRULIC1001); the language spells it `> (-2)`.</summary>
    private static readonly (string Spelling, string Matching, string Other)[] LiteralSpellings =
    [
        ("3", "Amount(3)", "Amount(1)"),
        ("> 2", "Amount(3)", "Amount(1)"),
        ("-3", "Amount(-3)", "Amount(1)"),
    ];

    /// <summary>The value paths a union or enum position refuses.</summary>
    private const string ValuePath = "Holder.Sample.Count";

    private static readonly string[] ValuePaths = [ValuePath, ParameterPath];

    private static readonly string[] NonUnionQualifiers =
        ["Holder.Nope", "Box.Nope", "Integer.Nope", "Hidden.Nope", "Lib.Hidden.Nope", "Test.Lib.Hidden.Nope"];

    private static bool OverAnOption(Position position) =>
        position.ParameterType.StartsWith("Option<", StringComparison.Ordinal);

    /// <summary>Why the language cannot write a cell, or null when it can.</summary>
    private static string? OmissionOf(Position position, SubjectKind kind)
    {
        if (kind.Intrinsic && position.Name == "table row")
            return "a table column is a name, never a call";
        if (kind.Intrinsic && position.Name == "arm" && kind.Takes != Takes.Refusal)
            return "no intrinsic member without arguments gives a union";
        if (kind.Intrinsic && position.Name != "arm" && !OverAnOption(position))
            return "the subject is a union value, and no intrinsic member gives one";
        if (kind.ColorColor && position.ParameterType is "Slot" or "Hold")
            return "the subject's type is Slot or Hold, so its name cannot name the union";
        return null;
    }

    private static IEnumerable<(Position Position, SubjectKind Kind)> Cells() =>
        from position in Positions
        from kind in Kinds()
        where OmissionOf(position, kind) is null
        select (position, kind);

    public static TheoryData<string, string, string> RefusedCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells().Where(c => c.Kind.Takes == Takes.Refusal))
            foreach (var spelling in RefusedSpellings)
                data.Add(position.Name, kind.Name, spelling);
        return data;
    }

    /// <summary>A union or enum position crossed with a variant of another
    /// union and with a value path.</summary>
    public static TheoryData<string, string, string> RefusedVariantDomainCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells().Where(c => c.Kind.Takes == Takes.OwnVariant))
        {
            data.Add(position.Name, kind.Name, kind.Foreign);
            foreach (var path in ValuePaths)
                data.Add(position.Name, kind.Name, path);
            foreach (var qualifier in NonUnionQualifiers)
                data.Add(position.Name, kind.Name, qualifier);
        }
        return data;
    }

    public static TheoryData<string, string, string> CleanCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells())
        {
            if (kind.Takes == Takes.OwnVariant)
            {
                data.Add(position.Name, kind.Name, kind.Variant);
                data.Add(position.Name, kind.Name, kind.Bare);
            }
            else if (kind.Takes == Takes.Literal)
                foreach (var literal in LiteralSpellings)
                    data.Add(position.Name, kind.Name, literal.Spelling);
        }
        return data;
    }

    /// <summary>A lowercase name binds at a payload position (#1241, D16).</summary>
    private const string Binding = "x";

    /// <summary>The variant of another union a kind's position does not
    /// declare, written bare.</summary>
    private static string ForeignBare(SubjectKind kind) =>
        kind.Takes == Takes.Literal ? "Red" : kind.Foreign[(kind.Foreign.LastIndexOf('.') + 1)..];

    /// <summary>A payload position of a kind that has input values, crossed
    /// with a lowercase name. The kinds that refuse a qualified name carry no
    /// input values, so they are not crossed.</summary>
    public static TheoryData<string, string, string> BindingCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells().Where(c => c.Position.AtPayload && c.Kind.Takes != Takes.Refusal))
            data.Add(position.Name, kind.Name, Binding);
        return data;
    }

    /// <summary>The same payload positions, crossed with a bare variant of
    /// another union. A PascalCase name is a case (#1241, D16), so it no
    /// longer binds there (#1134 bound it): it is refused.</summary>
    public static TheoryData<string, string, string> ForeignBareCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells().Where(c => c.Position.AtPayload && c.Kind.Takes != Takes.Refusal))
            data.Add(position.Name, kind.Name, ForeignBare(kind));
        return data;
    }

    [Fact]
    public void TheGrid_IsTheCrossOfItsAxesLessTheOmittedCells()
    {
        var kinds = Kinds().ToList();
        Assert.Equal(kinds.Count, kinds.Select(k => k.Name).Distinct().Count());
        Assert.Equal(2, VariantDomains.BuiltInUnionDomains.Count);
        var omitted = (from position in Positions
                       from kind in kinds
                       where OmissionOf(position, kind) is not null
                       select (position.Name, kind.Name)).ToList();
        Assert.Equal(10 * 18, Positions.Length * kinds.Count);
        Assert.Equal(23, omitted.Count);
        Assert.Equal(Positions.Length * kinds.Count - omitted.Count, Cells().Count());
        Assert.Equal(54 * RefusedSpellings.Length, RefusedCells().Count);
        Assert.Equal(93 * (1 + ValuePaths.Length + NonUnionQualifiers.Length), RefusedVariantDomainCells().Count);
        Assert.Equal(10, Cells().Count(cell => cell.Position.Name == "table row" && cell.Kind.Takes == Takes.OwnVariant));
        Assert.Equal(93 * 2 + 10 * LiteralSpellings.Length, CleanCells().Count);
        Assert.Equal(73 + 8, BindingCells().Count);
        Assert.Equal(73 + 8, ForeignBareCells().Count);
    }

    internal static void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var (source, subject) = Program(position, kind, spelling, verify: null);
        var modules = Parse(source);

        var errors = Errors(modules);
        var described = position.Describes.Replace("{s}", subject, StringComparison.Ordinal);
        Assert.Equal(
            [$"{Code} Pattern '{spelling}' is not a variant of {described}, whose type '{kind.MessageType}' "
             + $"has no variants. A pattern over a value of type '{kind.MessageType}' is "
             + Remedy(kind.MessageType, position.AtPayload) + "; compare with a value in an `if` instead."],
            errors.Select(e => $"{e.Code} {e.Message}").ToList());

        Assert.NotEmpty(HostRefusals(modules));
    }

    /// <summary>
    /// A variant of another union is TRULIC2098, which names the union it
    /// answers to; a value path is TRULIC2131, which names the union the
    /// position holds. Both read the <c>Some(…)</c> payload of an
    /// <c>Option</c> subject through its type argument.
    /// </summary>
    internal static void AForeignVariantOrAValueOverAVariantDomain_IsRefused(
        string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var (source, subject) = Program(position, kind, spelling, verify: null);
        var modules = Parse(source);
        var union = kind.MessageType;

        string expected;
        if (NonUnionQualifiers.Contains(spelling))
        {
            var qualifier = spelling.Split('.')[^2];
            var site = position.Name == "table row" ? "row" : "arm";
            expected = $"TRULIC2100 Pattern '{spelling}' is not a variant of '{union}': "
                + $"qualifier '{qualifier}' names a type with no variants. "
                + $"The {site} can never match; name a variant of '{union}'.";
        }
        else if (ValuePaths.Contains(spelling))
        {
            var described = position.Describes.Replace("{s}", subject, StringComparison.Ordinal);
            var forms = position.AtPayload
                ? $"a name that binds it, a variant of '{union}' or `_`"
                : $"a variant of '{union}' or `_`";
            expected = $"{Code} Pattern '{spelling}' is a value, not a variant of {described}, whose type "
                       + $"'{union}' has variants. A pattern over a value of type '{union}' is {forms}; "
                       + "compare with a value in an `if` instead.";
        }
        else
        {
            var parts = spelling.Split('.');
            var text = position.ForeignText.Replace("{s}", subject, StringComparison.Ordinal);
            var siteNoun = position.Name == "table row" ? "row" : "arm";
            expected = $"TRULIC2098 Pattern '{parts[1]}' is a variant of '{parts[0]}', not of '{union}' — the "
                       + $"declared union of {text}. The {siteNoun} can never match; name a variant of "
                       + $"'{union}' or remove it.";
        }

        var expectedErrors = new List<string> { expected };
        if (position.Name == "table row" && spelling == "Integer.Nope")
            expectedErrors.Add("TRULIC2123 Member 'Nope' is not declared for this value");
        Assert.Equal(expectedErrors, Errors(modules).Select(e => $"{e.Code} {e.Message}").ToList());
        Assert.NotEmpty(HostRefusals(modules));
    }

    internal static void APatternOfThePositionsOwnType_CompilesAndRuns(
        string root, string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var (matching, other) = kind.Takes == Takes.Literal
            ? LiteralSpellings.Single(l => l.Spelling == spelling) is var l ? (l.Matching, l.Other) : default
            : (kind.Matching, kind.Other);
        var verify =
            $"({InputOf(position, kind, matching)}) == 1\n    "
            + $"({InputOf(position, kind, other)}) == 0";
        var (source, _) = Program(position, kind, spelling, verify);

        File.WriteAllText(Path.Combine(root, "Lib.trulic"), Lib.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(root, "App.trulic"), source.ReplaceLineEndings("\n"));
        using var telemetry = CompilationTelemetry.Begin("PatternPosition.verify");
        var run = VerifyRunner.Run(root);

        Assert.True(run.Diagnostics.Count == 0,
            string.Join("\n", run.Diagnostics.Select(d => $"{d.Code} {d.Message}")));
        Assert.Equal(2, run.Results.Count(row => row.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>
    /// The input that leaves each payload position's arm for the fallback
    /// <c>_ =&gt; 0</c>, which a binding there leaves only to a value of
    /// another shape: the other variant of <c>Slot</c>, or <c>None</c>. A shape
    /// destructure that binds matches every <c>Hold</c>, so its match has no
    /// fallback in <see cref="ABareNameThePositionDoesNotDeclare_Binds"/>: an
    /// arm no input reaches owes a row no one can write (#302).
    /// </summary>
    private static readonly Dictionary<string, string?> FallbackInputs = new(StringComparer.Ordinal)
    {
        ["positional payload"] = "Slot.T",
        ["qualified payload"] = "Slot.T",
        ["named payload"] = "Slot.T",
        ["Option payload"] = "None",
        ["Option in a payload"] = "Slot.T",
        ["payload in an Option"] = "None",
        ["Option of an Option"] = "None",
        ["shape destructure"] = null,
    };

    /// <summary>
    /// A lowercase name at a payload position binds (#1241, D16), so the arm
    /// matches both values; a third row takes the fallback.
    /// </summary>
    internal static void ABareNameThePositionDoesNotDeclare_Binds(
        string root, string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var (matching, other) = kind.Takes == Takes.Literal
            ? (LiteralSpellings[0].Matching, LiteralSpellings[0].Other)
            : (kind.Matching, kind.Other);
        var fallback = FallbackInputs[position.Name];
        var verify =
            $"({InputOf(position, kind, matching)}) == 1\n    "
            + $"({InputOf(position, kind, other)}) == 1";
        if (fallback is null)
            position = position with { Template = position.Template.Replace("\n    _ => 0", "", StringComparison.Ordinal) };
        else
            verify += $"\n    ({(kind.Intrinsic && OverAnOption(position) ? "[]" : fallback)}) == 0";
        var (source, _) = Program(position, kind, spelling, verify);

        File.WriteAllText(Path.Combine(root, "Lib.trulic"), Lib.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(root, "App.trulic"), source.ReplaceLineEndings("\n"));
        using var telemetry = CompilationTelemetry.Begin("PatternPosition.verify");
        var run = VerifyRunner.Run(root);

        Assert.True(run.Diagnostics.Count == 0,
            string.Join("\n", run.Diagnostics.Select(d => $"{d.Code} {d.Message}")));
        Assert.Equal(fallback is null ? 2 : 3, run.Results.Count(row => row.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static string ValueSpelling(string type) => char.ToLowerInvariant(type[0]) + type[1..];

    private static (Position, SubjectKind) Cell(string position, string kind) =>
        (Positions.Single(p => p.Name == position), Kinds().Single(k => k.Name == kind));

    /// <summary>The verify input for one value. An intrinsic subject over an
    /// Option is the head of a list, so the input is a list of the value the
    /// outer <c>Some</c> holds.</summary>
    private static string InputOf(Position position, SubjectKind kind, string value)
    {
        var input = position.Input.Replace("{v}", value, StringComparison.Ordinal);
        return kind.Intrinsic && OverAnOption(position)
            ? $"[{input.Substring("Some(".Length, input.Length - "Some(".Length - 1)}]"
            : input;
    }

    /// <summary>
    /// A bare variant of another union at a payload position is a case the
    /// position's type does not declare (#1241, D16): one refusal at the
    /// pattern, which names the union that declares it, or the position's
    /// want of variants.
    /// </summary>
    [Theory]
    [MemberData(nameof(ForeignBareCells))]
    public void ABareVariantOfAnotherUnion_AtAPayload_IsRefused(string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var (source, _) = Program(position, kind, spelling, verify: null);

        var error = Assert.Single(Errors(Parse(source)));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, error.Code);
        Assert.StartsWith($"Pattern '{spelling}' is a variant of ", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The application module for one cell, and the subject text a
    /// refusal names.</summary>
    private static (string Source, string Subject) Program(
        Position position, SubjectKind kind, string spelling, string? verify)
    {
        var type = position.ParameterType.Replace("{t}", kind.Type, StringComparison.Ordinal);
        var (parameter, subject) =
            kind.Intrinsic && position.Name == "arm" ? ("s: String", "s.Length")
            : kind.Intrinsic ? ($"xs: List<{type.Substring("Option<".Length, type.Length - "Option<".Length - 1)}>",
                "xs.Head")
            // The Color Color spelling less its case: a value name starts
            // lowercase (#1241, D16), and `Phase` is the type.
            : kind.ColorColor ? ($"{ValueSpelling(kind.Type)}: {type}", ValueSpelling(kind.Type))
            : ($"n: {type}", "n");
        if (spelling == ParameterPath)
            parameter += ", h: Hold";
        var body = position.Template
            .Replace("{s}", subject, StringComparison.Ordinal)
            .Replace("{p}", spelling, StringComparison.Ordinal);
        var verifyBlock = verify is null ? "" : $"\n  verify \"matches\" {{\n    {verify}\n  }}";
        var source = AppHeader + $$"""
            union Slot {
              S(V: {{position.SlotType.Replace("{t}", kind.Type, StringComparison.Ordinal)}})
              T
            }

            shape Hold {
              V: {{position.SlotType.Replace("{t}", kind.Type, StringComparison.Ordinal)}}
            }

            pure F({{parameter}}): Integer{{verifyBlock}}
            {
              return {{body}};
            }
            """;
        return (source, subject);
    }

    /// <summary>The ordered numbers take a literal and a comparison; a shape or
    /// an entity takes neither. A payload also takes a name that binds it.</summary>
    private static string Remedy(string type, bool atPayload)
    {
        var forms = new List<string>();
        if (atPayload) forms.Add("a name that binds it");
        if (type == "Integer") forms.AddRange(["a literal", "a comparison"]);
        forms.Add("`_`");
        return forms.Count == 1
            ? "only `_`"
            : string.Join(", ", forms.Take(forms.Count - 1)) + " or " + forms[^1];
    }

    private static List<Ast.ModuleDecl> Parse(string app) =>
        [TrulicParser.Parse(Lib), TrulicParser.Parse(app)];

    private static List<Diagnostic> Errors(List<Ast.ModuleDecl> modules) =>
        SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    /// <summary>The host's error codes for the emitted program.</summary>
    private static List<string> HostRefusals(List<Ast.ModuleDecl> modules)
    {
        using var telemetry = CompilationTelemetry.Begin("PatternPosition.HostRefusals");
        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public abstract class VerifyPartBase : IDisposable
    {
        protected string Root { get; } =
            Path.Combine(Path.GetTempPath(), "trulic-pattern-position-" + Guid.NewGuid().ToString("N"));

        protected VerifyPartBase() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    [GridPart]
    public sealed class AQualifiedNameThatIsNoVariant_IsRefused_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedCells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AQualifiedNameThatIsNoVariant_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AQualifiedNameThatIsNoVariant_IsRefused_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedCells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AQualifiedNameThatIsNoVariant_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AQualifiedNameThatIsNoVariant_IsRefused_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedCells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AQualifiedNameThatIsNoVariant_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AQualifiedNameThatIsNoVariant_IsRefused_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedCells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AQualifiedNameThatIsNoVariant_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AForeignVariantOrAValueOverAVariantDomain_IsRefused_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedVariantDomainCells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void AForeignVariantOrAValueOverAVariantDomain_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AForeignVariantOrAValueOverAVariantDomain_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AForeignVariantOrAValueOverAVariantDomain_IsRefused_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedVariantDomainCells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void AForeignVariantOrAValueOverAVariantDomain_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AForeignVariantOrAValueOverAVariantDomain_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AForeignVariantOrAValueOverAVariantDomain_IsRefused_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedVariantDomainCells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void AForeignVariantOrAValueOverAVariantDomain_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AForeignVariantOrAValueOverAVariantDomain_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class AForeignVariantOrAValueOverAVariantDomain_IsRefused_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.RefusedVariantDomainCells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void AForeignVariantOrAValueOverAVariantDomain_IsRefused(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.AForeignVariantOrAValueOverAVariantDomain_IsRefused(positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class APatternOfThePositionsOwnType_CompilesAndRuns_Part0 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.CleanCells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void APatternOfThePositionsOwnType_CompilesAndRuns(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.APatternOfThePositionsOwnType_CompilesAndRuns(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class APatternOfThePositionsOwnType_CompilesAndRuns_Part1 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.CleanCells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void APatternOfThePositionsOwnType_CompilesAndRuns(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.APatternOfThePositionsOwnType_CompilesAndRuns(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class APatternOfThePositionsOwnType_CompilesAndRuns_Part2 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.CleanCells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void APatternOfThePositionsOwnType_CompilesAndRuns(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.APatternOfThePositionsOwnType_CompilesAndRuns(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class APatternOfThePositionsOwnType_CompilesAndRuns_Part3 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.CleanCells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void APatternOfThePositionsOwnType_CompilesAndRuns(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.APatternOfThePositionsOwnType_CompilesAndRuns(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class ABareNameThePositionDoesNotDeclare_Binds_Part0 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.BindingCells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void ABareNameThePositionDoesNotDeclare_Binds(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.ABareNameThePositionDoesNotDeclare_Binds(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class ABareNameThePositionDoesNotDeclare_Binds_Part1 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.BindingCells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void ABareNameThePositionDoesNotDeclare_Binds(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.ABareNameThePositionDoesNotDeclare_Binds(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class ABareNameThePositionDoesNotDeclare_Binds_Part2 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.BindingCells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void ABareNameThePositionDoesNotDeclare_Binds(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.ABareNameThePositionDoesNotDeclare_Binds(Root, positionName, kindName, spelling);
    }

    [GridPart]
    public sealed class ABareNameThePositionDoesNotDeclare_Binds_Part3 : VerifyPartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(PatternPositionGridTests.BindingCells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void ABareNameThePositionDoesNotDeclare_Binds(string positionName, string kindName, string spelling) =>
            PatternPositionGridTests.ABareNameThePositionDoesNotDeclare_Binds(Root, positionName, kindName, spelling);
    }
}
