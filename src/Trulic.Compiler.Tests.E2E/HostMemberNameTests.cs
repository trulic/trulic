using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Each emitted kind's reserved-name table (TRULIC2169, #1241) is exactly the
/// names its host type cannot carry. A sample of the kind, with every
/// feature that adds a member (a <c>check</c>, an inline case, a type case),
/// is emitted and compiled; every member its type declares and every member
/// it inherits from <c>object</c> is a candidate; the declaration is renamed
/// to each candidate, emitted past analysis and compiled again. The names
/// that fail C# are the table, both ways, so a member an emitter adds fails
/// here until its table holds it. The kinds are hand-kept, not derived: a
/// declaration kind the compiler adds, emitting a type of its own, is not
/// checked until a row here names it and its emitter keeps a table.
/// </summary>
public class HostMemberNameTests
{
    private sealed record Kind(Func<string, string> Declaration, IReadOnlyCollection<string> Table, string[] OwnMembers);

    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal)
    {
        ["shape"] = new(
            name => $"error Fault {{\n  Low\n}}\n\nshape {name} {{\n  K: Integer\n  check K > 0 rejects Fault.Low\n}}\n",
            ShapeEmitter.ReservedNames, ["K"]),
        ["entity"] = new(
            name => $"error Fault {{\n  Low\n}}\n\nentity {name} {{\n  Id: Uuid\n  K: Integer\n  check K > 0 rejects Fault.Low\n}}\n",
            EntityEmitter.ReservedNames, ["Id", "K"]),
        ["union"] = new(
            name => $"union {name} {{\n  Other(K: Integer)\n  Nothing\n}}\n",
            UnionEmitter.ReservedUnionNames, ["Other", "Nothing"]),
        ["type union"] = new(
            name => $"shape Card {{\n  K: Integer\n}}\n\nunion {name}(Card) {{\n  Other(K: Integer)\n}}\n",
            UnionEmitter.ReservedTypeUnionNames, ["Other"]),
        ["error"] = new(
            name => $"error {name} {{\n  Bad(K: Integer)\n  Worse\n}}\n",
            UnionEmitter.ReservedErrorNames, ["Bad", "Worse"]),
        ["enum"] = new(
            name => $"enum {name} {{\n  Alpha\n  Beta\n}}\n",
            EnumEmitter.ReservedNames, ["Alpha", "Beta"]),
        ["type"] = new(
            name => $"error Fault {{\n  Low\n}}\n\ntype {name}: Integer\n  check value > 0 rejects Fault.Low\n",
            TypeEmitter.ReservedNames, []),
    };

    /// <summary>Each kind on each host this process can load (#1241, D7):
    /// on C# 15 a union of inline cases and an error emit as a <c>closed</c>
    /// record and a union with type cases as a C# <c>union</c>, and the
    /// tables hold on both forms.</summary>
    public static TheoryData<string, string> KindNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in Kinds.Keys)
            foreach (var host in new[] { CSharpHostAxis.Net10CSharp14, CSharpHostAxis.Net10CSharp15 })
                data.Add(kind, host.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(KindNames))]
    public void EachKindsTable_IsTheNamesItsHostTypeCannotCarry(string kindName, string hostName)
    {
        var kind = Kinds[kindName];
        var host = CSharpHostAxis.Named(hostName);
        var sample = Build(kind.Declaration("Sample"), host);
        Assert.True(sample.Assembly is not null, $"The {kindName} sample did not compile: {sample.Errors}");

        var declared = sample.Assembly!.GetTypes()
            .Where(type => type.Name == "Sample" && type.DeclaringType is null)
            .SelectMany(type => type.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(member => member.Name);
        var inherited = typeof(object).GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(member => member.Name);
        var candidates = declared.Concat(inherited)
            .Where(name => Regex.IsMatch(name, "^[A-Z][A-Za-z0-9]*$") && !kind.OwnMembers.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var clashing = candidates.Where(name => Build(kind.Declaration(name), host).Assembly is null).ToList();

        Assert.Equal(kind.Table.Order(StringComparer.Ordinal), clashing);
    }

    /// <summary>Emits the program past analysis, as the generator would emit
    /// a program analysis let through, and compiles it.</summary>
    private static (Assembly? Assembly, string Errors) Build(string declarations, HostCell host)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Names\n\n" + declarations)]);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Names.trulic"], config: null, host: host.Host).ToList();
        var compilation = CSharpCompilation.Create(
            "HostMemberName_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, host.ParseOptions, path: e.HintName)),
            host.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        return result.Success
            ? (Assembly.Load(stream.ToArray()), "")
            : (null, string.Join("; ", result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id).Distinct()));
    }
}
