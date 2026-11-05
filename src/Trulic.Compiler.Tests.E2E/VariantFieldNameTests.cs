using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using TrulicDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using TrulicSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A payload field of an inline case is a positional parameter of the record
/// the case emits as, and that record derives from the union's record, so a
/// field named after a member the union's record declares (a sibling case's
/// factory, <c>Variants</c>, a parser) or inherits once bound the parameter to
/// that member (CS8866). The derived grid renames one field to every member
/// name the emitted record carries and every member of <c>object</c>: the
/// names that fail C# are exactly the names TRULIC2169 refuses at the field.
/// The kinds are hand-kept: a kind that emits its cases through another
/// route is not crossed until <see cref="Kinds"/> names it.
/// </summary>
public class VariantFieldNameTests
{
    private static readonly Dictionary<string, Func<string, string>> Kinds = new(StringComparer.Ordinal)
    {
        ["union"] = field => $"union Sample {{\n  Other(K: Integer)\n  Holder({field}: String)\n  Nothing\n}}\n",
        ["generic union"] = field => $"union Sample<T> {{\n  Other(K: T)\n  Holder({field}: String)\n  Nothing\n}}\n",
        ["type union"] = field =>
            $"shape Card {{\n  N: Integer\n}}\n\nunion Sample(Card) {{\n  Other(K: Integer)\n  Holder({field}: String)\n  Nothing\n}}\n",
        ["error"] = field => $"error Sample {{\n  Other(K: Integer)\n  Holder({field}: String)\n  Nothing\n}}\n",
        ["union with a block"] = field =>
            $"union Sample {{\n  Other(K: Integer)\n  Holder({field}: String)\n  Nothing\n\n"
            + "  transitions {\n    Finish: Other => Nothing\n  }\n}\n",
    };

    public static TheoryData<string> KindNames() => new(Kinds.Keys);

