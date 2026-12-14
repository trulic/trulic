using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Hir;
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
        Assert.Contains("public static global::Trulic.Runtime.ParseResult<Product> Parse(", product);
        Assert.Contains("internal static global::Trulic.Runtime.ParseResult<Product> ParseAt(", product);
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
        var files = EmitAll("module Test.Len\ntype Code: String\n  check value.Length == 3 rejects WrongSize");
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
        Assert.Contains("global::Test.Generic.Box<global::Test.Generic.Order>.ParseAt(", crate);
        Assert.Contains("global::Test.Generic.Order.ParseAt", crate);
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
        Assert.Contains("global::Trulic.Runtime.ParseResult<Account> Parse(", account);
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
        Assert.Contains("global::Trulic.Runtime.ParseResult.Failure<Money>", money);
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
              Matrix: List<List<Integer>>
              Index: Map<String, List<Decimal>>
              Maybe: Option<Map<String, Decimal>>
            }
            """);
        var deep = Type(files, "Deep");
        Assert.Contains("public static global::Trulic.Runtime.ParseResult<Deep> Parse(", deep);
        Assert.Contains("TryLong", deep);     // Integer element of the nested List
        Assert.Contains("TryDecimal", deep);  // Decimal element of the nested List
        Assert.DoesNotContain("TryInt(", deep);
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
              Lo: Integer
              Hi: Integer
              Mode: Integer
              check Lo < Hi rejects RangeError.OutOfRange
              check [Lo, Hi].contains(Mode) rejects RangeError.OutOfRange
            }
            """);
        var window = Type(files, "Window");
        Assert.Contains("public static global::Trulic.Runtime.ParseResult<Window> Parse(", window);
    }

    /// <summary>
    /// The scalar coercion axis: every built-in scalar a field can declare, and
    /// the helper its binding must call. The fixture below is generated from
    /// this table, so a new scalar crosses both sides at once.
    /// </summary>
    private static readonly (string Field, string Type, string Helper, string Host)[] Scalars =
    [
        ("Def", "Integer", "TryLong", "long"),
        ("Dec", "Decimal", "TryDecimal", "decimal"),
        ("Txt", "String", "TryString", "string"),
        ("Flag", "Boolean", "TryBool", "bool"),
        ("Id", "Uuid", "TryGuid", "global::System.Guid"),
        ("At", "Instant", "TryDateTimeOffset", "global::System.DateTimeOffset"),
        ("Label", "LocalDateTime", "TryDateTime", "global::System.DateTime"),
        ("Day", "Date", "TryDateOnly", "global::System.DateOnly"),
        ("Clock", "Time", "TryTimeOnly", "global::System.TimeOnly"),
        ("Raw", "Bytes", "TryBytes", "global::Trulic.Runtime.TrulicBytes"),
    ];

    public static TheoryData<string, string, string> ScalarCoercions()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (field, type, helper, _) in Scalars) data.Add(field, type, helper);
        return data;
    }

    private static string EveryScalar() =>
        "module Test.Scalars\nshape Every {\n"
        + string.Concat(Scalars.Select(s => $"  {s.Field}: {s.Type}\n"))
        + "}";

    /// <summary>
    /// Pins the whole binding a scalar field lowers to, not the helper's name:
    /// the call, the assignment, and — the part #724 found untested — the code
    /// the refusal reports. Only <c>Instant</c> reads its code out of the
    /// helper, because only it distinguishes a missing zone from a malformed
    /// value (#724); every other refusal is <c>InvalidFormat</c>. A zoneless
    /// <c>LocalDateTime</c> ACCEPTS the value an instant calls MissingTimeZone
    /// (ADR-0029), so it carries no second code.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalarCoercions))]
    public void ScalarField_LowersToItsHelperCall_AndItsRefusalCode(string field, string type, string helper)
    {
        var every = Type(EmitAll(EveryScalar()), "Every");
        var isInstant = type == "Instant";
        // The out variables are declared at the host type the helper writes
        // (#1241), never inferred.
        var host = Scalars.Single(s => s.Field == field).Host;
        var outs = isInstant ? $"out {host} __v_0, out string __code_0" : $"out {host} __v_0";
        var code = isInstant ? "__code_0" : "\"InvalidFormat\"";

        Assert.Contains(
            $"if (__TrulicParseSupport.{helper}(__raw_{field}, {outs})) {{ {field} = __v_0; _ = true; }}",
            every, StringComparison.Ordinal);
        Assert.Contains(
            $"else errors.Add(new global::Trulic.Runtime.ParseError(__TrulicParseSupport.Combine(path, \"{field}\"), {code}, "
                + $"null, __TrulicParseSupport.MetaActual(__raw_{field})));",
            every, StringComparison.Ordinal);
    }

    /// <summary>
    /// The scalar → code mapping is total and has exactly one non-InvalidFormat
    /// arm. Counting both sides catches a second coercion silently acquiring the
    /// two-code shape, which a per-field assertion cannot see. A scalar field
    /// with a JSON converter repeats its field's refusal code.
    /// </summary>
    [Fact]
    public void ExactlyOneScalarCoercion_ChoosesItsOwnRefusalCode()
    {
        var every = Type(EmitAll(EveryScalar()), "Every");

        var syntax = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(every).GetRoot();
        var record = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.RecordDeclarationSyntax>()
            .Single(node => node.Identifier.Text == "Every").ToFullString();
        var converters = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
            .Where(node => node.BaseList?.Types.Any(type => type.Type.ToString().StartsWith(
                "global::System.Text.Json.Serialization.JsonConverter<", StringComparison.Ordinal)) == true).ToArray();
        var expectedConverters = Scalars.Where(scalar => scalar.Type is "String" or "Integer" or "Boolean" or "Uuid" or "Decimal" or "Rational"
                or "Instant" or "LocalDateTime" or "Duration" or "Date" or "Time")
            .Select(scalar => $"__Trulic5Every{scalar.Field.Length}{scalar.Field}Form").Order().ToArray();
        Assert.Equal(expectedConverters, converters.Select(node => node.Identifier.Text).Order().ToArray());
        Assert.Equal(1, Occurrences(record, "out string __code_0"));
        Assert.Equal(Scalars.Length - 1, Occurrences(record, ", \"InvalidFormat\", null, "));
        Assert.All(converters, converter =>
        {
            var instant = converter.Identifier.Text == "__Trulic5Every2AtForm";
            Assert.Equal(instant ? 1 : 0, Occurrences(converter.ToFullString(), "out string __code_0"));
            Assert.Equal(instant ? 0 : 1, Occurrences(converter.ToFullString(), ", \"InvalidFormat\", null, "));
        });
        Assert.Equal(2, Occurrences(every, "out string __code_0"));
        Assert.Equal(Scalars.Length - 1 + expectedConverters.Length - 1, Occurrences(every, ", \"InvalidFormat\", null, "));
    }

    /// <summary>
    /// A declaration of another module is refused rather than read as the registry module's declaration of the same
    /// name: a parser for <c>App.State</c> is not a parser for <c>Lib.State</c>.
    /// </summary>
    [Fact]
    public void EmitMembers_RefusesADeclarationOfAnotherModule_WithTheSameName()
    {
        var lib = TrulicParser.Parse("""
            module Lib

            enum State { Open, Closed }
            """);
        var app = TrulicParser.Parse("""
            module App

            enum State { Draft }
            """);
        var registry = ParserEmitter.Registry.Build(app, [app, lib]);
        var foreign = HirBinder.Bind(lib, [lib, app]).Declaration<BoundEnumDecl>("State")!;
        var own = registry.Session.Declared<BoundEnumDecl>("State");

        Assert.Throws<ArgumentException>(() => ParserEmitter.EmitMembers(foreign, registry));
        Assert.Contains("\"Draft\"", ParserEmitter.EmitMembers(own, registry), StringComparison.Ordinal);
    }

    [Fact]
    public void StandaloneRegistryBuild_EmitsParsersAndReusesRegistryAcrossAliasesAndRecords()
    {
        var module = TrulicParser.Parse("""
            module Test.StandaloneRegistry

            type First: Integer
            type Second: Integer
              check value > 0 rejects "must be positive"

            shape Box {
              Amount: Integer
              check Amount >= 0 rejects "non-negative"
            }

            entity Item {
              Id: Uuid
              Name: String
            }
            """);

        var registry = ParserEmitter.Registry.Build(module, [module]);
        var aliases = registry.Session.Core!.Source.DeclarationsOf<BoundTypeAliasDecl>().ToList();
        var shape = registry.Session.Declared<BoundShapeDecl>("Box");
        var entity = registry.Session.Declared<BoundEntityDecl>("Item");

        Assert.Contains("ParseAt(", ParserEmitter.EmitMembers(aliases[0], registry), StringComparison.Ordinal);
        Assert.Contains("ParseAt(", ParserEmitter.EmitMembers(aliases[1], registry), StringComparison.Ordinal);
        Assert.Contains("ParseAt(", ParserEmitter.EmitMembers(shape, registry), StringComparison.Ordinal);
        Assert.Contains("ParseAt(", ParserEmitter.EmitMembers(entity, registry), StringComparison.Ordinal);
        Assert.Contains("readonly record struct First", TypeEmitter.Emit(aliases[0], registry, docCrefs: null, chainConversionTypes: null, rejectionIdentity: null, boxValue: false, registry.Session), StringComparison.Ordinal);
        Assert.Contains("readonly record struct Second", TypeEmitter.Emit(aliases[1], registry, docCrefs: null, chainConversionTypes: null, rejectionIdentity: null, boxValue: false, registry.Session), StringComparison.Ordinal);
    }

    private static int Occurrences(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
