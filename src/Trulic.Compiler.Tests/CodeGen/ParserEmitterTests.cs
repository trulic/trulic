using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Exercises the <see cref="ParserEmitter"/> paths the example corpus does not
/// reach: parsers spliced onto the type, the internally-tagged ($type) union
/// encoding, the hybrid name-then-infer code mapping, referenced-field-gated
/// cross-field deferral, generic-instantiation fields, and opaque fallbacks.
/// </summary>
public class ParserEmitterTests
{
    private static List<(string HintName, string SourceText)> EmitAll(string source)
    {
        var module = TrulicParser.Parse(source);
        return CSharpEmitter.Emit(module).ToList();
    }

    // Parsers are now members on the type itself, so the parser code lives in
    // the type's own file.
    private static string Type(List<(string HintName, string SourceText)> files, string typeName) =>
        files.Single(f => f.HintName == $"{typeName}.g.cs").SourceText;

    [Fact]
    public void ParsersAreEmittedOnTheType_NoSiblingClass()
    {
        var files = EmitAll("module Test.OnType\nshape Product { Name: String }");
        Assert.DoesNotContain(files, f => f.HintName == "ProductParser.g.cs");
        var product = Type(files, "Product");
        Assert.Contains("public static ParseResult<Product> Parse(", product);
        Assert.Contains("internal static ParseResult<Product> ParseAt(", product);
        Assert.Contains(files, f => f.HintName == "__TrulicParseSupport.g.cs");
    }

    [Fact]
    public void UnresolvedFieldType_FallsBackToOpaqueCast()
    {
        var files = EmitAll("module Test.Opaque\nshape Invoice { Line: Widget }");
        var invoice = Type(files, "Invoice");
        Assert.Contains("is Widget", invoice);
        Assert.Contains("InvalidFormat", invoice);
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
        var bag = Type(files, "Bag");
        Assert.Contains("Option.Some", bag);
        Assert.Contains("Option<string>", bag);
        Assert.Contains("Option<long>", bag);
    }

    [Fact]
    public void Union_UsesInternallyTaggedDiscriminator_AndSynthesizesVariantPath()
    {
        var files = EmitAll("""
            module Test.Union
            union Payment {
              Cash
              Card(Number: String)
            }
            """);
        var payment = Type(files, "Payment");
        Assert.Contains("\"$type\"", payment);
        Assert.Contains("\"UnknownUnionTag\"", payment);
        // Variant name is synthesized into the payload path.
        Assert.Contains("Combine(path, \"Card\")", payment);
        Assert.Contains("availableTags", payment);
    }

    [Fact]
    public void ExplicitStandardKind_WinsOverInference()
    {
        var files = EmitAll("module Test.Std\ntype Age: Integer\n  check value >= 0 rejects OutOfRange");
        var age = Type(files, "Age");
        Assert.Contains("\"OutOfRange\"", age);
        Assert.DoesNotContain("Custom:OutOfRange", age);
    }

    [Fact]
    public void RangePredicate_RescuesWouldBeCustomToOutOfRange()
    {
        var files = EmitAll("module Test.Rescue\ntype Score: Integer\n  check value >= 0 rejects MustBeNonNegative");
        var score = Type(files, "Score");
        // The kind name isn't standard/alias-family, but the range predicate
        // rescues it to OutOfRange instead of Custom:MustBeNonNegative.
        Assert.Contains("\"OutOfRange\"", score);
        Assert.DoesNotContain("Custom:MustBeNonNegative", score);
    }

    [Fact]
    public void LengthPredicate_RescuesToInvalidLength()
    {
        var files = EmitAll("module Test.Len\ntype Code: String\n  check value.length == 3 rejects WrongSize");
        var code = Type(files, "Code");
        Assert.Contains("\"InvalidLength\"", code);
    }

    [Fact]
    public void NonStandardNonInferableKind_StaysCustom()
    {
        var files = EmitAll("module Test.Custom\ntype Token: String\n  check value.startsWith(\"tk_\") rejects BadPrefix");
        var token = Type(files, "Token");
        Assert.Contains("Custom:BadPrefix", token);
    }

    [Fact]
    public void CrossFieldCheck_IsGatedOnReferencedFieldOkFlags()
    {
        var files = EmitAll("""
            module Test.Cross
            shape Caps {
              Count: Integer
              Limit: Integer
              Other: Integer
              check Count <= Limit rejects Over because "cap"
            }
            """);
        var caps = Type(files, "Caps");
        // Gated only on the fields it references (Count, Limit) — not Other.
        Assert.Contains("__ok_Count && __ok_Limit", caps);
        Assert.DoesNotContain("__ok_Other &&", caps);
        Assert.Contains("Custom:Over", caps);
    }