    [Theory]
    [MemberData(nameof(KindNames))]
    public void ACaseFieldNamedAfterAMemberOfItsUnion_CompilesUnlessRefused(string kindName)
    {
        var declaration = Kinds[kindName];
        var sample = Build(declaration("Label"));
        Assert.True(sample.Assembly is not null, $"The {kindName} sample did not compile: {sample.Errors}");

        var declared = sample.Assembly!.GetTypes()
            .Where(type => Outermost(type).Name.Split('`')[0] == "Sample")
            .SelectMany(type => type.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(member => member.Name);
        var inherited = typeof(object).GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(member => member.Name);
        var candidates = declared.Concat(inherited)
            .Where(name => Regex.IsMatch(name, "^[A-Z][A-Za-z0-9]*$"))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Contains("Other", candidates);
        Assert.Contains("Nothing", candidates);

        var clashing = new List<string>();
        var refused = new List<string>();
        foreach (var name in candidates)
        {
            if (Build(declaration(name)).Assembly is null)
                clashing.Add(name);
            if (Analyze(declaration(name)).Any(d =>
                    d.Code == DiagnosticCodes.HostMemberName
                    && d.Message.Contains($"the field `{name}`", StringComparison.Ordinal)))
                refused.Add(name);
        }

        Assert.True(
            clashing.SequenceEqual(refused, StringComparer.Ordinal),
            $"fail C# but are not refused: {string.Join(", ", clashing.Except(refused))}; "
            + $"refused but compile: {string.Join(", ", refused.Except(clashing))}");
    }

    public static TheoryData<string, int> NamedCells()
    {
        var cells = new TheoryData<string, int>();
        foreach (var collision in new[] { "own case", "sibling case", "none" })
            foreach (var arity in new[] { 1, 2 })
                cells.Add(collision, arity);
        return cells;
    }

    /// <summary>A field named after its own case, a sibling case, or
    /// neither, in a case of one field and of two. A field named after its
    /// own case is refused at the field; the others build and their rows
    /// read the field back, beside a row that must fail.</summary>
    [Theory]
    [MemberData(nameof(NamedCells))]
    public void ACaseFieldNamedLikeACase_RunsOrIsRefused(string collision, int arity)
    {
        var field = collision switch
        {
            "own case" => "Carry",
            "sibling case" => "Payload",
            _ => "Label",
        };
        var (declared, built, pattern) = arity == 1
            ? ($"Carry({field}: String)", "Status.Carry(\"a\")", "Status.Carry(c)")
            : ($"Carry({field}: String, Note: String)",
                $"Status.Carry {{ {field}: \"a\", Note: \"n\" }}",
                $"Status.Carry {{ {field}: c, Note: n }}");
        var source = $$"""
            module Test.FieldNames

            union Status {
              Payload(Value: Integer)
              {{declared}}
            }

            pure Read(s: Status): String
              verify "carry" { ({{built}}) == "a" }
              verify "payload" { (Status.Payload(1)) == "p" }
              verify "wrong" { ({{built}}) == "p" }
            {
              return match s {
                Status.Payload(v) => "p"
                {{pattern}} => c
              };
            }
            """;

        if (collision == "own case")
        {
            var error = Assert.Single(
                Analyze(source),
                d => d.Severity == TrulicSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
            Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
            Assert.Equal(
                "the field `Carry` of the case `Carry` of union `Status` has its owner's name, and on the host a "
                + "member may not share its type's name. Rename the field.",
                error.Message);
            Assert.Equal((5, 9), (error.Location.Line, error.Location.Column));
            return;
        }

        Assert.Equal(
            ["carry: Pass", "payload: Pass", "wrong: Fail a"],
            ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    /// <summary>An <c>Instant</c> field declares the property that
    /// normalizes it, so a sibling's name hides the factory there too.</summary>
    [Fact]
    public void AnInstantFieldNamedAfterASiblingCase_Builds()
    {
        var built = Build("union Stamp {\n  Payload(Value: Integer)\n  Carry(Payload: Instant)\n}\n");
        Assert.True(built.Assembly is not null, built.Errors);
        var property = built.Assembly!.GetType("Test.Names.Stamp+Variants+Carry")!.GetProperty("Payload");
        Assert.Equal(typeof(DateTimeOffset), property!.PropertyType);
    }

    /// <summary>A transition parameter is a field of its <c>Command</c>
    /// record, which derives from <c>Command</c> beside the other
    /// transitions' records: a parameter named after another transition
    /// builds and applies.</summary>
    [Fact]
    public void ACommandFieldNamedAfterAnotherTransition_Builds()
    {
        var built = Build("""
            union Phase {
              Open
              Done
            }

            shape Ticket {
              State: Phase
              N: Integer

              transitions on State {
                Close(reopen: Integer): Open => Done
                  with { N: reopen }
                Reopen: Done => Open
              }
            }
            """);
        Assert.True(built.Assembly is not null, built.Errors);
    }

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    private static List<TrulicDiagnostic> Analyze(string declarations) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(
            declarations.StartsWith("module ", StringComparison.Ordinal)
                ? declarations
                : "module Test.Names\n\n" + declarations)]).Diagnostics];

    /// <summary>Emits the program past analysis, as the generator would emit
    /// a program analysis let through, and compiles it. A hiding warning fails the
    /// build too, since a host project may treat it as an error: a <c>new</c>
    /// that hides nothing (CS0109), or a hiding without it (CS0108, CS0114).</summary>
    private static (Assembly? Assembly, string Errors) Build(string declarations)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Names\n\n" + declarations)]);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Names.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "VariantFieldName_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        var failures = result.Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error || d.Id is "CS0108" or "CS0109" or "CS0114")
            .ToList();
        return result.Success && failures.Count == 0
            ? (Assembly.Load(stream.ToArray()), "")
            : (null, string.Join("; ", failures
                .Select(d => $"{d.Id}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}").Distinct()));
    }
}
