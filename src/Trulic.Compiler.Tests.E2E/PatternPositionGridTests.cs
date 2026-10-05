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
/// spelling of a pattern (#1108). A qualified name that is not a variant of the
/// position's type is refused with TRULIC2131. A variant of the position's own
/// union, and a literal or a comparison over an alias of a number, compile and
/// run.
/// <para>
/// The cells are derived from the axes. <see cref="OmissionOf"/> names each
/// cell the language cannot write, with the reason. A union subject takes only
/// its own variant here; a foreign or unknown name over a union is TRULIC2098
/// and TRULIC2100, which <c>ForeignVariantPatternTests</c> holds.
/// </para>
/// <para>
/// A refused cell also asserts that the host refuses the emitted program, so
/// the rule never turns away a program that compiles. The host code is not
/// pinned: it depends on the C# type at the position (a constant of that type
/// is expected, or a conversion to it fails), and not on the Trulic rule.
/// </para>
/// </summary>
public sealed class PatternPositionGridTests : IDisposable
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
    /// refusal names (an alias names its base), what it takes, the variant a
    /// union kind spells, and two values for a verify row: one the pattern
    /// matches and one it does not. A Color Color subject is named like its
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
        bool ColorColor = false);

    private static IEnumerable<SubjectKind> Kinds()
    {
        yield return new("built-in scalar", "Integer", "Integer", Takes.Refusal);
        yield return new("shape", "Holder", "Holder", Takes.Refusal);
        yield return new("entity", "Ticket", "Ticket", Takes.Refusal);
        yield return new("alias with a visible base", "Box", "Holder", Takes.Refusal);
        yield return new("alias with a hidden base", "Hidden", "Kept", Takes.Refusal);
        yield return new("intrinsic result", "Integer", "Integer", Takes.Refusal, Intrinsic: true);
        yield return new("local union", "Status", "", Takes.OwnVariant,
            "Status.Draft", "Status.Draft", "Status.Live");
        yield return new("imported union", "Phase", "", Takes.OwnVariant,
            "Phase.Open", "Phase.Open", "Phase.Closed");
        yield return new("Color Color union", "Phase", "", Takes.OwnVariant,
            "Phase.Open", "Phase.Open", "Phase.Closed", ColorColor: true);
        yield return new("alias over a union", "Mode", "", Takes.OwnVariant,
            "Status.Draft", "Mode(Status.Draft)", "Mode(Status.Live)");
        yield return new("imported alias over an imported union", "Tint", "", Takes.OwnVariant,
            "Phase.Open", "Tint(Phase.Open)", "Tint(Phase.Closed)");
        yield return new("intrinsic union result", "Status", "", Takes.OwnVariant,
            "Status.Draft", "Status.Draft", "Status.Live", Intrinsic: true);
        foreach (var domain in VariantDomains.BuiltInUnionDomains)
        {
            var variant = $"{domain.Name}.{domain.EffectiveVariants[0].Name}";
            yield return new($"built-in union {domain.Name}", domain.Name, "", Takes.OwnVariant,
                variant, variant, $"{domain.Name}.{domain.EffectiveVariants[1].Name}");
        }
        yield return new("alias over a number", "Amount", "", Takes.Literal,
            Matching: "Amount(3)", Other: "Amount(1)");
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
        string Input);

    private static readonly Position[] Positions =
    [
        new("arm", "match {s} {\n    {p} => 1\n    _ => 0\n  }", "{t}", "{t}",
            "the match subject '{s}'", false, "{v}"),
        new("table row", "table ({s}) {\n    ({p}) => 1\n    (_) => 0\n  }", "{t}", "{t}",
            "the table input '{s}'", false, "{v}"),
        new("positional payload", "match {s} {\n    S({p}) => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S(1)'", true, "Slot.S({v})"),
        new("qualified payload", "match {s} {\n    Slot.S({p}) => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S(1)'", true, "Slot.S({v})"),
        new("named payload", "match {s} {\n    S { V: {p} } => 1\n    _ => 0\n  }", "Slot", "{t}",
            "the pattern position 'S.V'", true, "Slot.S({v})"),
        new("Option payload", "match {s} {\n    Some({p}) => 1\n    _ => 0\n  }", "Option<{t}>", "{t}",
            "the pattern position 'Some(…)'", true, "Some({v})"),
        new("Option in a payload", "match {s} {\n    S(Some({p})) => 1\n    _ => 0\n  }", "Slot", "Option<{t}>",
            "the pattern position 'Some(…)'", true, "Slot.S(Some({v}))"),
        new("payload in an Option", "match {s} {\n    Some(S({p})) => 1\n    _ => 0\n  }", "Option<Slot>", "{t}",
            "the pattern position 'S(1)'", true, "Some(Slot.S({v}))"),
        new("Option of an Option", "match {s} {\n    Some(Some({p})) => 1\n    _ => 0\n  }",
            "Option<Option<{t}>>", "{t}", "the pattern position 'Some(…)'", true, "Some(Some({v}))"),
    ];

    /// <summary>The spellings that name no variant of a type with no variants.</summary>
    private static readonly string[] RefusedSpellings =
        ["Holder.Sample.Count", "Holder.Sample.Label.length", "Status.Draft"];

    /// <summary>The spellings an alias over a number takes.</summary>
    private static readonly string[] LiteralSpellings = ["3", "> 2"];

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
        if (kind.ColorColor && position.Name == "table row")
            return "a table column is a lower-case name";
        if (kind.ColorColor && position.ParameterType == "Slot")
            return "the subject's type is Slot, so its name cannot name the union";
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

    public static TheoryData<string, string, string> CleanCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells())
        {
            if (kind.Takes == Takes.OwnVariant)
                data.Add(position.Name, kind.Name, kind.Variant);
            else if (kind.Takes == Takes.Literal)
                foreach (var spelling in LiteralSpellings)
                    data.Add(position.Name, kind.Name, spelling);
        }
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
        Assert.Equal(9 * 15, Positions.Length * kinds.Count);
        Assert.Equal(16, omitted.Count);
        Assert.Equal(Positions.Length * kinds.Count - omitted.Count, Cells().Count());
        Assert.Equal(49 * RefusedSpellings.Length, RefusedCells().Count);
        Assert.Equal(61 + 9 * LiteralSpellings.Length, CleanCells().Count);
    }

    [Theory]
    [MemberData(nameof(RefusedCells))]
    public void AQualifiedNameThatIsNoVariant_IsRefused(string positionName, string kindName, string spelling)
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

    [Theory]
    [MemberData(nameof(CleanCells))]
    public void APatternOfThePositionsOwnType_CompilesAndRuns(string positionName, string kindName, string spelling)
    {
        var (position, kind) = Cell(positionName, kindName);
        var verify =
            $"({InputOf(position, kind, kind.Matching)}) == 1\n    "
            + $"({InputOf(position, kind, kind.Other)}) == 0";
        var (source, _) = Program(position, kind, spelling, verify);

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(_root, "App.trulic"), source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.Run(_root);

        Assert.True(run.Diagnostics.Count == 0,
            string.Join("\n", run.Diagnostics.Select(d => $"{d.Code} {d.Message}")));
        Assert.Equal(2, run.Results.Count(row => row.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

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

    /// <summary>The application module for one cell, and the subject text a
    /// refusal names.</summary>
    private static (string Source, string Subject) Program(
        Position position, SubjectKind kind, string spelling, string? verify)
    {
        var type = position.ParameterType.Replace("{t}", kind.Type, StringComparison.Ordinal);
        var (parameter, subject) =
            kind.Intrinsic && position.Name == "arm" ? ("s: String", "s.length")
            : kind.Intrinsic ? ($"xs: List<{type.Substring("Option<".Length, type.Length - "Option<".Length - 1)}>",
                "xs.head")
            : kind.ColorColor ? ($"{kind.Type}: {type}", kind.Type)
            : ($"n: {type}", "n");
        var body = position.Template
            .Replace("{s}", subject, StringComparison.Ordinal)
            .Replace("{p}", spelling, StringComparison.Ordinal);
        var verifyBlock = verify is null ? "" : $"\n  verify \"matches\" {{\n    {verify}\n  }}";
        var source = AppHeader + $$"""
            union Slot {
              S(V: {{position.SlotType.Replace("{t}", kind.Type, StringComparison.Ordinal)}})
              T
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
        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "PatternPosition_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
