using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A path whose root names an example through an import spelling and through
/// a type of the same name has two readings (#1153).
/// <see cref="ModuleAnalysis.ExampleRoot"/> owns the root: with two readings
/// it gives none, and <c>TRULIC2130</c> refuses the path. With one reading,
/// analysis, the rewriter and the emitter read that one, and the program runs.
/// <para>
/// The spelling axis is <see cref="ImportBindings.QualifiersOf"/> of one
/// import. The namesake axis says which readings the module declares. The
/// position axis is a value (<c>return</c>) and a pattern (a <c>match</c> arm
/// over a union), where a value path is <c>TRULIC2131</c> (#1130).
/// </para>
/// <para>
/// The namesake and position axes are hand-kept, not derived. A new way to
/// declare a reading, or a new position that reads an example root, is not
/// crossed here until an axis names it.
/// </para>
/// </summary>
public sealed class ExampleRootAmbiguityTests
{
    private const string Import = "import Probe.Lib as Wrap";

    /// <summary>Which readings of <c>{spelling}.Holder.Sample.S</c> exist.</summary>
    private static readonly IReadOnlyDictionary<string, string?> Namesakes = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        // A type named like the spelling's head, with the example the path names,
        // and the imported `Holder.Sample`: two readings.
        ["both"] = null,
        // The type named like the spelling's head has another example: the import reads.
        ["local-example-differs"] = "String",
        // The imported `Holder` has another example: the type reads.
        ["import-example-differs"] = "Integer",
        // No type named like the spelling's head: the import reads.
        ["no-local-type"] = "String",
        // No import: the type reads.
        ["no-import"] = "Integer",
    };

    private static readonly string[] Positions = ["value", "pattern"];

    internal static IReadOnlyList<string> Spellings() =>
        ImportBindings.QualifiersOf(TrulicParser.Parse($"module Host.App\n\n{Import}\n").Imports[0]);

    [Fact]
    public void TheSpellings_AreTheAliasTheLastSegmentAndTheModulePath() =>
        Assert.Equal(["Wrap", "Lib", "Probe.Lib"], Spellings());

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var spelling in Spellings())
            foreach (var namesake in Namesakes.Keys)
                foreach (var position in Positions)
                    data.Add(spelling, namesake, position);
        return data;
    }

    [Fact]
    public void TheCells_AreEverySpellingNamesakeAndPosition() =>
        Assert.Equal(Spellings().Count * Namesakes.Count * Positions.Length, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnExampleRoot_WithTwoReadingsIsRefused_AndWithOneReadingRuns(
        string spelling, string namesake, string position)
    {
        var path = $"{spelling}.Holder.Sample.S";
        var reads = Namesakes[namesake];
        var app = AppSource(spelling, namesake, position, reads ?? "Integer");
        var modules = new[] { TrulicParser.Parse(app), TrulicParser.Parse(LibSource(namesake)) };
        var (line, column) = LineAndColumn(app, path);
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();

        if (reads is null)
        {
            Assert.Equal([$"TRULIC2130 {line}:{column} {TwoReadings(spelling)}"], errors);
            return;
        }
        if (position == "pattern")
        {
            Assert.Equal([$"TRULIC2131 {line}:{column} Pattern '{path}' is a value, not a variant of the "
                + "match subject 'n', whose type 'Mode' has variants. A pattern over a value of type "
                + "'Mode' is a variant of 'Mode' or `_`; compare with a value in an `if` instead."], errors);
            return;
        }
        Assert.Empty(errors);
        Assert.Equal(reads == "Integer" ? 3L : "ab", Run(modules));
    }

    /// <summary>The whole message for <c>{spelling}.Holder.Sample.S</c> when
    /// the type named like the spelling's head declares the example after it.</summary>
    private static string TwoReadings(string spelling)
    {
        var parts = $"{spelling}.Holder.Sample.S".Split('.');
        var rename = spelling == "Wrap"
            ? "the import alias 'Wrap'"
            : "the type 'Holder' in the module 'Probe.Lib'";
        return $"'{spelling}.Holder.Sample.S' has two readings: '{parts[0]}.{parts[1]}' is the example "
            + $"'{parts[1]}' of the type '{parts[0]}', and '{spelling}.Holder.Sample' is the example "
            + $"'Sample' of the type 'Holder' in the module 'Probe.Lib'. Rename the type '{parts[0]}' "
            + $"or {rename}.";
    }

    private static string LibSource(string namesake) => $$"""
        module Probe.Lib

        shape Holder {
          S: String

          example {{(namesake == "import-example-differs" ? "Other" : "Sample")}} {
            S: "ab"
          }
        }
        """;

    private static string AppSource(string spelling, string namesake, string position, string type)
    {
        var path = $"{spelling}.Holder.Sample.S";
        var source = new StringBuilder("module Host.App\n\n");
        if (namesake != "no-import")
            source.Append(Import).Append("\n\n");
        if (namesake != "no-local-type")
            source.Append(LocalDeclarations(path.Split('.'), namesake == "local-example-differs" ? "Other" : path.Split('.')[1]));
        source.Append(position == "value"
            ? $"pure Read(): {type} {{\n  return {path};\n}}\n"
            : $"union Mode {{\n  On\n  Off\n}}\n\npure Pick(n: Mode): Integer {{\n  return match n {{\n    {path} => 1\n    _ => 0\n  }};\n}}\n");
        return source.ToString();
    }

    /// <summary>A type named <c>parts[0]</c> with the example
    /// <paramref name="example"/>, whose fields reach <c>parts[2..]</c> and end
    /// at the <c>Integer</c> 3.</summary>
    private static string LocalDeclarations(string[] parts, string example)
    {
        var fields = parts.Skip(2).ToList();
        string TypeAt(int i) => i == fields.Count - 1 ? "Integer" : $"N{i + 1}";
        string ValueAt(int i) => i == fields.Count ? "3" : $"N{i} {{ {fields[i]}: {ValueAt(i + 1)} }}";
        var source = new StringBuilder(
            $"shape {parts[0]} {{\n  {fields[0]}: {TypeAt(0)}\n\n  example {example} {{\n    {fields[0]}: {ValueAt(1)}\n  }}\n}}\n\n");
        for (var i = 1; i < fields.Count; i++)
            source.Append($"shape N{i} {{\n  {fields[i]}: {TypeAt(i)}\n}}\n\n");
        return source.ToString();
    }

    private static (int Line, int Column) LineAndColumn(string source, string text)
    {
        var offset = source.LastIndexOf(text, StringComparison.Ordinal);
        var before = source[..offset];
        return (before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n'));
    }

    private static object Run(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "ExampleRoot_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "the program does not compile");
        return System.Reflection.Assembly.Load(peStream.ToArray())
            .GetType("Host.App.AppFunctions")!
            .GetMethod("Read", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [])!;
    }
}
