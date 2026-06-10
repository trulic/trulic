using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Exercises the rarer <see cref="ParserEmitter"/> code paths that the
/// snapshot and example corpus do not reach: a trait-typed (opaque) field, an
/// <c>Option</c> nested inside a list and a map, a standard-named rejection
/// kind, an alias-of-alias base, and a single-field check on a present field.
/// </summary>
public class ParserEmitterTests
{
    private static List<(string HintName, string SourceText)> EmitAll(string source)
    {
        var module = TrulicParser.Parse(source);
        return CSharpEmitter.Emit(module).ToList();
    }

    private static string Parser(List<(string HintName, string SourceText)> files, string typeName) =>
        files.Single(f => f.HintName == $"{typeName}Parser.g.cs").SourceText;

    [Fact]
    public void UnresolvedFieldType_FallsBackToOpaqueCast()
    {
        // A field type the registry does not know (neither builtin nor a
        // declared parseable type) binds via a defensive opaque CLR cast.
        var files = EmitAll("""
            module Test.Opaque
            shape Invoice {
              Line: Widget
            }
            """);
        var parser = Parser(files, "Invoice");
        Assert.Contains("is Widget", parser);
        Assert.Contains("InvalidFormat", parser);
    }

    [Fact]
    public void OptionNestedInList_AndMap_AreParsed()
    {
        var files = EmitAll("""
            module Test.NestedOption
            shape Bag {
              Opts: List<Option<String>>
              Lookup: Map<String, Option<Integer>>
            }
            """);
        var parser = Parser(files, "Bag");
        // Inner Option handling emits Option.Some on a present element/value.
        Assert.Contains("Option.Some", parser);
        Assert.Contains("Option<string>", parser);
        Assert.Contains("Option<int>", parser);
    }

    [Fact]
    public void StandardNamedRejectionKind_MapsToStandardCode()
    {
        var files = EmitAll("""
            module Test.StdCode
            type Age: Integer
              check value >= 0 rejects OutOfRange
            """);
        var parser = Parser(files, "Age");
        Assert.Contains("\"OutOfRange\"", parser);
        Assert.DoesNotContain("Custom:OutOfRange", parser);
    }

    [Fact]
    public void AliasOfAlias_CoercesThroughUnderlyingParser()
    {
        var files = EmitAll("""
            module Test.Chain
            type Cents: Integer
              check value >= 0 rejects InvalidCents("non-negative")
            type Money: Cents
              check value >= 0 rejects InvalidMoney("non-negative")
            """);
        var parser = Parser(files, "Money");
        // Money's base is the Cents alias, so coercion routes through CentsParser.
        Assert.Contains("CentsParser.ParseAt", parser);
        Assert.Contains("ParseResult.Failure<Money>", parser);
    }

    [Fact]
    public void Checks_UnaryAndBareRejection_AndCrossField()
    {
        var files = EmitAll("""
            module Test.Checks
            shape Caps {
              Count: Integer
              Limit: Integer
              check !(Count == 0) rejects NonZero
              check Count <= Limit rejects Over because "cap exceeded"
            }
            """);
        var parser = Parser(files, "Caps");
        // Single-field check (references only Count via `not (...)`) maps a bare
        // rejection kind to a Custom: code.
        Assert.Contains("Custom:NonZero", parser);
        // Cross-field check (Count + Limit) is deferred behind the per-field
        // gate and carries the `because` rationale as its message.
        Assert.Contains("if (!draft && errors.Count == 0)", parser);
        Assert.Contains("Custom:Over", parser);
        Assert.Contains("cap exceeded", parser);
    }

    [Fact]
    public void Entity_GetsParser()
    {
        var files = EmitAll("""
            module Test.Ent
            entity Account {
              Id: Uuid
              Opened: Date
              At: Time
              Balance: Decimal
            }
            """);
        var parser = Parser(files, "Account");
        Assert.Contains("ParseResult<Account> Parse(", parser);
        Assert.Contains("new Account(Id, Opened, At, Balance)", parser);
        // Date/Time fields exercise the DateOnly/TimeOnly coercion arms.
        Assert.Contains("TryDateOnly", parser);
        Assert.Contains("TryTimeOnly", parser);
    }
}
