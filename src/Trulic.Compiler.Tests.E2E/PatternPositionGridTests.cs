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
/// spelling of a qualified pattern (#1108). A qualified name that is not a
/// variant of the position's type is refused with TRULIC2131, and the host
/// refuses the emitted program too. A variant of the position's own union
/// compiles and runs.
/// <para>
/// The cell list is derived from the three axes. Two sub-cubes do not exist,
/// and <see cref="Omitted"/> names them: a <c>table</c> column is a name and
/// not an intrinsic call, and a variant payload takes its type from the
/// variant declaration and not from a subject expression. A union subject
/// takes only its own variant here; a foreign or unknown name over a union is
/// TRULIC2098 and TRULIC2100, which <c>ForeignVariantPatternTests</c> holds.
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

    /// <summary>The library: a shape the application never imports, and an
    /// alias over it that the application imports by name.</summary>
    private const string Lib = """
        module Test.Lib

        shape Kept {
          Count: Integer

          example Sample {
            Count: 3
          }
        }

        type Hidden: Kept
        """;

    private const string AppHeader = """
        module Test.App

        import Test.Lib { Hidden }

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

        union Status {
          Draft
          Live
        }


        """;

    /// <summary>A kind of subject: the type a position declares, the type the
    /// message names (an alias names its base), and the subject expression
    /// with its parameters at an arm and at an <c>Option</c> payload, or null
    /// where the kind takes the position's own parameter.</summary>
    private sealed record SubjectKind(
        string Name,
        string Type,
        string MessageType,
        bool IsUnion = false,
        (string Parameter, string Expression)? ArmSubject = null,
        (string Parameter, string Expression)? OptionSubject = null);

    private static readonly SubjectKind[] Kinds =
    [
        new("built-in scalar", "Integer", "Integer"),
        new("shape", "Holder", "Holder"),
        new("entity", "Ticket", "Ticket"),
        new("alias with a visible base", "Box", "Holder"),
        new("alias with a hidden base", "Hidden", "Kept"),
        new("intrinsic result", "Integer", "Integer",
            ArmSubject: ("s: String", "s.length"),
            OptionSubject: ("xs: List<Integer>", "xs.head")),
        new("union", "Status", "Status", IsUnion: true),
    ];

    /// <summary>A pattern position: its template over the subject
    /// <c>{s}</c> and the pattern <c>{p}</c>, the parameter that position
    /// matches over a type <c>{t}</c>, how the message names it, whether it is
    /// a payload, and how a verify row builds a value that matches.</summary>
    private sealed record Position(
        string Name,
        string Template,
        string Parameter,
        string Describes,
        bool AtPayload,
        string Input);

    private static readonly Position[] Positions =
    [
        new("arm", "match {s} {\n    {p} => 1\n    _ => 0\n  }", "n: {t}",
            "the match subject '{s}'", false, "{v}"),
        new("table row", "table ({s}) {\n    ({p}) => 1\n    (_) => 0\n  }", "n: {t}",
            "the table input '{s}'", false, "{v}"),
        new("positional payload", "match {s} {\n    S({p}) => 1\n    _ => 0\n  }", "n: Slot",
            "the pattern position 'S(1)'", true, "Slot.S({v})"),
        new("qualified payload", "match {s} {\n    Slot.S({p}) => 1\n    _ => 0\n  }", "n: Slot",
            "the pattern position 'S(1)'", true, "Slot.S({v})"),
        new("named payload", "match {s} {\n    S { V: {p} } => 1\n    _ => 0\n  }", "n: Slot",
            "the pattern position 'S.V'", true, "Slot.S({v})"),
        new("Option payload", "match {s} {\n    Some({p}) => 1\n    _ => 0\n  }", "n: Option<{t}>",
            "the pattern position 'Some(…)'", true, "Some({v})"),
    ];

    /// <summary>The spellings that name no variant of a type with no variants.</summary>
    private static readonly string[] RefusedSpellings =
        ["Holder.Sample.Count", "Holder.Sample.Label.length", "Status.Draft"];

    /// <summary>The spelling of the union kind: its own variant.</summary>
    private const string OwnVariant = "Status.Draft";

    /// <summary>A variant the pattern does not match, for the row that
    /// takes the wildcard arm.</summary>
    private const string OtherVariant = "Status.Live";

    /// <summary>The cells the language cannot write, each with the reason.</summary>
    private static readonly Dictionary<(string Position, string Kind), string> Omitted = new()
    {
        [("table row", "intrinsic result")] = "a table column is a name, never a call",
        [("positional payload", "intrinsic result")] = "a payload type comes from the variant declaration",
        [("qualified payload", "intrinsic result")] = "a payload type comes from the variant declaration",
        [("named payload", "intrinsic result")] = "a payload type comes from the variant declaration",
    };

    private static IEnumerable<(Position Position, SubjectKind Kind)> Cells() =>
        from position in Positions
        from kind in Kinds
        where !Omitted.ContainsKey((position.Name, kind.Name))
        select (position, kind);

    public static TheoryData<string, string, string> RefusedCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (position, kind) in Cells().Where(c => !c.Kind.IsUnion))
            foreach (var spelling in RefusedSpellings)
                data.Add(position.Name, kind.Name, spelling);
        return data;
    }

    public static TheoryData<string, string> CleanCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (position, kind) in Cells().Where(c => c.Kind.IsUnion))
            data.Add(position.Name, kind.Name);
        return data;
    }

    [Fact]
    public void TheGrid_IsTheCrossOfItsAxesLessTheOmittedCells()
    {
        Assert.All(Omitted.Keys, key =>
        {
            Assert.Contains(Positions, p => p.Name == key.Position);
            Assert.Contains(Kinds, k => k.Name == key.Kind);
        });
        Assert.Equal(Positions.Length * Kinds.Length - Omitted.Count, Cells().Count());
        Assert.Equal(32 * RefusedSpellings.Length, RefusedCells().Count);
        Assert.Equal(Positions.Length, CleanCells().Count);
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
    public void AVariantOfThePositionsOwnUnion_CompilesAndRuns(string positionName, string kindName)
    {
        var (position, kind) = Cell(positionName, kindName);
        var verify =
            $"({position.Input.Replace("{v}", OwnVariant, StringComparison.Ordinal)}) == 1\n    "
            + $"({position.Input.Replace("{v}", OtherVariant, StringComparison.Ordinal)}) == 0";
        var (source, _) = Program(position, kind, OwnVariant, verify);

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(_root, "App.trulic"), source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.Run(_root);

        Assert.Equal(
            [],
            run.Diagnostics.Select(d => $"{d.Code} {d.Message}").ToList());
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static (Position, SubjectKind) Cell(string position, string kind) =>
        (Positions.Single(p => p.Name == position), Kinds.Single(k => k.Name == kind));

    /// <summary>The application module for one cell, and the subject text the
    /// message names.</summary>
    private static (string Source, string Subject) Program(
        Position position, SubjectKind kind, string spelling, string? verify)
    {
        var (parameter, subject) = position.Name switch
        {
            "arm" when kind.ArmSubject is { } arm => arm,
            "Option payload" when kind.OptionSubject is { } option => option,
            _ => (position.Parameter.Replace("{t}", kind.Type, StringComparison.Ordinal), "n"),
        };
        var body = position.Template
            .Replace("{s}", subject, StringComparison.Ordinal)
            .Replace("{p}", spelling, StringComparison.Ordinal);
        var verifyBlock = verify is null ? "" : $"\n  verify \"matches\" {{\n    {verify}\n  }}";
        var source = AppHeader + $$"""
            union Slot {
              S(V: {{kind.Type}})
            }

            pure F({{parameter}}): Integer{{verifyBlock}}
            {
              return {{body}};
            }
            """;
        return (source, subject);
    }

    /// <summary>The ordered numbers take a literal and a comparison; a
    /// Boolean and a String take a literal; a shape or an entity takes
    /// neither. A payload also takes a name that binds it.</summary>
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
