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
/// checked until a row here names it and its emitter keeps a table. A
/// <c>transitions</c> block's members (#744) are rows of their own: a union
/// with a block, a status column (its own block, or a shape's), a decorated
/// union, a type union with a block, and a shape or entity with a block.
/// </summary>
public class HostMemberNameTests
{
    private sealed record Kind(Func<string, string> Declaration, IReadOnlyCollection<string> Table, string[] OwnMembers);

    /// <summary>A kind whose table is <paramref name="reserved"/> and the
    /// nested types the checks of its sample generate
    /// (<see cref="TypeEmitter.GeneratedTypeNames"/>).</summary>
    private static Kind Checked(Func<string, string> declaration, IReadOnlyCollection<string> reserved, string[] ownMembers)
    {
        var checks = TrulicParser.Parse("module Test.Names\n\n" + declaration("Sample")).Declarations
            .Select(d => d switch
            {
                Ast.TypeAliasDecl { Name: "Sample" } alias => alias.Checks,
                Ast.ShapeDecl { Name: "Sample" } shape => shape.Checks,
                Ast.EntityDecl { Name: "Sample" } entity => entity.Checks,
                _ => null,
            })
            .Single(c => c is not null)!;
        var named = TypeEmitter.GeneratedTypeNames("Sample", "Test.Names.Sample", checks,
            check => RejectionForms.Resolve(check.RejectsExpr) is { } form ? (form, form.OwnerType ?? string.Empty) : null);
        return new(declaration, [.. reserved, .. named], ownMembers);
    }

    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal)
    {
        ["shape"] = Checked(
            name => $"error Fault {{\n  Low\n}}\n\nshape {name} {{\n  K: Integer\n  check K > 0 rejects Fault.Low\n}}\n",
            ShapeEmitter.ReservedNames, ["K"]),
        ["entity"] = Checked(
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
        ["type"] = Checked(
            name => $"error Fault {{\n  Low\n}}\n\ntype {name}: Integer\n  check value > 0 rejects Fault.Low\n",
            TypeEmitter.ReservedNames, []),
        // A rejection a check names inline adds `Rejection` and `Variants`,
        // and checks of two owners add `CreateRejection`.
        ["type with an inline rejection"] = Checked(
            name => $"error Fault {{\n  Low\n}}\n\ntype {name}: Integer\n  check value > 0 rejects Small\n"
                + "  check value != 5 rejects Fault.Low\n",
            TypeEmitter.ReservedNames, ["Small"]),
        ["shape with an inline rejection"] = Checked(
            name => $"error Fault {{\n  Low\n}}\n\nshape {name} {{\n  K: Integer\n  check K > 0 rejects Small\n"
                + "  check K != 5 rejects Fault.Low\n}\n",
            ShapeEmitter.ReservedNames, ["K", "Small"]),
        ["entity with an inline rejection"] = Checked(
            name => $"error Fault {{\n  Low\n}}\n\nentity {name} {{\n  Id: Uuid\n  K: Integer\n  check K > 0 rejects Small\n"
                + "  check K != 5 rejects Fault.Low\n}\n",
            EntityEmitter.ReservedNames, ["Id", "K", "Small"]),
        // A transitions block adds members to the type it governs (#744).
        ["union with a block"] = new(
            name => $"union {name} {{\n  Open(K: Integer)\n  Done\n\n  transitions {{\n    Finish: Open => Done\n  }}\n}}\n",
            [.. UnionEmitter.ReservedUnionNames, .. TransitionEmitter.ReservedCommandNames], ["Open", "Done"]),
        ["status-column union"] = new(
            name => $"union {name} {{\n  Open\n  Done\n\n  transitions {{\n    init Open\n    Finish: Open => Done\n  }}\n}}\n",
            [.. UnionEmitter.ReservedUnionNames, .. UnionEmitter.ReservedStatusColumnNames, .. TransitionEmitter.ReservedCommandNames],
            ["Open", "Done"]),
        ["union a shape governs"] = new(
            name => $"union {name} {{\n  Open\n  Done\n}}\n\nshape Holder {{\n  State: {name}\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n",
            [.. UnionEmitter.ReservedUnionNames, .. UnionEmitter.ReservedStatusColumnNames], ["Open", "Done"]),
        ["decorated union"] = new(
            name => $"union {name} {{\n  Open\n  Done\n\n  transitions {{\n    init Open\n    Finish: Open => Done\n  }}\n}}\n\n"
                + $"shape Holder {{\n  State: {name}\n  N: Integer\n\n  transitions on State {{\n    Finish\n      with {{ N: 1 }}\n  }}\n}}\n",
            [.. UnionEmitter.ReservedUnionNames, .. UnionEmitter.ReservedStatusColumnNames], ["Open", "Done"]),
        ["type union with a block"] = new(
            name => $"shape Card {{\n  K: Integer\n}}\n\nunion {name}(Card) {{\n  Open\n  Done\n\n  transitions {{\n    Finish: Open => Done\n  }}\n}}\n",
            [.. UnionEmitter.ReservedTypeUnionNames, .. TransitionEmitter.ReservedCommandNames], ["Open", "Done"]),
        ["shape with a block"] = new(
            name => $"error Fault {{\n  Low\n}}\n\nunion Phase {{\n  Open\n  Done\n}}\n\n"
                + $"shape {name} {{\n  State: Phase\n  K: Integer\n  check K > 0 rejects Fault.Low\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n",
            [.. ShapeEmitter.ReservedNames, .. TransitionEmitter.ReservedCommandNames], ["State", "K"]),
        ["entity with a block"] = new(
            name => $"error Fault {{\n  Low\n}}\n\nunion Phase {{\n  Open\n  Done\n}}\n\n"
                + $"entity {name} {{\n  Id: Uuid\n  State: Phase\n  K: Integer\n  check K > 0 rejects Fault.Low\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n",
            [.. EntityEmitter.ReservedNames, .. TransitionEmitter.ReservedCommandNames], ["Id", "State", "K"]),
        ["decorating shape"] = new(
            name => "error Fault {\n  Low\n}\n\nunion Phase {\n  Open\n  Done\n\n  transitions {\n    init Open\n    Finish: Open => Done\n  }\n}\n\n"
                + $"shape {name} {{\n  State: Phase\n  N: Integer\n  check N > 0 rejects Fault.Low\n\n  transitions on State {{\n    Finish\n      with {{ N: 1 }}\n  }}\n}}\n",
            [.. ShapeEmitter.ReservedNames, .. TransitionEmitter.ReservedCommandNames], ["State", "N"]),
    };

    public static TheoryData<string> KindNames() => new(Kinds.Keys);

    [Theory]
    [MemberData(nameof(KindNames))]
    public void EachKindsTable_IsTheNamesItsHostTypeCannotCarry(string kindName)
    {
        var kind = Kinds[kindName];
        var sample = Build(kind.Declaration("Sample"));
        Assert.True(sample.Assembly is not null, $"The {kindName} sample did not compile: {sample.Errors}");

        var declared = sample.Assembly!.GetTypes()
            .Where(type => type.Name == "Sample" && type.DeclaringType is null)
            .SelectMany(type => type.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            // An explicit interface implementation counts by its own name
            // (`CompareTo`), which it leaves free on the type.
            .Select(member => member.Name[(member.Name.LastIndexOf('.') + 1)..]);
        var inherited = typeof(object).GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(member => member.Name);
        var candidates = declared.Concat(inherited)
            .Where(name => Regex.IsMatch(name, "^[A-Z][A-Za-z0-9]*$") && !kind.OwnMembers.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var errors = candidates.ToDictionary(name => name, name => Build(kind.Declaration(name)), StringComparer.Ordinal);
        var clashing = candidates.Where(name => errors[name].Assembly is null).ToList();
        var table = kind.Table.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        Assert.True(
            table.SequenceEqual(clashing, StringComparer.Ordinal),
            $"fail C# but not in the table: {string.Join(", ", clashing.Except(table).Select(n => $"{n} ({errors[n].Errors})"))}; "
            + $"in the table but compile: {string.Join(", ", table.Except(clashing))}");
    }

    public static TheoryData<string, string> RecordFieldNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in ShapeEmitter.ReservedNames.Order(StringComparer.Ordinal))
            data.Add("shape", name);
        foreach (var name in EntityEmitter.ReservedNames.Order(StringComparer.Ordinal))
            data.Add("entity", name);
        return data;
    }

    /// <summary>
    /// A field is a member of the record its shape or entity emits as, so a
    /// field named after a member the record declares or inherits fails C#
    /// as the declaration's own name does (review N2: a field <c>Create</c>
    /// beside a <c>check</c>). Analysis refuses it (TRULIC2169), with or
    /// without a check, so a check added later cannot break the field.
    /// </summary>
    [Theory]
    [MemberData(nameof(RecordFieldNames))]
    public void AFieldNamedAfterAMemberOfItsRecord_IsRefused_AsItFailsCSharp(string kindName, string field)
    {
        var identity = kindName == "entity" ? "  Id: Uuid\n" : "";
        string Declaration(bool withCheck) =>
            "error Fault {\n  Low\n}\n\n"
            + $"{kindName} Sample {{\n{identity}  {field}: Integer\n  K: Integer\n"
            + (withCheck ? "  check K > 0 rejects Fault.Low\n" : "")
            + "}\n";

        Assert.Null(Build(Declaration(withCheck: true)).Assembly);
        foreach (var withCheck in new[] { true, false })
        {
            var refused = SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Names\n\n" + Declaration(withCheck))])
                .Diagnostics.Where(d => d.Code == "TRULIC2169").ToList();
            Assert.True(refused.Any(d => d.Message.Contains($"the field `{field}`", StringComparison.Ordinal)),
                $"{kindName} field `{field}` (check: {withCheck}) is not refused: "
                + string.Join("; ", refused.Select(d => d.Message)));
        }
    }

    /// <summary>Emits the program past analysis, as the generator would emit
    /// a program analysis let through, and compiles it.</summary>
    private static (Assembly? Assembly, string Errors) Build(string declarations)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Names\n\n" + declarations)]);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Names.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "HostMemberName_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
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
