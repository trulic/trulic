using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.E2E.InvariantSweep;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The declaration-kind × built-in-name × import-location refusal grid for
/// #812. Both the declaration and built-in-name axes come from the invariant
/// sweep. #693 selected refusal for every name on that owner-derived axis.
/// </summary>
public class BuiltInImportLocationGridTests
{
    private static readonly string[] ImportLocations =
        ["local", "plain", "selective-in", "selective-out", "aliased"];

    /// <summary>
    /// A grammar refusal cannot count as a symbol-table reservation. These
    /// generic constructors lex as dedicated tokens, so the declaration-name
    /// grammar cannot spell them. The lexer-derived assertion below makes a
    /// new or expired reserved spelling fail until this classification changes.
    /// </summary>
    private static readonly HashSet<string> ParserReservedNames =
        new HashSet<string>(["List", "Map", "Option", "Result"], StringComparer.Ordinal);

    [Fact]
    public void EveryCell_HasItsExactGrammarOrReservationOutcome()
    {
        Assert.Equal(8, SweepAxes.DeclarationKinds.Count);
        Assert.Equal(23, SweepAxes.BuiltInTypeNames.Count);
        Assert.Equal(5, ImportLocations.Length);

        var lexerReserved = SweepAxes.BuiltInTypeNames
            .Where(name => Lexer.Tokenize(name).Tokens
                .First(token => token.Kind is not TokenKind.Newline and not TokenKind.Eof)
                .Kind != TokenKind.TypeIdentifier)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(ParserReservedNames.OrderBy(name => name, StringComparer.Ordinal), lexerReserved);

        var population = 0;
        var reserved = 0;
        var grammarRefusals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in SweepAxes.DeclarationKinds)
        foreach (var name in SweepAxes.BuiltInTypeNames)
        foreach (var location in ImportLocations)
        {
            var id = $"{kind.Name}|{name}|{location}";
            population++;
            var sources = BuiltInSources(kind, name, location);
            List<ModuleDecl> modules;
            try
            {
                modules = sources.Select(source => TrulicParser.Parse(source.Source)).ToList();
            }
            catch (ParseException exception)
            {
                Assert.True(ParserReservedNames.Contains(name),
                    $"Cell '{id}' is refused by the grammar but has no explicit classification: "
                    + exception.Message);
                grammarRefusals.Add(id);
                continue;
            }

            var declaringModule = location == "local" ? modules.Single() : modules[0];
            var declaration = Assert.Single(
                declaringModule.Declarations,
                candidate => VariantDomains.DeclaredTypeName(candidate) == name);
            Assert.Equal(kind.AstType, declaration.GetType());

            var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .ToList();
            var refusal = Assert.Single(errors);
            Assert.Equal(DiagnosticCodes.DuplicateDeclaration, refusal.Code);
            Assert.Contains($"built-in type '{name}'", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(declaration.Location, refusal.Location);
            Assert.True(refusal.Location.Line > 0, $"{kind.Name}|{name}|{location} has no line");
            Assert.True(refusal.Location.Column > 0, $"{kind.Name}|{name}|{location} has no column");
            reserved++;
        }

        Assert.Equal(920, population);
        Assert.Equal(160, grammarRefusals.Count);
        Assert.Equal(760, reserved);
    }

    [Fact]
    public void EveryOrdinaryNameControl_AnalysesAndEmitsClean()
    {
        var clean = 0;
        foreach (var kind in SweepAxes.DeclarationKinds)
        foreach (var location in ImportLocations)
        {
            var sources = OrdinarySources(kind, location);
            var outcome = InvariantClassifier.ClassifySources(sources);
            Assert.True(outcome.Status == "clean",
                $"{kind.Name}|{location} is {outcome.Render()}.\n{outcome.Detail}");
            clean++;
        }

        Assert.Equal(40, clean);
    }

    private static IReadOnlyList<(string Name, string Source)> BuiltInSources(
        DeclarationKind kind, string name, string location)
    {
        var declaration = Declaration(kind, name);
        if (location == "local")
            return [("Consumer.trulic", $"module Test.Consumer\n\n{declaration}")];

        var import = Import(location, name);
        return
        [
            ("Library.trulic", $"module Test.Library\n\n{declaration}\n\ntype Visible: String"),
            ("Consumer.trulic", $"module Test.Consumer\n\n{import}\n\nshape Holder {{ Value: String }}"),
        ];
    }

    private static IReadOnlyList<(string Name, string Source)> OrdinarySources(
        DeclarationKind kind, string location)
    {
        var name = "Domain" + kind.Name[..1].ToUpperInvariant() + kind.Name[1..];
        var declaration = Declaration(kind, name);
        if (location == "local")
        {
            return
            [
                ("Consumer.trulic",
                    $"module Test.Consumer\n\n{declaration}\n\n{Use(kind, name)}"),
            ];
        }

        var import = Import(location, name);
        var use = location == "selective-out"
            ? "shape Holder { Value: Visible }"
            : Use(kind, name);
        return
        [
            ("Library.trulic", $"module Test.Library\n\n{declaration}\n\ntype Visible: String"),
            ("Consumer.trulic", $"module Test.Consumer\n\n{import}\n\n{use}"),
        ];
    }

    private static string Import(string location, string name) => location switch
    {
        "plain" => "import Test.Library",
        "selective-in" => $"import Test.Library {{ {name} }}",
        "selective-out" => "import Test.Library { Visible }",
        "aliased" => "import Test.Library as Library",
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, null),
    };

    private static string Declaration(DeclarationKind kind, string name) => kind.Name switch
    {
        "shape" => $"shape {name} {{ Value: String }}",
        "entity" => $"entity {name} {{ Id: Uuid\n  Value: String }}",
        "union" => $"union {name} {{ One\n  Two }}",
        "enum" => $"enum {name} {{ One\n  Two }}",
        "error" => $"error {name} {{ Bad }}",
        "trait" => $"trait {name} {{ Value: String }}",
        "alias" => $"type {name}: String",
        "tag" => $"tag {name}",
        _ => throw new InvalidOperationException(
            $"The declaration axis gained unfamiliar kind '{kind.Name}'. Add a truthful fixture."),
    };

    private static string Use(DeclarationKind kind, string name) => kind.Name switch
    {
        "shape" or "entity" or "union" or "enum" or "alias" => $"shape Holder {{ Value: {name} }}",
        "error" => $"pure Keep(value: String): String\n  rejects {name}\n  check value != \"\" rejects {name}.Bad\n"
            + $"  verify \"keeps the value\" {{ (\"x\") == \"x\"\n    (\"\") rejects {name}.Bad }}\n"
            + "{ return value; }",
        "trait" => $"shape Holder : {name} {{ Value: String }}",
        "tag" => $"shape Holder {{ @{name}\n  Value: String }}",
        _ => throw new InvalidOperationException(
            $"The declaration axis gained unfamiliar kind '{kind.Name}'. Add a valid use."),
    };
}
