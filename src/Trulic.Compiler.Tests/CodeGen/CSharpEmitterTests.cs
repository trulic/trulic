using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class CSharpEmitterTests
{
    private static List<(string HintName, string SourceText)> EmitAll(string source)
    {
        var module = TrulicParser.Parse(source);
        return CSharpEmitter.Emit(module).ToList();
    }

    private static string EmitCombined(string source)
    {
        return string.Join("\n", EmitAll(source).Select(o => o.SourceText));
    }

    /// <summary>A value the core IR cannot give a form, such as an argument naming nothing, stops the emission at that
    /// value rather than writing a call around it.</summary>
    [Fact]
    public void ValueWithNoCoreForm_FailsTheEmission()
    {
        var error = Assert.Throws<InvalidOperationException>(() => EmitAll("""
            module Test.UnreadyIntrinsic

            pure Use(flag: Boolean): Boolean {
              return "alpha".startsWith(if (flag) { "a" } else { missing });
            }
            """));

        Assert.Contains("`missing` resolves to nothing", error.Message);
    }

    [Fact]
    public void ModuleWithTypeAlias_EmitsAtLeastOneFile()
    {
        var results = EmitAll("""
            module Test.Types
            type Money: Decimal
            """);

        // The alias's accumulating parser is emitted on the type itself; only
        // the per-module parse-support file is added alongside (#270).
        Assert.NotEmpty(results);
        var alias = Assert.Single(results, r => r.HintName == "Money.g.cs");
        Assert.Contains("ParseResult<Money> Parse(", alias.SourceText);
        Assert.Contains(results, r => r.HintName == "__TrulicParseSupport.g.cs");
    }

    [Fact]
    public void ModuleWithShape_EmitsShapeFile()
    {
        var results = EmitAll("""
            module Test.Shapes
            shape Product {
              Name: String
              Price: Decimal
            }
            """);

        var shapeFile = Assert.Single(results, r => r.HintName == "Product.g.cs");
        Assert.Contains("Product", shapeFile.SourceText);
        Assert.Contains("ParseResult<Product> Parse(", shapeFile.SourceText);
    }

    [Fact]
    public void ModuleWithUnion_EmitsUnionFile()
    {
        var results = EmitAll("""
            module Test.Unions
            union OrderStatus {
              Draft
              Confirmed
            }
            """);

        var unionFile = Assert.Single(results, r => r.HintName == "OrderStatus.g.cs");
        Assert.Contains("OrderStatus", unionFile.SourceText);
        Assert.Contains("ParseResult<OrderStatus> Parse(", unionFile.SourceText);
    }

    [Fact]
    public void ModuleWithTrait_EmitsTraitInterfaceFile()
    {
        var results = EmitAll("""
            module Test.Traits
            trait Auditable {
              CreatedAt: Instant
            }
            """);

        Assert.Single(results);
        Assert.Contains("interface IAuditable", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithError_EmitsErrorFile()
    {
        var results = EmitAll("""
            module Test.Errors
            error PaymentError {
              InsufficientFunds(Available: Decimal)
              CardDeclined(Reason: String)
            }
            """);

        Assert.Equal(["PaymentError.g.cs", "__TrulicParseSupport.g.cs"], results.Select(r => r.HintName));
        Assert.Contains("PaymentError", results[0].SourceText);
    }

    /// <summary>An error case's time field reads through a JSON converter,
    /// which calls the module's shared parse helpers, so they are emitted
    /// beside it.</summary>
    [Fact]
    public void ModuleWithAnErrorHoldingATime_EmitsTheParseHelpersBesideIt()
    {
        var results = EmitAll("""
            module Test.Errors
            error PaymentError {
              Expired(At: Instant)
            }
            """);

        Assert.Equal(["PaymentError.g.cs", "__TrulicParseSupport.g.cs"], results.Select(r => r.HintName));
    }

    [Fact]
    public void ModuleWithPureFunction_EmitsFunctionsFile()
    {
        var results = EmitAll("""
            module Test.Funcs
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Single(results);
        Assert.Contains("FuncsFunctions", results[0].SourceText);
    }

    // #922: the `///` Markdown reaches IntelliSense rendered — a code span is
    // `<c>`, or a cref when it names a declaration of the module, and
    // paragraphs and lists are `<para>` and `<list>`.
    [Fact]
    public void DocComment_RendersMarkdown_AndLinksDeclaredNames()
    {
        var source = EmitAll("""
            module Billing.Pay

            shape Order {
              Total: Decimal
            }

            /// Pays `Order` with `amount`; see `Refund` and `Missing`.
            ///
            /// 1. checks `amount > 0`
            ///    and the currency
            /// 2. settles
            pure Settle(order: Order, amount: Decimal): Decimal {
              return amount;
            }

            /// Undoes `Settle`.
            pure Refund(amount: Decimal): Decimal {
              return amount;
            }
            """).Single(r => r.HintName == "PayFunctions.g.cs").SourceText.ReplaceLineEndings("\n");

        Assert.Contains(
            """
                /// <summary>
                /// <para>Pays <see cref="global::Billing.Pay.Order"/> with <c>amount</c>; see <see cref="global::Billing.Pay.PayFunctions.Refund"/> and <c>Missing</c>.</para>
                /// <list type="number">
                ///   <item><description>checks <c>amount &gt; 0</c>
                /// and the currency</description></item>
                ///   <item><description>settles</description></item>
                /// </list>
                /// </summary>
                public static decimal Settle(this Order order, decimal amount)
            """.ReplaceLineEndings("\n"),
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            """
                /// <summary>
                /// Undoes <see cref="global::Billing.Pay.PayFunctions.Settle"/>.
                /// </summary>
                public static decimal Refund(decimal amount)
            """.ReplaceLineEndings("\n"),
            source,
            StringComparison.Ordinal);
    }

    // #922 (D2, D3): the generator never ran a row, so its XML states no
    // verified behavior, and a row's literal never reaches the comment.
    [Fact]
    public void FunctionXmlDoc_IsTheSummaryAlone_WithNoVerifyRow()
    {
        var source = EmitAll("""
            module Secrets.Check

            tag Secret

            /// Compares a password.
            pure Matches(password: @Secret String): Boolean
              verify "known password" {
                ("hunter2") == true
              }
            {
              return true;
            }
            """).Single(r => r.HintName == "CheckFunctions.g.cs").SourceText.ReplaceLineEndings("\n");

        var doc = string.Join("\n", source.Split('\n')
            .SkipWhile(l => !l.Contains("/// <summary>", StringComparison.Ordinal))
            .TakeWhile(l => l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
        Assert.Equal(
            """
                /// <summary>
                /// Compares a password.
                /// </summary>
            """.ReplaceLineEndings("\n"),
            doc);
        Assert.DoesNotContain("Verified behavior", source, StringComparison.Ordinal);
        Assert.DoesNotContain("known password", source, StringComparison.Ordinal);
    }

    // #922: constraints, examples, identity and variants live in the docs;
    // a type's XML comment is its summary.
    [Fact]
    public void TypeXmlDoc_IsTheSummaryAlone()
    {
        var source = EmitAll("""
            module Shop.Items

            error ItemError {
              Empty
            }

            /// A line item.
            shape Item {
              Name: String
              check Name != ""
                rejects ItemError.Empty
                because "an item has a name"

              example Sample {
                Name: "pen"
              }
            }
            """).Single(r => r.HintName == "Item.g.cs").SourceText.ReplaceLineEndings("\n");

        Assert.Contains(
            """
            /// <summary>
            /// A line item.
            /// </summary>
            [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            [global::System.Text.Json.Serialization.JsonConverterAttribute(typeof(__Trulic4ItemWireForm))]
            public sealed class Item
            """.ReplaceLineEndings("\n"),
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("<remarks>", source, StringComparison.Ordinal);
        Assert.DoesNotContain("an item has a name", source.Split("public sealed class Item")[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ModuleRationale_EmitsRemarksOnFunctionsClass()
    {
        // A whitespace-only line and a double blank line both separate
        // paragraphs; neither emits an empty <para>.
        var results = EmitAll("""
            module Test.Funcs

            rationale {
              Totals stay below 100 & never
              use List<T> scratch space.
            """ + "\n   \n" + """
                Indented lines keep their relative indent.


              See JIRA-42.
            }

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        var source = Assert.Single(results).SourceText.ReplaceLineEndings("\n");
        var expected = """
            /// <remarks>
            /// <para><strong>Rationale:</strong></para>
            /// <para>Totals stay below 100 &amp; never
            /// use List&lt;T&gt; scratch space.</para>
            /// <para>Indented lines keep their relative indent.</para>
            /// <para>See JIRA-42.</para>
            /// </remarks>
            [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            public static class FuncsFunctions
            """.ReplaceLineEndings("\n");
        Assert.Contains(expected, source);
        Assert.Equal(1, CountOccurrences(source, "<remarks>"));

        // The doc block must be well-formed XML, or consuming projects with
        // doc generation get CS1570 and IntelliSense drops the remarks.
        var xml = string.Join("\n", expected.Split('\n')
            .Where(l => l.StartsWith("/// ", StringComparison.Ordinal))
            .Select(l => l["/// ".Length..]));
        var remarks = System.Xml.Linq.XElement.Parse(xml);
        Assert.Equal(
            ["Rationale:", "Totals stay below 100 & never\nuse List<T> scratch space.",
             "Indented lines keep their relative indent.", "See JIRA-42."],
            remarks.Elements("para").Select(p => p.Value));
    }

    [Fact]
    public void ModuleRationale_EmptyBlock_EmitsNoRemarks()
    {
        var source = Assert.Single(EmitAll("""
            module Test.Funcs
            rationale {
            }
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """)).SourceText;

        Assert.DoesNotContain("///", source.Split("public static class FuncsFunctions")[0]);
    }

    [Fact]
    public void ModuleRationale_WithoutFunctions_StaysOutOfTheCSharp()
    {
        var results = EmitAll("""
            module Test.Types
            rationale {
              Money is never negative.
            }
            type Money: Decimal
            """);

        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.DoesNotContain("never negative", r.SourceText));
    }

    [Fact]
    public void XmlDocText_WithCSharpLineSeparators_StaysInsideTheComment()
    {
        // C# ends a line at U+2028, U+2029 and U+0085. Raw in a `///` line,
        // the rest of the line compiles as code: here, an extra field.
        var source = Assert.Single(EmitAll(
            "module Test.Funcs\n" +
            "rationale {\n  Keep\u2028int Leak1; it\u0085int Leak2;\n}\n" +
            "/// Adds\u2029int Leak3;\n" +
            "pure Add(a: Integer, b: Integer): Integer {\n  return a + b;\n}\n")).SourceText;

        var tree = CSharpSyntaxTree.ParseText(source);
        Assert.Empty(tree.GetDiagnostics());
        var cls = tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.Text == "FuncsFunctions");
        var member = Assert.Single(cls.Members);
        Assert.Equal("Add", Assert.IsType<MethodDeclarationSyntax>(member).Identifier.Text);
        Assert.Contains("Keep&#x2028;int Leak1; it&#x85;int Leak2;", source);
        Assert.Contains("Adds&#x2029;int Leak3;", source);
    }

    [Fact]
    public void ModuleWithoutRationale_FunctionsClassHasNoRemarks()
    {
        var source = Assert.Single(EmitAll("""
            module Test.Funcs
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """)).SourceText;

        Assert.DoesNotContain("<remarks>", source);
        Assert.DoesNotContain("///", source.Split("public static class FuncsFunctions")[0]);
    }

    private static int CountOccurrences(string text, string value) =>
        (text.Length - text.Replace(value, "").Length) / value.Length;

    [Fact]
    public void ModuleWithTag_EmitsTagAttributeFile()
    {
        var results = EmitAll("""
            module Test.Tags
            tag Public
            """);

        Assert.Single(results);
        Assert.Contains("PublicAttribute", results[0].SourceText);
    }

    [Fact]
    public void ModuleWithMultipleDeclarations_EmitsMultipleFiles()
    {
        var results = EmitAll("""
            module Test.Multi
            type Money: Decimal
            union OrderStatus {
              Draft
              Confirmed
            }
            shape Product {
              Name: String
            }
            """);

        // Three declaration files (parsers are members on each) plus the shared
        // parse-support file.
        Assert.Equal(4, results.Count);
        Assert.Contains(results, r => r.HintName == "Money.g.cs");
        Assert.Contains(results, r => r.HintName == "OrderStatus.g.cs");
        Assert.Contains(results, r => r.HintName == "Product.g.cs");
        Assert.Contains(results, r => r.HintName == "__TrulicParseSupport.g.cs");
    }

    [Fact]
    public void ModuleWithNoDeclarations_EmitsNothing()
    {
        var results = EmitAll("""
            module Test.Empty
            """);

        Assert.Empty(results);
    }

    [Fact]
    public void HintNames_FollowExpectedConvention()
    {
        var results = EmitAll("""
            module Test.Naming
            type Money: Decimal
            union Status { Active }
            trait Auditable { CreatedAt: Instant }
            error SomeError { Bad(Reason: String) }
            tag Public
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """);

        Assert.Contains(results, r => r.HintName == "Money.g.cs");
        Assert.Contains(results, r => r.HintName == "Status.g.cs");
        Assert.Contains(results, r => r.HintName == "IAuditable.g.cs");
        Assert.Contains(results, r => r.HintName == "SomeError.g.cs");
        Assert.Contains(results, r => r.HintName == "PublicAttribute.g.cs");
        Assert.Contains(results, r => r.HintName == "NamingFunctions.g.cs");
    }

    [Fact]
    public void GeneratedCode_ContainsNamespaceFromModuleName()
    {
        var combined = EmitCombined("""
            module Acme.Orders
            type Money: Decimal
            """);

        Assert.Contains("namespace Acme.Orders;", combined);
    }

    [Fact]
    public void GeneratedCode_ContainsUsingStatements()
    {
        var combined = EmitCombined("""
            module Test.Usings
            type Money: Decimal
            """);

        Assert.DoesNotContain("using System;", combined);
        Assert.Contains("using Trulic.Runtime;", combined);
    }

    [Fact]
    public void ModuleWithTypedAliasParam_EmitsFacadeWithModuleName()
    {
        var results = EmitAll("""
            module Test.Billing

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("BillingFunctionsFacade", facadeFile.SourceText);
        Assert.Contains("decimal amount", facadeFile.SourceText);
    }

    [Fact]
    public void FacadeWithRejects_UsesObjectErrorType()
    {
        var results = EmitAll("""
            module Test.Billing

            error CalcError {
              InvalidInput(Reason: String)
            }

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal
              rejects CalcError
            {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("Result<decimal, object>", facadeFile.SourceText);
    }

    [Fact]
    public void FacadeWithoutRejects_UsesStringErrorType()
    {
        var results = EmitAll("""
            module Test.Billing

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

            pure Calculate(amount: Money): Decimal {
              return amount.Value;
            }
            """);

        var facadeFile = results.FirstOrDefault(r => r.HintName.Contains("Facade"));
        Assert.NotNull(facadeFile.SourceText);
        Assert.Contains("Result<decimal, string>", facadeFile.SourceText);
    }

    // =========================================================================
    // v0.3 — Physical unit types codegen
    // =========================================================================

    [Fact]
    public void Shape_WithWeightField_EmitsUnitType()
    {
        var output = EmitCombined("""
            module Test.Units
            shape Package {
              Mass: Weight
            }
            """);
        Assert.Contains("Weight", output);
    }

    [Fact]
    public void HexByteLiteral_EmitsSinglePrefix()
    {
        var module = TrulicParser.Parse("""
            module Test.Bytes
            shape Attachment {
              Content: Bytes
              example Tiny {
                Content: [0x48, 0x69]
              }
            }
            """);
        var output = string.Join("\n", CodeGenPipeline.EmitProject([module], ["bytes.trulic"], config: null, EmitMode.Verification).Select(o => o.SourceText));
        Assert.Contains("0x48", output);
        Assert.Contains("0x69", output);
        Assert.DoesNotContain("0x0x", output);
    }

    [Fact]
    public void ExampleWithBuiltinTypedField_CoercesLiteral()
    {
        // String literals for `Uuid`/`Instant` fields have no implicit C#
        // conversion, so the example emitter wraps them at the field's type;
        // a `Bytes` field's list literal becomes a `byte[]`.
        var module = TrulicParser.Parse("""
            module Test.Coerce
            shape Record {
              Id: Uuid
              At: Instant
              Blob: Bytes
              example Sample {
                Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                At: "2026-01-20T12:00:00Z"
                Blob: [0x01, 0x02]
              }
            }
            """);
        var output = string.Join("\n", CodeGenPipeline.EmitProject([module], ["coerce.trulic"], config: null, EmitMode.Verification).Select(o => o.SourceText));
        Assert.Contains("new global::System.Guid(", output);
        Assert.Contains("global::System.DateTimeOffset.Parse(", output);
        Assert.Contains("new byte[]", output);
    }

    // =========================================================================
    // v0.3 — User-defined generics codegen
    // =========================================================================

    [Fact]
    public void GenericShape_EmitsGenericRecord()
    {
        var output = EmitCombined("""
            module Test.Generics
            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
            }
            """);
        Assert.Contains("Page<T>", output);
        Assert.Contains("record", output);
    }

    // =========================================================================
    // v0.3 — Trait field aliasing codegen
    // =========================================================================

    [Fact]
    public void FunctionWithTraitParameter_ResolvesToInterface()
    {
        // A trait is emitted as `I<Name>`; a function parameter or return
        // typed by the trait must resolve to that interface, not the bare
        // (non-existent) trait name.
        var output = EmitCombined("""
            module Test.TraitParam
            trait Billable {
              Amount: Decimal
            }
            pure ChargeRate(b: Billable): Decimal {
              return b.Amount;
            }
            """);
        Assert.Contains("IBillable b", output);
        Assert.DoesNotContain("(Billable b", output);
    }

    [Fact]
    public void StatementShapedMatch_EmitsOrderedTestsWithQualifiedVariantPatterns()
    {
        // A bare variant pattern resolves to the variant's nested record
        // type (`Status.Draft_`); a match whose arms are blocks lowers to
        // independent tests over one staged subject.
        var output = EmitCombined("""
            module Test.Match
            union Status {
              Draft
              Active
            }
            shape Order {
              State: Status
            }
            pure Advance(o: Order): Order {
              match o.State {
                Draft => {
                  return o with { State: Status.Active };
                }
                _ => {
                  return o;
                }
              };
            }
            """);
        Assert.Contains("@__trulic_match_subject", output);
        Assert.Contains("is global::Test.Match.Status.Variants.Draft", output);
        Assert.Contains("&& (true)", output);
    }

    [Fact]
    public void TransitionCheck_QualifiesBareShapeFieldReferences()
    {
        // Inside a transition, a bare field reference (`Total`) must resolve
        // to `self.Total` — the generated method receives the shape as
        // `self`. Transition parameters (`amount`) stay unqualified.
        var output = EmitCombined("""
            module Test.Trans
            union OrderStatus {
              Confirmed
              Paid
            }
            error OrderError {
              InvalidPayment(Expected: Decimal, Received: Decimal)
            }
            shape Order {
              Total: Decimal
              Status: OrderStatus
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.InvalidPayment(Total, amount)
                }
              }
            }
            """);
        Assert.Contains("self.Total", output);
        Assert.Contains("amount", output);
        Assert.DoesNotContain("== Total)", output);
    }

    [Fact]
    public void SplitIntrinsic_CoercesReceiverToString()
    {
        // `split` lowers to string.Split with the receiver cast to string,
        // so a constrained string-alias receiver resolves via its implicit
        // conversion.
        var output = EmitCombined("""
            module Test.Split
            type Email: String
            pure DomainOf(e: Email): String {
              return e.split("@")[1];
            }
            """);
        Assert.Contains(".Split(", output);
        Assert.Contains("(string)(", output);
        Assert.Contains("TrulicList.From<string>(", output);
    }

    [Fact]
    public void DecisionTableOverAlias_MatchesAgainstBaseTypeValue()
    {
        // A table input variable typed by a constrained alias is matched on
        // its `.Value` so constant and relational patterns compile.
        var output = EmitCombined("""
            module Test.Tbl
            type Money: Decimal
            pure Fee(amount: Money): Decimal {
              return table (amount) {
                (>= 100.00) => 0.00
                (_) => 5.00
              };
            }
            """);
        Assert.Contains("amount.Value", output);
    }

    [Fact]
    public void MatchOverAlias_ComparisonPatterns_MatchesAgainstBaseTypeValue()
    {
        // #289: like a table input, a match subject typed by a constrained
        // alias must dispatch on its `.Value` so the comparison patterns
        // (which C# permits only over primitives) compile. The negative-literal
        // arm exercises the same unwrap path.
        var output = EmitCombined("""
            module Test.Match
            type Money: Decimal
            pure Tier(amount: Money): String {
              return match amount {
                >= 100.00 => "high"
                -10.00    => "negative"
                _         => "low"
              };
            }
            """);
        Assert.Contains("decimal @__trulic_match_subject0 = amount.Value;", output);
        Assert.Contains("((global::Trulic.Runtime.Rational)(@__trulic_match_subject0)) >= global::Trulic.Runtime.Rational.ParseExact(\"100.00\")", output);
        Assert.Contains("((global::Trulic.Runtime.Rational)(@__trulic_match_subject0)) == global::Trulic.Runtime.Rational.ParseExact(\"-10.00\")", output);
    }

    [Fact]
    public void SignedLiteralPatterns_EmitCompleteOrderedArmLists()
    {
        var emitted = EmitAll("""
            module Test.SignedPatterns
            pure Whole(n: Integer): Integer {
              return match n {
                -1 => 1
                -9223372036854775808 => 2
                -0xFF => 3
                _ => 0
              };
            }
            pure Fraction(d: Decimal): Integer {
              return match d {
                -1.5 => 1
                _ => 0
              };
            }
            """);

        // Integer arms compare `long` directly; Decimal arms compare via exact Rational.
        string[] TestsFor(string methodName)
        {
            var method = emitted
                .SelectMany(file => CSharpSyntaxTree.ParseText(file.SourceText).GetRoot()
                    .DescendantNodes().OfType<MethodDeclarationSyntax>())
                .Single(method => method.Identifier.Text == methodName);
            return method.DescendantNodes().OfType<IfStatementSyntax>()
                .Select(test =>
                {
                    var condition = test.Condition.ToString();
                    var exact = System.Text.RegularExpressions.Regex.Match(condition,
                        @"^\(\(global::Trulic\.Runtime\.Rational\)\(@__trulic_match_subject\d+\)\) == global::Trulic\.Runtime\.Rational\.ParseExact\(""([^""]+)""\)$");
                    return exact.Success ? exact.Groups[1].Value : condition;
                })
                .ToArray();
        }

        Assert.Equal(
            [
                "@__trulic_match_subject0 is -1L",
                "@__trulic_match_subject0 is long.MinValue",
                "@__trulic_match_subject0 is -255L",
                "true",
            ],
            TestsFor("Whole"));
        Assert.Equal(["-1.5", "true"], TestsFor("Fraction"));
    }

    [Fact]
    public void ImplementBlock_EmitsInterfaceMapping()
    {
        var output = EmitCombined("""
            module Test.Traits
            trait Taxable {
              Total: Decimal
              Country: String
            }
            shape Order : Taxable {
              OrderTotal: Decimal
              ShipCountry: String
              implement Taxable {
                Total = OrderTotal
                Country = ShipCountry
              }
            }
            """);
        Assert.Contains("ITaxable", output);
        Assert.Contains("OrderTotal", output);
    }

    // =========================================================================
    // v0.3 — Deep path indexer codegen
    // =========================================================================

    [Fact]
    public void IndexedWithExpr_EmitsSetItemCall()
    {
        var output = EmitCombined("""
            module Test.Indexers
            shape LineItem { Quantity: Integer }
            shape Order { Items: List<LineItem> }
            pure UpdateQty(order: Order, idx: Integer, qty: Integer): Order {
              return order with { Items[idx].Quantity: qty };
            }
            """);
        Assert.Contains("UpdateItem", output);
    }

    [Fact]
    public void NestedIndexedWithExpr_EmitsNestedUpdateItem()
    {
        var output = EmitCombined("""
            module Test.Indexers
            shape Detail { Qty: Integer }
            shape Line { Details: List<Detail> }
            shape Order { Lines: List<Line> }
            pure UpdateDetail(order: Order, i: Integer, j: Integer, qty: Integer): Order {
              return order with { Lines[i].Details[j].Qty: qty };
            }
            """);
        // Should contain two nested UpdateItem calls for both indexed segments
        Assert.Contains("Lines", output);
        Assert.Contains("Details", output);

        var updateItemCount = output.Split("UpdateItem", System.StringSplitOptions.None).Length - 1;
        Assert.Equal(2, updateItemCount);
        Assert.Contains("UpdateItem(i,", output);
        Assert.Contains("UpdateItem(j,", output);
    }

    // =========================================================================
    // v0.3 — Decision table interval codegen
    // =========================================================================

    [Fact]
    public void TableWithIntervals_EmitsComparisonLogic()
    {
        var output = EmitCombined("""
            module Test.Tables
            pure Classify(amount: Decimal): String {
              return table (amount) {
                (> 100.00) => "high"
                (_)        => "low"
              };
            }
            """);
        Assert.Contains(">", output);
        Assert.Contains("100", output);
    }

    [Fact]
    public void MatchWithComparisonPredicates_EmitsRelationalArmTests()
    {
        // #289: match admits the same comparison-predicate patterns as table;
        // they lower to ordered exact comparisons over the staged subject.
        var output = EmitCombined("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > 100.00 => "high"
                _        => "low"
              };
            }
            """);
        Assert.DoesNotContain("switch", output);
        Assert.Contains("((global::Trulic.Runtime.Rational)(@__trulic_match_subject0)) > global::Trulic.Runtime.Rational.ParseExact(\"100.00\")", output);
        // The synthetic `_` placeholder of the comparison pattern must not leak
        // into the emitted relational pattern.
        Assert.DoesNotContain("_ > 100", output);
    }

    [Theory]
    [InlineData("Integer", "100")]
    [InlineData("Decimal", "100.00")]
    [InlineData("Rational", "0.123456789012345678901234567891")]
    public void ComparisonPatterns_EmitParseableExactArmTests(string numeric, string literal)
    {
        var files = EmitAll($$"""
            module Test.Compare
            union Box {
              Wide(W: {{numeric}})
              Nothing
            }
            pure Top(n: {{numeric}}): Integer {
              return match n {
                > {{literal}} => 1
                _ => 0
              };
            }
            pure Nested(b: Box): Integer {
              return match b {
                Wide { W: _ > {{literal}} } => 1
                _ => 0
              };
            }
            """);
        var trees = files.Select(file => CSharpSyntaxTree.ParseText(file.SourceText)).ToArray();
        Assert.Empty(trees.SelectMany(tree => tree.GetDiagnostics()));
        var conditions = trees.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>())
            .Select(test => System.Text.RegularExpressions.Regex.Replace(test.Condition.ToString(), @"__m\d+", "__m"))
            .Where(test => test.Contains("@__trulic_match_subject", StringComparison.Ordinal))
            .ToArray();
        if (numeric == "Integer")
        {
            Assert.DoesNotContain(conditions, test => test.Contains("Rational.ParseExact", StringComparison.Ordinal));
            Assert.Equal(
                [
                    $"@__trulic_match_subject0 > {literal}L",
                    $"@__trulic_match_subject1 is global::Test.Compare.Box.Variants.Wide __m && __m.W > {literal}L",
                ],
                conditions);
        }
        else
        {
            var exact = $"> global::Trulic.Runtime.Rational.ParseExact(\"{literal}\")";
            Assert.Equal(
                [
                    $"((global::Trulic.Runtime.Rational)(@__trulic_match_subject0)) {exact}",
                    $"@__trulic_match_subject1 is global::Test.Compare.Box.Variants.Wide __m && ((global::Trulic.Runtime.Rational)(__m.W)) {exact}",
                ],
                conditions);
        }
    }

    // =========================================================================
    // v0.3 — Event emits tuple return codegen (inferred from body)
    // =========================================================================

    [Fact]
    public void EmitsFunction_ReturnsDomainOutcome_AndUnionImplementsIDomainEvent()
    {
        var output = EmitCombined("""
            module Test.Events
            union OrderEvent { ItemAdded(Sku: String) }
            pure AddItem(sku: String): String {
              emit OrderEvent.ItemAdded(sku);
              return sku;
            }
            """);
        Assert.Contains("DomainOutcome<string>", output);
        // The union appears in an `emit` statement, so it must be
        // marked IDomainEvent so hosts can filter the flat intents bag
        // via outcome.Events / Intents.OfType<IDomainEvent>().
        Assert.Contains("public abstract record OrderEvent : global::Trulic.Runtime.IDomainEvent, global::System.IComparable<OrderEvent>", output);
    }

    [Fact]
    public void NonEventUnion_DoesNotImplementIDomainEvent()
    {
        // Unions never referenced from an `emit` statement must remain
        // plain abstract records — IDomainEvent is reserved for the
        // canonical event hierarchy.
        var output = EmitCombined("""
            module Test.U
            union OrderStatus {
              Draft
              Submitted
              Paid
            }
            """);
        Assert.Contains("public abstract record OrderStatus", output);
        Assert.DoesNotContain("OrderStatus : IDomainEvent", output);
    }

    [Fact]
    public void SameShortName_AcrossModules_OnlyEmittingModuleGetsIDomainEvent()
    {
        // Regression for #229: when two modules declare a union with the
        // same short name and only one is referenced from an `emit`
        // statement, only that module's union gets the IDomainEvent
        // marker. Pre-fix the inferrer keyed on short names, so the union
        // in the unrelated module picked up a spurious marker.
        var emitting = TrulicParser.Parse("""
            module App.Orders
            union OrderEvent { ItemAdded(Sku: String) }
            pure AddItem(sku: String): String {
              emit OrderEvent.ItemAdded(sku);
              return sku;
            }
            """);
        var unrelated = TrulicParser.Parse("""
            module App.Inventory
            union OrderEvent { Restocked(Sku: String) }
            """);

        var emittingOutput = string.Join("\n",
            CSharpEmitter.Emit(emitting, allModules: [emitting, unrelated])
                .Select(o => o.SourceText));
        var unrelatedOutput = string.Join("\n",
            CSharpEmitter.Emit(unrelated, allModules: [emitting, unrelated])
                .Select(o => o.SourceText));

        Assert.Contains("public abstract record OrderEvent : global::Trulic.Runtime.IDomainEvent, global::System.IComparable<OrderEvent>", emittingOutput);
        Assert.Contains("public abstract record OrderEvent", unrelatedOutput);
        Assert.DoesNotContain("OrderEvent : IDomainEvent", unrelatedOutput);
    }

    [Fact]
    public void AliasedImport_QualifiedEmit_MarksOnlyTheAliasedModulesUnion()
    {
        // `import Lib.Events as Ev; emit Ev.OrderEvent.OrderSubmitted(...)`
        // The qualifier `Ev` is an alias for `Lib.Events`, so the
        // IDomainEvent marker must land on Lib.Events.OrderEvent — not on
        // a similarly-named union in any other module. Without alias
        // handling the inferrer would either fail to resolve or attach
        // the marker to the wrong owner.
        var emitter = TrulicParser.Parse("""
            module App.Orders
            import Lib.Events as Ev
            pure AddItem(sku: String): String {
              emit Ev.OrderEvent.OrderSubmitted(sku);
              return sku;
            }
            """);
        var library = TrulicParser.Parse("""
            module Lib.Events
            union OrderEvent { OrderSubmitted(Sku: String) }
            """);
        var unrelated = TrulicParser.Parse("""
            module App.Inventory
            union OrderEvent { Restocked(Sku: String) }
            """);

        var libraryOutput = string.Join("\n",
            CSharpEmitter.Emit(library, allModules: [emitter, library, unrelated])
                .Select(o => o.SourceText));
        var unrelatedOutput = string.Join("\n",
            CSharpEmitter.Emit(unrelated, allModules: [emitter, library, unrelated])
                .Select(o => o.SourceText));

        Assert.Contains("public abstract record OrderEvent : global::Trulic.Runtime.IDomainEvent, global::System.IComparable<OrderEvent>", libraryOutput);
        Assert.DoesNotContain("OrderEvent : IDomainEvent", unrelatedOutput);
    }

    [Fact]
    public void Trait_EmittedOnceInDeclaringModule_AndQualifiedByImplementers()
    {
        // A trait interface is emitted exactly once — by its declaring module,
        // into that module's namespace. Modules that implement or reference the
        // trait get its qualified declaration identity, so one trait is one CLR
        // type across the whole compilation (#255: the previous per-namespace
        // duplication broke compilation for modules that didn't import the
        // trait's type dependencies, and made cross-module trait polymorphism
        // inexpressible).
        var typesModule = TrulicParser.Parse("""
            module Lib.Types
            type Money: Decimal
            """);
        var traitsModule = TrulicParser.Parse("""
            module Lib.Traits
            import Lib.Types
            trait Billable {
              Total: Money
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Orders
            import Lib.Traits
            import Lib.Types
            shape Invoice : Billable {
              Total: Money
            }
            """);
        var standalone = TrulicParser.Parse("""
            module App.Standalone
            pure Identity(n: Integer): Integer {
              return n;
            }
            """);
        var allModules = new[] { typesModule, traitsModule, consumer, standalone };

        // Only the declaring module emits the interface, with its own imports.
        var declaringTraitFile = CSharpEmitter.Emit(traitsModule, allModules)
            .Single(o => o.HintName == "IBillable.g.cs").SourceText;
        Assert.Contains("namespace Lib.Traits;", declaringTraitFile);
        Assert.DoesNotContain("using Lib.Types;", declaringTraitFile);

        // No other module emits a copy — including modules that implement the
        // trait and modules that never reference it.
        Assert.DoesNotContain(CSharpEmitter.Emit(typesModule, allModules), o => o.HintName == "IBillable.g.cs");
        Assert.DoesNotContain(CSharpEmitter.Emit(consumer, allModules), o => o.HintName == "IBillable.g.cs");
        Assert.DoesNotContain(CSharpEmitter.Emit(standalone, allModules), o => o.HintName == "IBillable.g.cs");

        // The implementing module references the single interface and carries
        // the using that resolves it.
        var invoiceFile = CSharpEmitter.Emit(consumer, allModules)
            .Single(o => o.HintName == "Invoice.g.cs").SourceText;
        Assert.Contains(": global::Lib.Traits.IBillable", invoiceFile);
        Assert.DoesNotContain("using Lib.Traits;", invoiceFile);
    }

    [Fact]
    public void FunctionCheckClause_WithUfcsCall_LowersToStaticInvocation()
    {
        // A UFCS call inside a function-level check clause lowers to the
        // static call, as one in the body does; raw member-access syntax
        // would not resolve against the generated static methods.
        var output = EmitCombined("""
            module Test.Checks

            error E { Bad }

            shape Box { Value: Integer }

            pure IsPositive(b: Box): Boolean { return b.Value > 0; }

            pure Process(box: Box): Integer
              rejects E
              check box.IsPositive()
                rejects E.Bad
            {
              return box.Value;
            }
            """);

        Assert.Contains("IsPositive(box)", output);
        Assert.DoesNotContain("box.IsPositive()", output);
    }

    // -----------------------------------------------------------------
    // Cross-module references (#255)
    // -----------------------------------------------------------------

    [Fact]
    public void CrossModuleFunctionCall_QualifiesWithImportedFunctionsClass()
    {
        // A call to a function imported from another module must be qualified
        // with that module's `<Module>Functions` class. Both the bare form
        // and the alias-qualified form lower to the same qualified call;
        // without this the emitted name does not exist in the namespace.
        var shared = TrulicParser.Parse("""
            module Lib.Shared

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer {
              if (value < min) { return min; }
              return value;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.Shared as Shared { Clamp }

            pure Bare(raw: Integer): Integer {
              return Clamp(raw, 0, 10);
            }

            pure Qualified(raw: Integer): Integer {
              return Shared.Clamp(raw, 0, 10);
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [shared, consumer]).Select(o => o.SourceText));

        Assert.Contains("global::Lib.Shared.SharedFunctions.Clamp(raw, 0, 10)", output);
        // Neither the unqualified name nor the import alias may survive.
        Assert.DoesNotContain("Shared.Clamp", output);
        Assert.DoesNotContain("return Clamp(", output);
    }

    // -----------------------------------------------------------------------
    // #306: emit-namespace resolution
    // -----------------------------------------------------------------------

    private static Trulic.Compiler.Config.TrulicProjectConfig ConfigWithPrefix(string prefix) => new(
        new Dictionary<string, string>(),
        new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
        NamespacePrefix: prefix);

    [Fact]
    public void Module_WithoutPrefix_EmitsModuleNameNamespace()
    {
        var output = EmitCombined("""
            module Refunds

            shape Refund { Id: String }
            """);

        Assert.Contains("namespace Refunds;", output);
    }

    [Fact]
    public void ConfigNamespacePrefix_EmitsPrefixedNamespace()
    {
        var module = TrulicParser.Parse("""
            module Refunds

            shape Refund { Id: String }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(module, config: ConfigWithPrefix("Acme.Billing.Domain"))
                .Select(o => o.SourceText));

        Assert.Contains("namespace Acme.Billing.Domain.Refunds;", output);
        Assert.DoesNotContain("namespace Refunds;", output);
    }

    [Fact]
    public void ConfigNamespacePrefix_QualifiesFacadeAliasValidation()
    {
        var module = TrulicParser.Parse("""
            module Rules

            type Pick: Integer
              check value >= 0 rejects BadPick

            pure Pick(value: Pick): Integer {
              return value;
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(module, config: ConfigWithPrefix("Acme.Domain"))
                .Select(o => o.SourceText));

        Assert.Contains("global::Acme.Domain.Rules.Pick.Validate(value)", output);
    }

    [Fact]
    public void ImportedModuleWithConfigPrefix_QualifiersUseResolvedNamespace()
    {
        var shared = TrulicParser.Parse("""
            module Lib.Shared

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer {
              return value;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.Shared as Shared { Clamp }

            pure Use(raw: Integer): Integer {
              return Shared.Clamp(raw, 0, 10);
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [shared, consumer], config: ConfigWithPrefix("Acme"))
                .Select(o => o.SourceText));

        // The using directive and the qualified Functions reference must both
        // target the imported module's *resolved* emit namespace (the config
        // prefix folded onto the imported module name).
        Assert.DoesNotContain("using Acme.Lib.Shared;", output);
        Assert.Contains("global::Acme.Lib.Shared.SharedFunctions.Clamp(raw, 0, 10)", output);
        Assert.DoesNotContain("using Lib.Shared;", output);
    }

    [Fact]
    public void ConfigPrefix_AppliesToImportingAndImportedModules()
    {
        var shared = TrulicParser.Parse("""
            module Lib.Shared

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer {
              return value;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.Shared

            pure Use(raw: Integer): Integer {
              return Shared.Clamp(raw, 0, 10);
            }
            """);

        var config = ConfigWithPrefix("Acme");
        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [shared, consumer], config: config)
                .Select(o => o.SourceText));

        Assert.Contains("namespace Acme.App.Consumer;", output);
        Assert.DoesNotContain("using Acme.Lib.Shared;", output);
        Assert.Contains("global::Acme.Lib.Shared.SharedFunctions.Clamp(raw, 0, 10)", output);
    }

    [Fact]
    public void ImportedModuleInSameResolvedNamespace_EmitsNoSelfUsing()
    {
        // Importing a module that co-locates into this module's own emit
        // namespace must not produce a `using` of that namespace — types
        // resolve without it, and a self-using is noise in generated code.
        // A shared config prefix folds both modules into the same namespace.
        var library = TrulicParser.Parse("""
            module Refunds

            shape Receipt {
              Id: String
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Refunds

            import Refunds { Receipt }

            shape Order {
              Id: String
              Proof: Receipt
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [library, consumer], config: ConfigWithPrefix("Acme"))
                .Select(o => o.SourceText));

        // Both modules resolve to namespace Acme.Refunds.
        Assert.Contains("namespace Acme.Refunds;", output);
        Assert.DoesNotContain("using Acme.Refunds;", output);
    }

    [Fact]
    public void ImportedModule_EmitsNoNamespaceUsing()
    {
        // Imported declarations resolve through their qualified owner. No
        // imported module namespace is opened for ambient lookup.
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.Shared

            shape Box { Value: Integer }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer).Select(o => o.SourceText));

        Assert.DoesNotContain("using Lib.Shared;", output);
    }

    [Fact]
    public void CrossModuleFunctionCall_SameNamedImports_ResolveToTheirOwnModule()
    {
        // Two imported modules export a function with the same name. An
        // alias-qualified call must resolve to the class of the module its
        // alias names — a function-name-keyed lookup alone would collide and
        // route both calls to whichever import was processed last.
        var libA = TrulicParser.Parse("""
            module Lib.A

            pure Make(x: Integer): Integer { return x + 1; }
            """);
        var libB = TrulicParser.Parse("""
            module Lib.B

            pure Make(x: Integer): Integer { return x + 2; }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.A as A { Make }
            import Lib.B as B { Make }

            pure FromA(x: Integer): Integer { return A.Make(x); }
            pure FromB(x: Integer): Integer { return B.Make(x); }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [libA, libB, consumer]).Select(o => o.SourceText));

        Assert.Contains("Lib.A.AFunctions.Make(x)", output);
        Assert.Contains("Lib.B.BFunctions.Make(x)", output);
    }

    [Fact]
    public void CrossModuleFunctionCall_DefaultAlias_QualifiesByModuleShortName()
    {
        // An import without an explicit `as` is still addressable by the
        // module's short name (the analyzer's default alias), so a
        // `Shared.Clamp(...)` call must qualify even with no alias declared.
        var shared = TrulicParser.Parse("""
            module Lib.Shared

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer {
              return value;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Consumer

            import Lib.Shared

            pure Use(raw: Integer): Integer {
              return Shared.Clamp(raw, 0, 10);
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(consumer, [shared, consumer]).Select(o => o.SourceText));

        Assert.Contains("Lib.Shared.SharedFunctions.Clamp(raw, 0, 10)", output);
        Assert.DoesNotContain("Shared.Clamp", output);
    }

    [Fact]
    public void CrossModuleExtern_InjectsUnexpectedIntoImportedErrorType()
    {
        // An extern in another module returning Result<_, SharedError> emits
        // SharedError.Unexpected(...) in its wrapper, so the module declaring
        // SharedError must inject the variant when emitted as part of the same
        // set — otherwise the multi-module output fails C# compilation.
        var errors = TrulicParser.Parse("""
            module Lib.Errors

            error SharedError {
              Bad(Reason: String)
            }

            error UntouchedError {
              Nope
            }
            """);
        var ext = TrulicParser.Parse("""
            extern module Lib.Ext impl "Ext.impl.cs"

            import Lib.Errors

            public extern Decode(text: String): Result<Bytes, SharedError>
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(errors, allModules: [errors, ext])
                .Select(o => o.SourceText));

        // SharedError gains the injected variant; an error no extern uses does not.
        Assert.Contains("public static SharedError Unexpected(", output);
        Assert.Contains("public sealed record Unexpected(", output);
        Assert.DoesNotContain("public static UntouchedError Unexpected(", output);

        // Standalone emission (extern not visible) must not inject the variant.
        var standalone = string.Join("\n",
            CSharpEmitter.Emit(errors).Select(o => o.SourceText));
        Assert.DoesNotContain("Unexpected", standalone);
    }

    [Fact]
    public void AnExtern_InjectsUnexpected_IntoNoErrorThatOnlySharesItsName()
    {
        // #1014: Lib.Ext's Result<_, SharedError> resolves to Lib.Errors.SharedError.
        // App declares an error of the same name and imports neither module, so its
        // SharedError must not gain the variant.
        var errors = TrulicParser.Parse("""
            module Lib.Errors

            error SharedError {
              Bad(Reason: String)
            }
            """);
        var ext = TrulicParser.Parse("""
            extern module Lib.Ext impl "Ext.impl.cs"

            import Lib.Errors

            public extern Decode(text: String): Result<Bytes, SharedError>
            """);
        var app = TrulicParser.Parse("""
            module App.Errors

            error SharedError {
              Other
            }
            """);

        var output = string.Join("\n",
            CSharpEmitter.Emit(app, allModules: [errors, ext, app]).Select(o => o.SourceText));

        Assert.DoesNotContain("Unexpected", output);
        Assert.Contains("public static SharedError Unexpected(", string.Join("\n",
            CSharpEmitter.Emit(errors, allModules: [errors, ext, app]).Select(o => o.SourceText)));
    }

    [Fact]
    public void TransitionRejection_InjectsNothingIntoTheRejectedUnion()
    {
        // #744: a block's refusal lives in its own channel. The union a
        // transition rejects is emitted exactly as declared, as is a same-named
        // union in another module.
        var rejecting = TrulicParser.Parse("""
            module Orders.Rejecting

            error OrderError {
              Bad
            }

            union State {
              Open
              Closed
            }

            shape Ticket {
              Status: State
              Amount: Integer

              transitions on Status {
                Close(amount: Integer) {
                  Open => Closed
                    check amount > 0 rejects OrderError.Bad
                }
              }
            }
            """);
        var unrelated = TrulicParser.Parse("""
            module Orders.Unrelated

            error OrderError {
              Bad
            }
            """);
        var both = new[] { rejecting, unrelated };

        var rejectingError = string.Join("\n",
            CSharpEmitter.Emit(rejecting, allModules: both)
                .Where(o => o.HintName == "OrderError.g.cs").Select(o => o.SourceText));
        var unrelatedError = string.Join("\n",
            CSharpEmitter.Emit(unrelated, allModules: both)
                .Where(o => o.HintName == "OrderError.g.cs").Select(o => o.SourceText));

        Assert.Equal(
            rejectingError.Replace("Orders.Rejecting", "Orders.Unrelated", StringComparison.Ordinal),
            unrelatedError);
        Assert.Contains(
            "TransitionRejection<State, OrderError>",
            string.Join("\n", CSharpEmitter.Emit(rejecting, allModules: both).Select(o => o.SourceText)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void EmittedFiles_HaveUniqueHintNames()
    {
        // A read model and its `…Transitions` fold share the shape's name, so
        // their emitted files must still receive distinct hint names —
        // otherwise the source generator's AddSource throws on the duplicate.
        // Re-expressed from a projection and its state shape (#744, D5).
        var results = EmitAll("""
            module Test.Hints

            union MyEvent {
              Created(At: Instant)
            }

            shape Dashboard {
              Count: Integer

              transitions {
                init { Count: 0 }

                MyEvent {
                  Created: _ => unchanged
                }
              }
            }
            """);

        var hintNames = results.Select(o => o.HintName).ToList();
        Assert.Equal(hintNames.Count, hintNames.Distinct().Count());
    }

    [Fact]
    public void LocalFunctionCall_IsNotQualified()
    {
        // A call within the same module resolves inside the module's own
        // `<Module>Functions` class — qualification applies to imports only.
        var output = EmitCombined("""
            module App.Local

            pure Helper(x: Integer): Integer { return x; }

            pure Caller(x: Integer): Integer { return Helper(x); }
            """);

        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<long>(__call, __stage, __line, Helper(x))", output);
        Assert.DoesNotContain("LocalFunctions.Helper", output);
    }

    [Fact]
    public void IntegerTableAndMatchPatterns_EmitDirectLongComparisonsWithoutRationalParseExact()
    {
        var files = EmitAll("""
            module Test.IntegerPatterns

            type Band: Integer check value >= 1 rejects Invalid("band")

            pure TableDirect(band: Integer, code: String): Boolean {
              return table (band, code) {
                (1, _)           => false
                (2, "KEEP")      => true
                (-5, _)          => true
                (-9223372036854775808, _) => true
                (>= 10, _)       => true
                (_, _)           => false
              };
            }

            pure MatchDirect(n: Integer): Integer {
              return match n {
                0   => 10
                -1  => 20
                0xFF => 30
                -0xFF => 40
                >= 100 => 50
                _   => 0
              };
            }

            pure AliasTable(b: Band): Boolean {
              return table (b) {
                (1)    => true
                (>= 2) => false
                (_)    => false
              };
            }
            """);

        var functionsFile = files.Single(f => f.HintName.EndsWith("Functions.g.cs", StringComparison.Ordinal)).SourceText;
        foreach (var file in files)
            Assert.Empty(CSharpSyntaxTree.ParseText(file.SourceText).GetDiagnostics());

        Assert.DoesNotContain("Rational.ParseExact", functionsFile, StringComparison.Ordinal);
        Assert.DoesNotContain("Trulic.Runtime.Rational", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is 1L", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is 2L", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is -5L", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is long.MinValue", functionsFile, StringComparison.Ordinal);
        Assert.Contains(">= 10L", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is 255L", functionsFile, StringComparison.Ordinal);
        Assert.Contains("is -255L", functionsFile, StringComparison.Ordinal);
        Assert.Contains(">= 100L", functionsFile, StringComparison.Ordinal);
    }

    [Fact]
    public void MixedNumericAndFractionalPatterns_KeepExactRationalComparisons()
    {
        var files = EmitAll("""
            module Test.MixedNumericPatterns

            pure MixedTable(band: Integer, rate: Decimal): Boolean {
              return table (band, rate) {
                (1, >= 0.5) => true
                (2, 1)      => true
                (_, _)      => false
              };
            }

            pure DecimalMatch(d: Decimal): Integer {
              return match d {
                > 0.123456789012345678901234567891 => 1
                1 => 2
                _ => 0
              };
            }

            pure RationalMatch(r: Rational): Integer {
              return match r {
                1 / 3 => 1
                >= 0.5 => 2
                1 => 3
                _ => 0
              };
            }
            """);

        var combined = string.Join("\n", files.Select(f => f.SourceText));
        foreach (var file in files)
            Assert.Empty(CSharpSyntaxTree.ParseText(file.SourceText).GetDiagnostics());

        // Integer column compares long directly without Rational.ParseExact("1") / ("2") on band.
        Assert.Contains("@__trulic_match_column0 is 1L && ((global::Trulic.Runtime.Rational)(@__trulic_match_column1)) >= ", combined, StringComparison.Ordinal);
        Assert.Contains("@__trulic_match_column0 is 2L && ((global::Trulic.Runtime.Rational)(@__trulic_match_column1)) == ", combined, StringComparison.Ordinal);
        // Decimal and Rational columns/matches stay exact via Rational.ParseExact / Rational arithmetic.
        Assert.Contains("Rational.ParseExact(\"0.5\")", combined, StringComparison.Ordinal);
        Assert.Contains("Rational.ParseExact(\"0.123456789012345678901234567891\")", combined, StringComparison.Ordinal);
        Assert.Contains("Rational.ParseExact(\"1\")", combined, StringComparison.Ordinal);
    }

    private const string DecoratedGraph = """
        module Decoration.Graph
        union Gate {
          Open
          Ready
          Closed
          transitions {
            init Open
            Go(force: Boolean) {
              Open => Ready
              Ready => Closed
            }
            Reset: Closed => Open
          }
        }
        """;

    private const string DecoratingDesk = """
        module Decoration.Use
        import Decoration.Graph { Gate }
        error Fault { Blocked }
        union Log { Kept }
        shape Desk {
          Gate: Gate
          Active: Boolean
          Count: Integer

          transitions on Gate {
            init { Gate: Gate.Open, Active: true, Count: 0 }
            Go
              check Active rejects Fault.Blocked
              with { Count: Count + 1 }

            Log {
              Kept: _ => with { Count: Count + 1 }
            }

            verify "cross-module decoration" {
              Go(Desk { Gate: Gate.Open, Active: true, Count: 0 }, true) is { Gate: Gate.Ready, Count: 1 }
              Reset(Desk { Gate: Gate.Closed, Active: true, Count: 0 }) is { Gate: Gate.Open, Count: 1 }
              Go(Desk { Gate: Gate.Ready, Active: false, Count: 0 }, false) rejects Fault.Blocked
              [Log.Kept] is { Count: 1 }
            }
          }
        }
        """;

    /// <summary>The access modifier of each transition method of <c>GateTransitions</c> in <paramref name="emitted"/>.</summary>
    private static Dictionary<string, string> GateTransitionAccess(IEnumerable<(string HintName, string SourceText)> emitted) =>
        emitted
            .SelectMany(file => CSharpSyntaxTree.ParseText(file.SourceText).GetRoot().DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Where(type => type.Identifier.Text == "GateTransitions"))
            .SelectMany(type => type.Members.OfType<MethodDeclarationSyntax>())
            .ToDictionary(
                method => method.Identifier.Text,
                method => method.Modifiers.First(modifier => modifier.Text is "public" or "internal").Text);

    /// <summary>The standalone emitter writes the module it is given as written: another module's decoration does not
    /// make the union's transitions internal, so a consumer of that module alone still calls them.</summary>
    [Fact]
    public void StandaloneEmission_KeepsADecoratedUnionsTransitionsPublic()
    {
        var graph = TrulicParser.Parse(DecoratedGraph);
        var use = TrulicParser.Parse(DecoratingDesk);

        var access = GateTransitionAccess(CSharpEmitter.Emit(graph, [graph, use]));

        Assert.Equal("public", access["Go"]);
        Assert.Equal("public", access["Reset"]);
    }

    /// <summary>Project emission folds the decoration in: the transitions of the decorated union's block are internal,
    /// so the decorating record owns the public entries.</summary>
    [Fact]
    public void ProjectEmission_MakesADecoratedUnionsTransitionsInternal()
    {
        var modules = new[] { TrulicParser.Parse(DecoratedGraph), TrulicParser.Parse(DecoratingDesk) };

        var access = GateTransitionAccess(CodeGenPipeline.EmitProject(modules, ["Graph.trulic", "Use.trulic"], config: null));

        Assert.Equal("internal", access["Go"]);
        Assert.Equal("internal", access["Reset"]);
    }
}