    [Fact]
    public void GenericInstantiationField_ThreadsElementParserDelegate()
    {
        var files = EmitAll("""
            module Test.Generic
            shape Box<T> { Item: T }
            shape Order { Id: Uuid }
            shape Crate { Boxed: Box<Order> }
            """);
        var crate = Type(files, "Crate");
        // Box<Order>.ParseAt is called with Order.ParseAt as the element parser.
        Assert.Contains("Box<Order>.ParseAt(", crate);
        Assert.Contains("Order.ParseAt", crate);
    }

    [Fact]
    public void GenericInstantiationField_ScalarArg_ThreadsCoercionLambda()
    {
        var files = EmitAll("""
            module Test.GenericScalar
            shape Box<T> { Item: T }
            shape Crate { Boxed: Box<Integer> }
            """);
        var crate = Type(files, "Crate");
        Assert.Contains("Box<long>.ParseAt(", crate);
        Assert.Contains("TryLong", crate);
    }

    [Fact]
    public void Entity_GetsParser_WithDateAndTimeCoercion()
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
        var account = Type(files, "Account");
        Assert.Contains("ParseResult<Account> Parse(", account);
        Assert.Contains("new Account(Id, Opened, At, Balance)", account);
        Assert.Contains("TryDateOnly", account);
        Assert.Contains("TryTimeOnly", account);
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
        var money = Type(files, "Money");
        Assert.Contains("Cents.ParseAt", money);
        Assert.Contains("ParseResult.Failure<Money>", money);
    }

    [Fact]
    public void PiiField_RedactsNestedSubtree()
    {
        var files = EmitAll("""
            module Test.Pii
            tag PII propagates
            shape Inner { Phone: String }
            shape Outer {
              @PII
              Secret: Inner
            }
            """);
        var outer = Type(files, "Outer");
        // Errors bubbling up from the nested parser are redacted at the boundary.
        Assert.Contains("Redact(", outer);
    }

    [Fact]
    public void DeeplyNestedGenericFields_BuildRecursiveElementParsers()
    {
        // Exercises the recursive element-parser builder across multiple
        // nesting shapes (List of List, Map of List, Option of Map).
        var files = EmitAll("""
            module Test.NestedGen
            shape Deep {
              Matrix: List<List<Int32>>
              Index: Map<String, List<Int64>>
              Maybe: Option<Map<String, Decimal>>
            }
            """);
        var deep = Type(files, "Deep");
        Assert.Contains("public static ParseResult<Deep> Parse(", deep);
        Assert.Contains("TryLong", deep);  // Int64 element of the nested List
        Assert.Contains("TryInt", deep);   // Int32 element of the nested List
    }

    [Fact]
    public void CrossFieldChecks_OverDifferentExpressionShapes_AreClassifiedAndEmitted()
    {
        // The check-classifier walks each constraint to find referenced fields;
        // these constraints exercise the call, list, and conditional arms of
        // that walk and land in the cross-field bucket (two fields each).
        var files = EmitAll("""
            module Test.CrossChecks
            error RangeError { OutOfRange }
            shape Window {
              Lo: Int32
              Hi: Int32
              Mode: Int32
              check Lo < Hi rejects RangeError.OutOfRange
              check [Lo, Hi].contains(Mode) rejects RangeError.OutOfRange
            }
            """);
        var window = Type(files, "Window");
        Assert.Contains("public static ParseResult<Window> Parse(", window);
    }

    [Fact]
    public void AllScalarFieldTypes_EmitTheirCoercionHelpers()
    {
        // One field per built-in scalar coercion so every TryScalarSupport arm
        // is exercised in a single parser.
        var files = EmitAll("""
            module Test.Scalars
            shape Every {
              I32: Int32
              I64: Int64
              Def: Integer
              Dec: Decimal
              Txt: String
              Flag: Boolean
              Id: Uuid
              At: DateTime
              Day: Date
              Clock: Time
              Raw: Bytes
            }
            """);
        var every = Type(files, "Every");
        foreach (var helper in new[]
        {
            "TryInt", "TryLong", "TryDecimal", "TryString", "TryBool",
            "TryGuid", "TryDateTimeOffset", "TryDateOnly", "TryTimeOnly", "TryBytes",
        })
        {
            Assert.Contains(helper, every);
        }
    }
}
