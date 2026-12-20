using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The README quotes four things it does not own: the module in
/// <c>examples/Orders.trulic</c>, the C# the emitter produces for one of its
/// transitions, an abridged list of the members the emitter produces, and a
/// host program with the lines it prints. Each quotation is compared with the
/// surface it quotes, so the README cannot drift from the toolchain without
/// this class going red. The module's own verify rows run under
/// <see cref="DocsSnippetsCompilationTests"/> because the block carries the
/// <c>emit</c> flag.
/// </summary>
public class ReadmeExampleTests
{
    private const string Fence = "```";

    private static readonly object ConsoleGate = new();

    private static string Readme =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "README.md")).Replace("\r\n", "\n");

    private static string ExampleSource =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic"))
            .Replace("\r\n", "\n");

    [Fact]
    public void TrulicBlock_IsExamplesOrdersVerbatim()
    {
        var quoted = FencedBlock(Readme, "trulic emit", Readme.IndexOf("## Example", StringComparison.Ordinal));

        Assert.Equal(ExampleSource.TrimEnd('\n'), quoted.TrimEnd('\n'));
    }

    [Fact]
    public void PayBlock_IsTheEmittedEntryAndBodyVerbatim()
    {
        var readme = Readme;
        var anchor = readme.IndexOf("Both methods appear below as emitted.", StringComparison.Ordinal);
        Assert.True(anchor >= 0, "README.md no longer introduces the emitted Pay entry and body.");
        var quoted = FencedBlock(readme, "csharp", anchor);

        var order = Emitted(ExampleSource).Single(e => e.HintName == "Order.g.cs").SourceText.Replace("\r\n", "\n");
        var transitionsClass = CSharpSyntaxTree.ParseText(order).GetRoot()
            .DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "__Transitions");
        var methods = transitionsClass
            .DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(method => method.Identifier.ValueText is "Pay" or "Pay__Body")
            .ToList();
        Assert.Equal(["Pay", "Pay__Body"], methods.Select(method => method.Identifier.ValueText));
        var emitted = string.Join("\n\n", methods.Select(method => string.Join("\n",
            method.ToFullString().Trim('\n').Split('\n')
                .Select(line => line.StartsWith("        ", StringComparison.Ordinal) ? line[8..] : line))));

        Assert.Equal(emitted, quoted.TrimEnd('\n'));
    }

    [Fact]
    public void AbridgedSurface_NamesOnlyMembersTheEmitterProduces()
    {
        var readme = Readme;
        var anchor = readme.IndexOf("<summary>The generated C#", StringComparison.Ordinal);
        Assert.True(anchor >= 0, "README.md no longer carries the generated-surface block.");
        var quoted = FencedBlock(readme, "csharp", anchor);
        var emitted = string.Join("\n", Emitted(ExampleSource).Select(e => e.SourceText));

        // Every `public` line names one member or type: the identifier before
        // its parameter list, or the last identifier when it has none (a type
        // header, a field). A trailing comment is not part of the declaration.
        var names = quoted.Split('\n')
            .Select(line => Regex.Replace(line, @"//.*$", string.Empty).Trim().TrimEnd(';'))
            .Where(line => line.StartsWith("public ", StringComparison.Ordinal))
            .Select(line =>
            {
                var call = Regex.Match(line, @"\b(\w+)\s*\(");
                return call.Success ? call.Groups[1].Value : Regex.Matches(line, @"\w+")[^1].Value;
            })
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(names);
        Assert.Contains("OrderTransitions", names);

        var missing = names.Where(name => !Regex.IsMatch(emitted, $@"\b{Regex.Escape(name)}\b")).ToList();
        Assert.True(missing.Count == 0,
            "README.md names members the emitter does not produce: " + string.Join(", ", missing));
    }

    [Fact]
    public void HostProgram_RunsAndPrintsTheQuotedOutput()
    {
        var readme = Readme;
        var anchor = readme.IndexOf("### From the host", StringComparison.Ordinal);
        Assert.True(anchor >= 0, "README.md no longer carries the host program.");
        var program = FencedBlock(readme, "csharp", anchor);
        var expected = FencedBlock(readme, "", readme.IndexOf(program, StringComparison.Ordinal) + program.Length);

        var printed = RunHostProgram(Emitted(ExampleSource), program);

        Assert.Equal(expected.Replace("\r\n", "\n").TrimEnd('\n'), printed.Replace("\r\n", "\n").TrimEnd('\n'));
    }

    /// <summary>
    /// Compiles <paramref name="program"/> as a console application against the
    /// emitted module, runs it, and returns what it prints.
    /// </summary>
    internal static string RunHostProgram(IEnumerable<(string HintName, string SourceText)> emitted, string program)
    {
        // The SDK's implicit usings, which the documented host project enables.
        const string ImplicitUsings =
            "global using System;\nglobal using System.Collections.Generic;\nglobal using System.IO;\n"
            + "global using System.Linq;\nglobal using System.Threading;\nglobal using System.Threading.Tasks;\n";

        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(ImplicitUsings, path: "ImplicitUsings.g.cs"))
            .Append(CSharpSyntaxTree.ParseText(program, path: "Program.cs"));
        var compilation = CSharpCompilation.Create(
            "Host_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)
                .WithNullableContextOptions(NullableContextOptions.Enable));

        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe);
        Assert.True(emit.Success,
            "The host program does not compile against the emitted C#:\n"
            + string.Join("\n", emit.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var entry = Assembly.Load(pe.ToArray()).EntryPoint;
        Assert.NotNull(entry);

        string printed;
        lock (ConsoleGate)
        {
            var previousOut = Console.Out;
            var previousCulture = CultureInfo.CurrentCulture;
            using var captured = new StringWriter(CultureInfo.InvariantCulture);
            Console.SetOut(captured);
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                entry!.Invoke(null, new object[] { Array.Empty<string>() });
            }
            finally
            {
                Console.SetOut(previousOut);
                CultureInfo.CurrentCulture = previousCulture;
            }
            printed = captured.ToString();
        }

        return printed;
    }

    internal static List<(string HintName, string SourceText)> Emitted(string source)
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(parseDiagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.NotNull(module);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.Empty(analysis.Diagnostics);
        return CSharpEmitter.Emit(module!).ToList();
    }

    /// <summary>
    /// The first fenced block after <paramref name="from"/> whose info string
    /// is exactly <paramref name="info"/>, without its fences.
    /// </summary>
    internal static string FencedBlock(string text, string info, int from)
    {
        var open = Fence + info + "\n";
        var start = text.IndexOf("\n" + open, from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"The document has no {open.TrimEnd()} block after offset {from}.");
        start += 1 + open.Length;
        var end = text.IndexOf("\n" + Fence + "\n", start, StringComparison.Ordinal);
        Assert.True(end >= 0, "The document leaves a fenced block open.");
        return text[start..(end + 1)];
    }
}
