using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for TRULIC2052 at fields, alias bases and type cases. The check rejects
/// a generic instantiation whose argument has no element parser before code
/// generation reaches its C# <c>#error</c> backstop.
/// </summary>
public class BoundaryParserTypeAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        BoundaryParserTypeAnalyzer.Analyze(new[] { TrulicParser.Parse(source) })
            .Select(md => md.Diagnostic)
            .ToList();

    private static List<Diagnostic> AnalyzeModules(params string[] sources) =>
        BoundaryParserTypeAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList())
            .Select(md => md.Diagnostic)
            .ToList();

    private const string Fixture = """
        module Test.Gen

        shape Order { Id: String }

        shape Page<T> {
          Items: List<T>
          Total: Integer
        }

        shape Bad { Items: Page<List<Order>> }
        shape GoodGeneric { Items: Page<Order> }
        shape GoodContainer { Items: List<Order> }
        """;

    [Fact]
    public void NonComposableGenericArg_IsReportedAtTheField()
    {
        var diagnostics = Analyze(Fixture)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Contains("Page<List<Order>>", only.Message);
        Assert.Contains("List<Order>", only.Message);
    }

    [Fact]
    public void NonComposableGenericAliasBase_IsReported()
    {
        var diagnostics = Analyze("""
            module Test.AliasGen
            shape Order { Id: String }
            shape Page<T> {
              Items: List<T>
              Total: Integer
            }
            type Bad: Page<List<Order>>
            type Good: Page<Order>
            """)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Contains("Alias 'Bad'", only.Message);
        Assert.Contains("List<Order>", only.Message);
    }

    [Fact]
    public void GenericTypeUsingItsOwnTypeParameter_IsNotReported()
    {
        // Page<T>'s own `items: List<T>` references the type parameter, which is
        // threaded as an element-parser delegate — not an unsupported type.
        var diagnostics = Analyze("""
            module Test.Gen2
            shape Box<T> {
              Item: T
              Inner: List<T>
            }
            """)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();
        Assert.Empty(diagnostics);
    }

    /// <summary>
    /// A field that passes its declaration's type parameter to a generic
    /// declaration, at any depth and inside any container, composes: the
    /// declaration's parser takes that parameter's element parser and hands
    /// it on, so a recursive <c>Tree&lt;T&gt;</c> has a boundary parser
    /// (#1480, criterion 6). A type case over the same type is still
    /// reported.
    /// </summary>
    [Theory]
    [InlineData("Pair<T>")]
    [InlineData("Pair<Pair<T>>")]
    [InlineData("List<Tree<T>>")]
    [InlineData("Option<Tree<T>>")]
    [InlineData("Map<String, Pair<T>>")]
    [InlineData("Duo<T, Integer>")]
    public void AFieldPassingItsOwnTypeParameterOn_IsNotReported(string type)
    {
        var diagnostics = Analyze($$"""
            module Test.Own
            shape Pair<T> {
              V: T
            }
            shape Duo<K, W> {
              A: K
              B: W
            }
            union Tree<T> {
              Node(V: T, Kids: List<Tree<T>>)
              Leaf
            }
            shape Holder<T> {
              P: {{type}}
            }
            union Variant<T> {
              Has(P: {{type}})
              Empty
            }
            entity Kept<T> {
              Id: T
              P: {{type}}
            }
            union Cased<T>({{type}}, Integer)
            """)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();
        var only = Assert.Single(diagnostics);
        Assert.StartsWith($"Case '{type}' of union 'Cased'", only.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericArity_FollowsTheSelectivelyImportedDeclaration()
    {
        var diagnostics = AnalyzeModules(
            """
            module Test.ParserOwner
            shape Parcel<T> { Value: T }
            """,
            """
            module Test.ParserUse
            import Test.ParserOwner { Parcel }
            shape Bad { Value: Parcel<List<String>> }
            shape Good { Value: Parcel<String> }
            """,
            """
            module Test.ParserUnrelated
            type Parcel: String
            """)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Equal(3, only.Location.Line);
        Assert.Equal(13, only.Location.Column);
        Assert.Equal(
            "Field 'Value' has type 'Parcel<List<String>>', whose boundary parser cannot be generated: "
            + "the generic type argument 'List<String>' is a container, "
            + "which is not composable as an element parser.",
            only.Message);
    }

    /// <summary>
    /// A union's type case follows the field rule: a case over a generic
    /// declaration whose type argument is a type parameter or a container is
    /// TRULIC2052 at the case, as the field form is, and never reaches the
    /// emitter's <c>#error</c>. The other cases of each union compose, so each
    /// module reports the one case.
    /// </summary>
    [Theory]
    [InlineData("union Loaded<T>(Pair<T>, Card)", "Loaded", "Pair<T>", "T")]
    [InlineData("union Box<T>(Pair<T>) { Nothing }", "Box", "Pair<T>", "T")]
    [InlineData("union Loaded<T>(Pair<List<T>>, Card)", "Loaded", "Pair<List<T>>", "List<T>")]
    [InlineData("union Loaded(Pair<List<Integer>>, Card)", "Loaded", "Pair<List<Integer>>", "List<Integer>")]
    [InlineData("union Loaded<T>(List<Pair<T>>, Card)", "Loaded", "List<Pair<T>>", "T")]
    [InlineData("union Loaded<T>(Option<Pair<T>>, Card)", "Loaded", "Option<Pair<T>>", "T")]
    [InlineData("union Loaded<T>(Map<String, Pair<T>>, Card)", "Loaded", "Map<String, Pair<T>>", "T")]
    [InlineData("union Loaded<T>(Inner<T>, Card)", "Loaded", "Inner<T>", "T")]
    [InlineData("union Loaded<T>(Card, Pair<T>)", "Loaded", "Pair<T>", "T")]
    public void ATypeCaseWhoseArgumentDoesNotCompose_IsReportedAtTheCase(
        string union, string unionName, string caseType, string argument)
    {
        string[] lines =
        [
            "module Test.Cases",
            "shape Pair<T> {", "  V: T", "}",
            "shape Card {", "  N: Integer", "}",
            "union Inner<T> {", "  Full(V: T)", "  Empty", "}",
            union,
        ];
        var column = union.IndexOf(caseType, StringComparison.Ordinal) + 1;

        var only = Assert.Single(Analyze(string.Join("\n", lines) + "\n"));
        Assert.Equal(DiagnosticCodes.BoundaryParserUnsupportedType, only.Code);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Equal(lines.Length, only.Location.Line);
        Assert.Equal(column, only.Location.Column);
        Assert.Equal(
            $"Case '{caseType}' of union '{unionName}' has a type whose boundary parser cannot be generated: "
            + $"the generic type argument '{argument}' {(argument == "T" ? "is a type parameter" : "is a container")}, "
            + "which is not composable as an element parser.",
            only.Message);
    }

    /// <summary>
    /// The message names the innermost argument that has no element parser,
    /// with the reason for its kind, at a case, a field and an alias base
    /// alike: <c>T</c> inside <c>Pair&lt;Pair&lt;T&gt;&gt;</c> is a type
    /// parameter, <c>List&lt;Integer&gt;</c> inside
    /// <c>Pair&lt;Pair&lt;List&lt;Integer&gt;&gt;&gt;</c> is a container, and a
    /// trait, an error or a built-in type the parser does not read has no
    /// boundary parser. An alias declares no type
    /// parameter, so the nested <c>T</c> has no alias cell, and a field passes
    /// its declaration's own parameter on, so it has no field cell
    /// (<see cref="AFieldPassingItsOwnTypeParameterOn_IsNotReported"/>).
    /// </summary>
    [Theory]
    [InlineData("case", "Pair<Pair<T>>", "'T' is a type parameter, which is not composable as an element parser")]
    [InlineData("case", "Pair<Pair<List<Integer>>>", "'List<Integer>' is a container, which is not composable as an element parser")]
    [InlineData("field", "Pair<Pair<List<Integer>>>", "'List<Integer>' is a container, which is not composable as an element parser")]
    [InlineData("alias", "Pair<Pair<List<Integer>>>", "'List<Integer>' is a container, which is not composable as an element parser")]
    [InlineData("case", "Pair<Totalled>", "'Totalled' is a trait, which has no boundary parser")]
    [InlineData("field", "Pair<Totalled>", "'Totalled' is a trait, which has no boundary parser")]
    [InlineData("alias", "Pair<Totalled>", "'Totalled' is a trait, which has no boundary parser")]
    [InlineData("case", "Pair<Pair<Bad>>", "'Bad' is an error, which has no boundary parser")]
    [InlineData("field", "Pair<Pair<Bad>>", "'Bad' is an error, which has no boundary parser")]
    [InlineData("alias", "Pair<Pair<Bad>>", "'Bad' is an error, which has no boundary parser")]
    [InlineData("case", "Pair<CalendarDuration>", "'CalendarDuration' is a built-in type, which has no boundary parser")]
    [InlineData("field", "Pair<CalendarDuration>", "'CalendarDuration' is a built-in type, which has no boundary parser")]
    [InlineData("alias", "Pair<CalendarDuration>", "'CalendarDuration' is a built-in type, which has no boundary parser")]
    public void TheMessage_NamesTheInnermostArgumentAndItsKind(string position, string type, string reason)
    {
        var (declaration, subject) = position switch
        {
            "case" => ($"union U<T>({type}, Card)", $"Case '{type}' of union 'U' has a type"),
            "field" => ($"shape H<T> {{\n  P: {type}\n}}", $"Field 'P' has type '{type}',"),
            _ => ($"type A: {type}", $"Alias 'A' has base type '{type}',"),
        };
        var only = Assert.Single(Analyze(
            "module Test.Innermost\n"
            + "shape Pair<T> {\n  V: T\n}\n"
            + "shape Card {\n  N: Integer\n}\n"
            + "trait Totalled {\n  N: Integer\n}\n"
            + "error Bad {\n  Oops\n}\n"
            + declaration + "\n"));

        Assert.Equal(DiagnosticCodes.BoundaryParserUnsupportedType, only.Code);
        Assert.Equal(
            $"{subject} whose boundary parser cannot be generated: the generic type argument {reason}.",
            only.Message);
    }

    /// <summary>
    /// A generic declaration written with the wrong number of type arguments
    /// is TRULIC2019 alone: the arity error owns it, and the boundary rule
    /// makes no claim about a parser for a type that does not exist. The
    /// outer type and a nested argument are both read, at a case and a field.
    /// </summary>
    [Theory]
    [InlineData("case", "Pair<T, T>")]
    [InlineData("field", "Pair<T, T>")]
    [InlineData("case", "Pair<Pair<T, T>>")]
    [InlineData("field", "Pair<Pair<T, T>>")]
    public void AWrongArgumentCount_IsOnlyTheArityError(string position, string type)
    {
        var declaration = position == "case"
            ? $"union N<T>({type}, Card)"
            : $"shape H<T> {{\n  P: {type}\n}}";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(
            "module Test.Arity\n"
            + "shape Pair<T> {\n  V: T\n}\n"
            + "shape Card {\n  N: Integer\n}\n"
            + declaration + "\n")])
            .Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var only = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.GenericArityMismatch, only.Code);
    }

    /// <summary>
    /// An argument that names no type is the binder's TRULIC2001 alone: it
    /// binds to nothing, so it makes no claim about a parser, as an outer type
    /// that binds to nothing makes none.
    /// </summary>
    [Theory]
    [InlineData("case", "Pair<Missing>")]
    [InlineData("field", "Pair<Missing>")]
    [InlineData("alias", "Pair<Missing>")]
    [InlineData("case", "Pair<Pair<Missing>>")]
    [InlineData("field", "List<Pair<Missing>>")]
    [InlineData("alias", "Map<String, Pair<Missing>>")]
    public void AnArgumentThatNamesNoType_IsOnlyTheUnresolvedName(string position, string type)
    {
        var declaration = position switch
        {
            "case" => $"union U({type}, Card)",
            "field" => $"shape H {{\n  P: {type}\n}}",
            _ => $"type A: {type}",
        };
        var source = "module Test.Missing\n"
            + "shape Pair<T> {\n  V: T\n}\n"
            + "shape Card {\n  N: Integer\n}\n"
            + declaration + "\n";
        Assert.Empty(Analyze(source));
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)])
            .Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var only = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndefinedType, only.Code);
        Assert.Contains("'Missing'", only.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The silence side: a case over a generic declaration at a concrete
    /// argument, an alias over one, a container over the union's parameter,
    /// and a plain shape compose, so nothing is reported.
    /// </summary>
    [Fact]
    public void TypeCasesThatCompose_AreNotReported()
    {
        Assert.Empty(Analyze("""
            module Test.Composing
            shape Pair<T> {
              V: T
            }
            shape Card {
              N: Integer
            }
            type IntPair: Pair<Integer>
            union Concrete<T>(Pair<Integer>, List<T>)
            union Aliased<T>(IntPair, Map<String, T>) {
              Nothing
            }
            union Plain(Card, Pair<Card>)
            union Nested(Pair<Pair<Card>>, Pair<Pair<Integer>>)
            """));
    }

    /// <summary>
    /// A type case binds the declaration its import selects, so that
    /// declaration's arity decides: the library's generic <c>Pair</c>, not an
    /// unrelated module's <c>Pair</c> alias over a string.
    /// </summary>
    [Fact]
    public void ATypeCase_FollowsTheSelectivelyImportedDeclaration()
    {
        var only = Assert.Single(AnalyzeModules(
            """
            module Test.CaseOwner
            shape Pair<T> {
              V: T
            }
            """,
            """
            module Test.CaseUse
            import Test.CaseOwner { Pair }
            shape Card {
              N: Integer
            }
            union Loaded<T>(Pair<T>, Card)
            """,
            """
            module Test.CaseUnrelated
            type Pair: String
            """));
        Assert.Equal(DiagnosticCodes.BoundaryParserUnsupportedType, only.Code);
        Assert.Equal(6, only.Location.Line);
        Assert.Equal(17, only.Location.Column);
        Assert.StartsWith("Case 'Pair<T>' of union 'Loaded'", only.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A built-in argument composes when the generated parser reads it as a
    /// scalar, which <c>Duration</c> and <c>Rational</c> are, in a field and in
    /// a type case alike. The analyzer reads the emitter's scalar list, so a
    /// scalar the emitter parses is not reported as a container or type
    /// parameter.
    /// </summary>
    [Fact]
    public void EveryScalarTheParserReads_ComposesInAFieldAndACase()
    {
        Assert.Empty(Analyze("""
            module Test.Scalars
            shape Pair<T> {
              V: T
            }
            shape Holder {
              D: Pair<Duration>
              R: Pair<Rational>
            }
            union Lo(Pair<Duration>, Pair<Rational>)
            """));
    }
}
