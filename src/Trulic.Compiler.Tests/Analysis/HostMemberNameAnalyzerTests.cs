using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2169 at a declaration named after a member of the C# type it emits
/// as, and at a field named after its own shape or entity (#1241). Every
/// name of each kind's table is refused at the declaration; a name another
/// kind holds stays free. That each table is exactly the names its emitted
/// type cannot carry is <c>HostMemberNameTests</c> (E2E), which compiles them.
/// </summary>
public class HostMemberNameAnalyzerTests
{
    /// <summary>A declaration of each kind named <c>name</c>, at line 7.</summary>
    private static string Declaration(string kind, string name) => kind switch
    {
        "shape" => $"shape {name} {{\n  K: Integer\n}}\n",
        "entity" => $"entity {name} {{\n  Id: Uuid\n  K: Integer\n}}\n",
        "union" => $"union {name} {{\n  Other(K: Integer)\n  Nothing\n}}\n",
        "type union" => $"union {name}(Card) {{\n  Other(K: Integer)\n}}\n",
        "error" => $"error {name} {{\n  Bad(K: Integer)\n}}\n",
        "enum" => $"enum {name} {{\n  Alpha\n  Beta\n}}\n",
        "type" => $"type {name}: Integer\n",
        "trait" => $"trait {name} {{\n  K: Integer\n}}\n",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static List<Diagnostic> Errors(string declarations) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Names

            shape Card {
              Number: Integer
            }

            {{declarations}}
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static readonly (string Kind, IReadOnlyCollection<string> Table)[] Tables =
    [
        ("shape", ShapeEmitter.ReservedNames),
        ("entity", EntityEmitter.ReservedNames),
        ("union", UnionEmitter.ReservedUnionNames),
        ("type union", UnionEmitter.ReservedTypeUnionNames),
        ("error", UnionEmitter.ReservedErrorNames),
        ("enum", EnumEmitter.ReservedNames),
        ("type", TypeEmitter.ReservedNames),
    ];

    public static TheoryData<string, string> ReservedNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, table) in Tables)
            foreach (var name in table.Order(StringComparer.Ordinal))
                data.Add(kind, name);
        return data;
    }

    /// <summary>Every name a kind's emitted type cannot carry is refused at the
    /// declaration, naming it.</summary>
    [Theory]
    [MemberData(nameof(ReservedNames))]
    public void ADeclarationNamedAfterAMemberOfItsHostType_IsRefused(string kind, string name)
    {
        var error = Assert.Single(Errors(Declaration(kind, name)));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(7, error.Location.Line);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A name another kind holds is free where the kind's own type
    /// carries it: a record's <c>GetType</c> is never named through the type,
    /// an enum has no boundary members of its own, an alias no
    /// <c>Variants</c>, a trait is an interface with none of them.</summary>
    [Theory]
    [InlineData("shape", "GetType")]
    [InlineData("shape", "Value")]
    [InlineData("shape", "CompareTo")]
    [InlineData("entity", "Finalize")]
    [InlineData("error", "Parse")]
    [InlineData("error", "GetType")]
    [InlineData("enum", "Parse")]
    [InlineData("enum", "Variants")]
    [InlineData("type", "Variants")]
    [InlineData("type", "GetType")]
    [InlineData("union", "Value")]
    [InlineData("union", "CompareTo")]
    [InlineData("type union", "CompareTo")]
    [InlineData("trait", "Equals")]
    [InlineData("trait", "Parse")]
    public void ANameItsOwnHostTypeCarries_IsAccepted(string kind, string name)
    {
        var errors = Errors(Declaration(kind, name));

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    /// <summary>A field named after its own shape, entity or inline case
    /// would be a member named as its type (CS0542 on a shape, CS8866 on a
    /// case's record): refused at the field.</summary>
    [Theory]
    [InlineData("shape Code {\n  Code: String\n}\n", 8)]
    [InlineData("entity Ref {\n  Id: Uuid\n  Ref: String\n}\n", 9)]
    [InlineData("entity Id {\n  Id: Uuid\n}\n", 8)]
    [InlineData("union Mark {\n  Spot(Spot: String)\n  None2\n}\n", 8)]
    [InlineData("error Fault {\n  Low(Low: Integer)\n}\n", 8)]
    [InlineData("union Tender(Card) {\n  Cash(Cash: Integer)\n}\n", 8)]
    public void AFieldNamedAfterItsDeclaration_IsRefusedAtTheField(string declaration, int line)
    {
        var error = Assert.Single(Errors(declaration));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(line, error.Location.Line);
    }
}
