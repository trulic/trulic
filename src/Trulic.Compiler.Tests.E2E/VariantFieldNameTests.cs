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
/// A field of a positional record (a case's payload field, a shape's or an
/// entity's field, a transition parameter in its <c>Command</c> record) is a
/// positional parameter, and C# binds it to a member of its name the record
/// declares or inherits (CS8866). A case's record derives from the union's
/// record, so a field named after a sibling case's factory, <c>Variants</c>,
/// a parser or <c>Command</c> once failed; a command's record derives from
/// <c>Command</c>, beside the other transitions' records. The derived grid
/// names one field after every member the emitted records carry and every
/// member of <c>object</c>, for a <c>String</c> and an <c>Instant</c> field
/// (the emitter declares an <c>Instant</c> field's property itself). TRULIC2169
/// refuses two sets: the names the record declares, which fail C#, and the
/// members of <c>object</c> its positional parameter would bind to
/// (<see cref="CommonEmitter.ReservedObjectMembers"/>, CS8866). The kinds are
/// hand-kept: a kind that emits its fields through another route is not
/// crossed until <see cref="Kinds"/> names it.
/// </summary>
public class VariantFieldNameTests
{
    /// <summary>A kind's sample with one field named <c>field</c> of type
    /// <c>type</c>, the members of the sample's own that the field may not
    /// share for another reason (another field), and how the field is written
    /// (a transition parameter is written in camel case).</summary>
    private sealed record Kind(Func<string, string, string> Declaration, string[] OwnFields, bool Parameter = false);

    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal)
    {
        ["union"] = new((field, type) =>
            $"union Sample {{\n  Other(K: Integer)\n  Holder({field}: {type})\n  Nothing\n}}\n", []),
        ["generic union"] = new((field, type) =>
            $"union Sample<T> {{\n  Other(K: T)\n  Holder({field}: {type})\n  Nothing\n}}\n", []),
        ["type union"] = new((field, type) =>
            $"shape Card {{\n  N: Integer\n}}\n\nunion Sample(Card) {{\n  Other(K: Integer)\n  Holder({field}: {type})\n  Nothing\n}}\n", []),
        ["error"] = new((field, type) =>
            $"error Sample {{\n  Other(K: Integer)\n  Holder({field}: {type})\n  Nothing\n}}\n", []),
        ["union with a block"] = new((field, type) =>
            $"union Sample {{\n  Other(K: Integer)\n  Holder({field}: {type})\n  Nothing\n\n"
            + "  transitions {\n    Finish: Other => Nothing\n  }\n}\n", []),
        ["shape"] = new((field, type) =>
            $"error Fault {{\n  Low\n}}\n\nshape Sample {{\n  K: Integer\n  {field}: {type}\n  check K > 0 rejects Fault.Low\n}}\n",
            ["K"]),
        ["entity"] = new((field, type) =>
            $"error Fault {{\n  Low\n}}\n\nentity Sample {{\n  Id: Uuid\n  K: Integer\n  {field}: {type}\n"
            + "  check K > 0 rejects Fault.Low\n}\n",
            ["Id", "K"]),
        ["command"] = new((field, type) =>
            $"union Phase {{\n  Open\n  Done\n}}\n\nshape Sample {{\n  State: Phase\n  N: Integer\n\n"
            + $"  transitions on State {{\n    Close({field}: {type}): Open => Done\n    Reopen: Done => Open\n  }}\n}}\n",
            [], Parameter: true),
    };

    public static readonly string[] FieldTypes = ["String", "Instant"];

    public static TheoryData<string, string> KindCells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var kind in Kinds.Keys)
            foreach (var type in FieldTypes)
                cells.Add(kind, type);
        return cells;
    }

    [Theory]
    [MemberData(nameof(KindCells))]
    public void AFieldNamedAfterAMemberOfItsRecord_CompilesUnlessRefused(string kindName, string type)
    {
        var kind = Kinds[kindName];
        string Written(string name) => kind.Parameter ? char.ToLowerInvariant(name[0]) + name[1..] : name;
        var sample = Build(kind.Declaration(Written("Label"), type));
        Assert.True(sample.Assembly is not null, $"The {kindName} sample did not compile: {sample.Errors}");

        var declared = sample.Assembly!.GetTypes()
            .Where(t => Outermost(t).Name.Split('`')[0] == "Sample")
            .SelectMany(t => t.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(member => member.Name);
        var inherited = typeof(object).GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(member => member.Name);
        var candidates = declared.Concat(inherited)
            .Where(name => Regex.IsMatch(name, "^[A-Z][A-Za-z0-9]*$") && !kind.OwnFields.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Contains(kind.Parameter ? "Reopen" : kindName is "shape" or "entity" ? "Create" : "Other", candidates);

        var clashing = new List<string>();
        var refused = new List<string>();
        foreach (var name in candidates)
        {
            var written = Written(name);
            if (Build(kind.Declaration(written, type)).Assembly is null)
                clashing.Add(name);
            var subject = kind.Parameter ? $"the parameter `{written}`" : $"the field `{written}`";
            if (Analyze(kind.Declaration(written, type)).Any(d =>
                    d.Code == DiagnosticCodes.HostMemberName && d.Message.Contains(subject, StringComparison.Ordinal)))
                refused.Add(name);
        }

        // The two sets TRULIC2169 refuses: the names the record cannot hold,
        // which are the names that fail C# less the reserved ones, and the
        // members of `object` the positional parameter binds to.
        var reserved = candidates.Where(CommonEmitter.ReservedObjectMembers.Contains).ToList();
        var cannotHold = clashing.Except(reserved).ToList();
        Assert.True(
            refused.Except(reserved).SequenceEqual(cannotHold, StringComparer.Ordinal),
            $"fail C# but are not refused: {string.Join(", ", cannotHold.Except(refused))}; "
            + $"refused but compile: {string.Join(", ", refused.Except(reserved).Except(cannotHold))}");
        Assert.Equal(reserved, refused.Intersect(reserved).ToList());
        Assert.Equal(3, reserved.Count);
    }

    public static readonly string[] Collisions = ["own case", "sibling case", "none"];

    public static TheoryData<string, string, int> NamedCells()
    {
        var cells = new TheoryData<string, string, int>();
        foreach (var type in new[] { "String", "Instant", "an alias", "a union" })
            foreach (var collision in Collisions)
                foreach (var arity in new[] { 1, 2 })
                    cells.Add(type, collision, arity);
        return cells;
    }

    [Fact]
    public void TheNamedGrid_CrossesEveryAxis() => Assert.Equal(4 * 3 * 2, NamedCells().Count);

    /// <summary>A field of each type (the emitter declares an <c>Instant</c>
    /// field's property itself, and every other field's only when it hides a
    /// member) named after its own case, a sibling case, or neither, in a case
    /// of one field and of two. A field named after its own case is refused at
    /// the field; the others build, and their rows read the field back beside
    /// a row that must fail.</summary>
    [Theory]
    [MemberData(nameof(NamedCells))]
    public void ACaseFieldNamedLikeACase_RunsOrIsRefused(string type, string collision, int arity)
    {
        var field = collision switch
        {
            "own case" => "Carry",
            "sibling case" => "Payload",
            _ => "Label",
        };
        // `read` compares the bound field with the expected value; an alias
        // is read through `.Value`, since it does not compare with its base.
        var (declaredType, value, other, read, declarations) = type switch
        {
            "String" => ("String", "\"a\"", "\"b\"", "c == \"a\"", ""),
            "Instant" => ("Instant", "Instant(\"2026-01-01T00:00:00Z\")", "Instant(\"2026-01-02T00:00:00Z\")",
                "c == Instant(\"2026-01-01T00:00:00Z\")", ""),
            "an alias" => ("Code", "\"a\"", "\"b\"", "c.Value == \"a\"", "type Code: String\n\n"),
            _ => ("Tone", "Tone.Warm", "Tone.Cold", "c == Tone.Warm", "union Tone {\n  Warm\n  Cold\n}\n\n"),
        };
        var (declared, built, otherBuilt, pattern) = arity == 1
            ? ($"Carry({field}: {declaredType})", $"Status.Carry({value})", $"Status.Carry({other})", "Status.Carry(c)")
            : ($"Carry({field}: {declaredType}, Note: String)",
                $"Status.Carry {{ {field}: {value}, Note: \"n\" }}",
                $"Status.Carry {{ {field}: {other}, Note: \"n\" }}",
                $"Status.Carry {{ {field}: c, Note: n }}");
        var source = $$"""
            module Test.FieldNames

            {{declarations}}union Status {
              Payload(Value: Integer)
              {{declared}}
            }

            pure Read(s: Status): Boolean
              verify "carry" { ({{built}}) == true }
              verify "other" { ({{otherBuilt}}) == false }
              verify "payload" { (Status.Payload(1)) == false }
              verify "wrong" { ({{built}}) == false }
            {
              return match s {
                Status.Payload(v) => false
                {{pattern}} => {{read}}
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
            var lines = source.Split('\n');
            var line = Array.FindIndex(lines, text => text.Contains(declared, StringComparison.Ordinal));
            Assert.Equal((line + 1, lines[line].IndexOf("Carry(", StringComparison.Ordinal) + 7),
                (error.Location.Line, error.Location.Column));
            return;
        }

        Assert.Equal(
            ["carry: Pass", "other: Pass", "payload: Pass", "wrong: Fail True"],
            ListSlotElementGridTests.RunRows([source], withActual: true));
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
