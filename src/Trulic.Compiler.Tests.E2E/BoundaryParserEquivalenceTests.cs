using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Behavioural and equivalence harness for the generated accumulating parsers
/// (#269 contract, #270 codegen). Emits a representative fixture, compiles and
/// loads it, then invokes the generated static <c>Type.Parse</c> /
/// <c>Type.ParseDraft</c> via reflection and asserts the <see cref="ParseError"/>
/// set — codes (incl. the hybrid name-then-infer mapping), dot/indexer paths,
/// the internally-tagged (<c>$type</c>) union encoding, referenced-field-gated
/// cross-field deferral, draft semantics, and <c>@PII</c> subtree redaction —
/// matches a hand-written reference parser conforming to the same contract.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Equivalence/oracle harness: the hand-written reference parser and its " +
    "type-mismatch branches are the test oracle, not product code. The contract " +
    "is asserted by executing the generated parsers; the harness's own branch " +
    "coverage is not meaningful, mirroring RoslynCompilationAssert.")]
public sealed class BoundaryParserEquivalenceTests
{
    private const string Fixture = """
        module Test.Boundary

        tag PII propagates

        type Email: String
          check value.contains("@") rejects InvalidEmail("Invalid email format")

        type Quantity: Integer
          check value > 0 rejects InvalidQuantity("Quantity must be positive")

        union Payment {
          Cash
          Card(Number: String)
        }

        shape LineItem {
          Sku: String
          Quantity: Quantity
        }

        shape Contact {
          Phone: String
          Note: String
        }

        shape Order {
          @PII
          Email: Email
          @PII
          Contact: Contact
          Items: List<LineItem>
          Tags: Map<String, String>
          Memo: Option<String>
          Subtotal: Decimal
          Total: Decimal
          Pay: Payment
          check Subtotal >= 0.0 rejects NegativeSubtotal because "Subtotal cannot be negative"
          check Total >= Subtotal rejects InvalidTotal because "Total cannot be less than subtotal"
        }
        """;

    private static readonly Assembly Compiled = CompileFixture();

    // -------------------------------------------------------------------------
    // Reflection invocation of the generated parsers (now static on the type)
    // -------------------------------------------------------------------------

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors) Parse(
        string typeName, IReadOnlyDictionary<string, object?> input, bool draft = false)
    {
        var type = Compiled.GetType($"Test.Boundary.{typeName}")
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        var method = type.GetMethod(draft ? "ParseDraft" : "Parse", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}.{(draft ? "ParseDraft" : "Parse")} not found");
        var result = method.Invoke(null, new object?[] { input })!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errorsObj = result.GetType().GetProperty("Errors")!.GetValue(result)!;
        var errors = ((IEnumerable)errorsObj).Cast<ParseError>().ToList();
        return (isSuccess, errors);
    }

    private static Dictionary<string, object?> ValidOrder() => new()
    {
        ["Email"] = "a@b.com",
        ["Contact"] = new Dictionary<string, object?> { ["Phone"] = "555", ["Note"] = "vip" },
        ["Items"] = new List<object?> { Item("SKU-1", 2) },
        ["Tags"] = new Dictionary<string, object?> { ["region"] = "eu" },
        ["Subtotal"] = 10m,
        ["Total"] = 12m,
        ["Pay"] = new Dictionary<string, object?> { ["$type"] = "Cash" },
    };

    private static Dictionary<string, object?> Item(object? sku, object? qty) =>
        new() { ["Sku"] = sku, ["Quantity"] = qty };

    // -------------------------------------------------------------------------
    // Behaviour
    // -------------------------------------------------------------------------

    [Fact]
    public void ValidInput_ParsesSuccessfully()
    {
        var (ok, errors) = Parse("Order", ValidOrder());
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void MissingRequiredFields_ReportedInDeclarationOrder()
    {
        var (_, errors) = Parse("Order", new Dictionary<string, object?>());
        Assert.Equal(
            new[] { "Email", "Contact", "Items", "Tags", "Subtotal", "Total", "Pay" },
            errors.Select(e => e.Path).ToArray());
        Assert.All(errors, e => Assert.Equal("MissingRequired", e.Code));
    }

    [Fact]
    public void TypedAliasFailure_UsesInvalidTypeNameCode_AndRedactsPii()
    {
        var input = ValidOrder();
        input["Email"] = "no-at-sign";
        var (_, errors) = Parse("Order", input);
        var emailErr = Assert.Single(errors, e => e.Path == "Email");
        Assert.Equal("InvalidEmail", emailErr.Code);
        // @PII: the alias's "Invalid email format" message is stripped.
        Assert.Null(emailErr.Message);
    }

    [Fact]
    public void NestedListElement_FailureIsIndexAnchored()
    {
        var input = ValidOrder();
        input["Items"] = new List<object?> { Item("OK", 2), Item("BAD", 0) };
        var (_, errors) = Parse("Order", input);
        var qtyErr = Assert.Single(errors, e => e.Path == "Items[1].Quantity");
        Assert.Equal("InvalidQuantity", qtyErr.Code);
    }

    [Fact]
    public void UnknownUnionTag_FromMissingDiscriminator_ReportsAvailableTags()
    {
        var input = ValidOrder();
        input["Pay"] = new Dictionary<string, object?> { ["$type"] = "Cheque" };
        var (_, errors) = Parse("Order", input);
        var payErr = Assert.Single(errors, e => e.Path == "Pay");
        Assert.Equal("UnknownUnionTag", payErr.Code);
        Assert.Equal("Cash, Card", payErr.Meta!["availableTags"]);
    }

    [Fact]
    public void AbsentDiscriminator_IsUnknownUnionTagAtRoot()
    {
        var input = ValidOrder();
        input["Pay"] = new Dictionary<string, object?> { ["Number"] = "x" }; // no $type
        var (_, errors) = Parse("Order", input);
        Assert.Contains(errors, e => e.Path == "Pay" && e.Code == "UnknownUnionTag");
    }

    [Fact]
    public void UnionVariantPayload_PathCarriesVariantName()
    {
        var input = ValidOrder();
        input["Pay"] = new Dictionary<string, object?> { ["$type"] = "Card" }; // Number missing
        var (_, errors) = Parse("Order", input);
        var numErr = Assert.Single(errors, e => e.Path == "Pay.Card.Number");
        Assert.Equal("MissingRequired", numErr.Code);
    }

    [Fact]
    public void SingleFieldRangeCheck_IsRescuedToOutOfRange()
    {
        var input = ValidOrder();
        input["Subtotal"] = -1m;
        input["Total"] = -1m; // keep Total >= Subtotal so only the single-field check fires
        var (_, errors) = Parse("Order", input);
        var subErr = Assert.Single(errors, e => e.Path == "Subtotal");
        // `rejects NegativeSubtotal` would be Custom:, but the range predicate
        // rescues it to the standard OutOfRange.
        Assert.Equal("OutOfRange", subErr.Code);
        Assert.Equal("Subtotal cannot be negative", subErr.Message);
    }

    [Fact]
    public void CrossFieldCheck_IsRootAnchored_AndCustomCoded()
    {
        var input = ValidOrder();
        input["Subtotal"] = 100m;
        input["Total"] = 10m;
        var (_, errors) = Parse("Order", input);
        var rootErr = Assert.Single(errors, e => e.Path == "");
        Assert.Equal("Custom:InvalidTotal", rootErr.Code);
        Assert.Equal("Total cannot be less than subtotal", rootErr.Message);
    }

    [Fact]
    public void CrossFieldCheck_FiresEvenWhenUnrelatedFieldFails()
    {
        // The referenced-field gate: Email failing must NOT suppress a Total/
        // Subtotal violation, because the cross-field check references neither.
        var input = ValidOrder();
        input["Email"] = "bad";   // unrelated per-field failure
        input["Subtotal"] = 100m;
        input["Total"] = 10m;
        var (_, errors) = Parse("Order", input);
        Assert.Contains(errors, e => e.Path == "Email" && e.Code == "InvalidEmail");
        Assert.Contains(errors, e => e.Path == "" && e.Code == "Custom:InvalidTotal");
    }

    [Fact]
    public void CrossFieldCheck_SkippedWhenReferencedFieldFails()
    {
        var input = ValidOrder();
        input["Total"] = "not-a-number"; // referenced field fails
        input["Subtotal"] = 100m;
        var (_, errors) = Parse("Order", input);
        Assert.Contains(errors, e => e.Path == "Total" && e.Code == "InvalidFormat");
        Assert.DoesNotContain(errors, e => e.Path == "" && e.Code == "Custom:InvalidTotal");
    }

    [Fact]
    public void DraftMode_SkipsMissingRequiredAndCrossField()
    {
        var input = new Dictionary<string, object?> { ["Email"] = "bad" };
        var (_, errors) = Parse("Order", input, draft: true);
        var only = Assert.Single(errors);
        Assert.Equal("Email", only.Path);
        Assert.Equal("InvalidEmail", only.Code);
    }

    [Fact]
    public void PiiScalar_FormatFailure_RedactsValue()
    {
        var input = ValidOrder();
        input["Email"] = 12345; // wrong type on a @PII field
        var (_, errors) = Parse("Order", input);
        var emailErr = Assert.Single(errors, e => e.Path == "Email");
        Assert.Equal("InvalidFormat", emailErr.Code);
        Assert.Null(emailErr.Meta);
        Assert.Null(emailErr.Message);
    }

    [Fact]
    public void PiiNestedShape_FormatFailure_RedactsThroughSubtree()
    {
        var input = ValidOrder();
        // Contact is @PII; a bad value inside it must be redacted even though the
        // shared Contact parser is PII-agnostic.
        input["Contact"] = new Dictionary<string, object?> { ["Phone"] = 5559999, ["Note"] = "n" };
        var (_, errors) = Parse("Order", input);
        var phoneErr = Assert.Single(errors, e => e.Path == "Contact.Phone");
        Assert.Equal("InvalidFormat", phoneErr.Code);
        Assert.Null(phoneErr.Meta); // the phone number never leaks
    }

    [Fact]
    public void NonPiiField_FormatFailure_CarriesActualInMeta()
    {
        var input = ValidOrder();
        input["Subtotal"] = "NaN";
        var (_, errors) = Parse("Order", input);
        var subErr = Assert.Single(errors, e => e.Path == "Subtotal");
        Assert.Equal("InvalidFormat", subErr.Code);
        Assert.Equal("NaN", subErr.Meta!["actual"]);
    }

    // -------------------------------------------------------------------------
    // Equivalence against a hand-written reference parser
    // -------------------------------------------------------------------------

    [Fact]
    public void GeneratedParser_MatchesHandwrittenReference_AcrossCorpus()
    {
        foreach (var input in Corpus())
        {
            var (_, generated) = Parse("Order", input);
            var reference = ReferenceParseOrder(input);
            Assert.True(
                generated.SequenceEqual(reference),
                "Generated parser diverged from the reference:\n" +
                $"  generated: [{string.Join(", ", generated)}]\n" +
                $"  reference: [{string.Join(", ", reference)}]");
        }
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Corpus()
    {
        yield return ValidOrder();
        yield return new Dictionary<string, object?>();
        yield return Mutate(o => o["Email"] = "bad");
        yield return Mutate(o => o["Email"] = 7);
        yield return Mutate(o => o["Contact"] = new Dictionary<string, object?> { ["Phone"] = 9, ["Note"] = "n" });
        yield return Mutate(o => o["Items"] = new List<object?> { Item("X", 0) });
        yield return Mutate(o => o["Subtotal"] = "x");
        yield return Mutate(o => { o["Subtotal"] = 50m; o["Total"] = 10m; });
        yield return Mutate(o => { o["Email"] = "bad"; o["Subtotal"] = 50m; o["Total"] = 10m; });
        yield return Mutate(o => { o["Subtotal"] = -1m; o["Total"] = -1m; });
        yield return Mutate(o => o["Pay"] = new Dictionary<string, object?> { ["$type"] = "Nope" });
    }

    private static Dictionary<string, object?> Mutate(Action<Dictionary<string, object?>> change)
    {
        var o = ValidOrder();
        change(o);
        return o;
    }

    /// <summary>The wrapper an adopter writes by hand, used as the equivalence oracle.</summary>
    private static List<ParseError> ReferenceParseOrder(IReadOnlyDictionary<string, object?> input)
    {
        var errors = new List<ParseError>();

        // Email (@PII typed alias) — all errors redacted (no Message/Meta).
        if (!input.TryGetValue("Email", out var rawEmail) || rawEmail is null)
            errors.Add(new ParseError("Email", "MissingRequired"));
        else if (rawEmail is not string es)
            errors.Add(new ParseError("Email", "InvalidFormat"));
        else if (!es.Contains('@'))
            errors.Add(new ParseError("Email", "InvalidEmail")); // message redacted

        // Contact (@PII nested shape) — subtree redacted.
        if (!input.TryGetValue("Contact", out var rawContact) || rawContact is null)
            errors.Add(new ParseError("Contact", "MissingRequired"));
        else if (rawContact is not IReadOnlyDictionary<string, object?> cm)
            errors.Add(new ParseError("Contact", "InvalidFormat"));
        else
        {
            if (!cm.TryGetValue("Phone", out var ph) || ph is null) errors.Add(new ParseError("Contact.Phone", "MissingRequired"));
            else if (ph is not string) errors.Add(new ParseError("Contact.Phone", "InvalidFormat")); // redacted: no Meta
            if (!cm.TryGetValue("Note", out var nt) || nt is null) errors.Add(new ParseError("Contact.Note", "MissingRequired"));
            else if (nt is not string) errors.Add(new ParseError("Contact.Note", "InvalidFormat"));
        }

        // Items: List<LineItem>.
        if (!input.TryGetValue("Items", out var rawItems) || rawItems is null)
            errors.Add(new ParseError("Items", "MissingRequired"));
        else if (rawItems is not IEnumerable items || rawItems is string)
            errors.Add(new ParseError("Items", "InvalidFormat"));
        else
        {
            var i = 0;
            foreach (var raw in items.Cast<object?>())
            {
                var ip = $"Items[{i}]";
                if (raw is null) errors.Add(new ParseError(ip, "MissingRequired"));
                else if (raw is not IReadOnlyDictionary<string, object?> im) errors.Add(new ParseError(ip, "InvalidFormat"));
                else
                {
                    if (!im.TryGetValue("Sku", out var sku) || sku is null) errors.Add(new ParseError($"{ip}.Sku", "MissingRequired"));
                    else if (sku is not string) errors.Add(new ParseError($"{ip}.Sku", "InvalidFormat", null, Actual(sku)));
                    if (!im.TryGetValue("Quantity", out var q) || q is null) errors.Add(new ParseError($"{ip}.Quantity", "MissingRequired"));
                    else if (!TryInt(q, out var qi)) errors.Add(new ParseError($"{ip}.Quantity", "InvalidFormat", null, Actual(q)));
                    else if (!(qi > 0)) errors.Add(new ParseError($"{ip}.Quantity", "InvalidQuantity", "Quantity must be positive"));
                }
                i++;
            }
        }

        // Tags: Map<String, String>.
        if (!input.TryGetValue("Tags", out var rawTags) || rawTags is null)
            errors.Add(new ParseError("Tags", "MissingRequired"));
        else if (rawTags is not IReadOnlyDictionary<string, object?> tm) errors.Add(new ParseError("Tags", "InvalidFormat"));
        else
            foreach (var k in tm.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var v = tm[k];
                if (v is null) errors.Add(new ParseError($"Tags[\"{k}\"]", "MissingRequired"));
                else if (v is not string) errors.Add(new ParseError($"Tags[\"{k}\"]", "InvalidFormat", null, Actual(v)));
            }

        // Memo: Option<String>.
        if (input.TryGetValue("Memo", out var memo) && memo is not null && memo is not string)
            errors.Add(new ParseError("Memo", "InvalidFormat", null, Actual(memo)));

        // Subtotal, Total: Decimal.
        var subPresent = input.TryGetValue("Subtotal", out var rawSub) && rawSub is not null;
        decimal sub = 0m; var subOk = false;
        if (!subPresent) errors.Add(new ParseError("Subtotal", "MissingRequired"));
        else if (!TryDec(rawSub, out sub)) errors.Add(new ParseError("Subtotal", "InvalidFormat", null, Actual(rawSub)));
        else subOk = true;
        // Single-field range check rescued to OutOfRange.
        if (subOk && !(sub >= 0.0m)) errors.Add(new ParseError("Subtotal", "OutOfRange", "Subtotal cannot be negative"));

        var totPresent = input.TryGetValue("Total", out var rawTot) && rawTot is not null;
        decimal tot = 0m; var totOk = false;
        if (!totPresent) errors.Add(new ParseError("Total", "MissingRequired"));
        else if (!TryDec(rawTot, out tot)) errors.Add(new ParseError("Total", "InvalidFormat", null, Actual(rawTot)));
        else totOk = true;

        // Pay: Payment union (internally-tagged $type).
        if (!input.TryGetValue("Pay", out var rawPay) || rawPay is null)
            errors.Add(new ParseError("Pay", "MissingRequired"));
        else if (rawPay is not IReadOnlyDictionary<string, object?> pm)
            errors.Add(new ParseError("Pay", "InvalidFormat"));
        else if (!pm.TryGetValue("$type", out var tagObj) || tagObj is not string tag)
            errors.Add(new ParseError("Pay", "UnknownUnionTag", null, AvailableTags()));
        else if (tag == "Cash") { /* nullary ok */ }
        else if (tag == "Card")
        {
            if (!pm.TryGetValue("Number", out var num) || num is null)
                errors.Add(new ParseError("Pay.Card.Number", "MissingRequired"));
            else if (num is not string) errors.Add(new ParseError("Pay.Card.Number", "InvalidFormat", null, Actual(num)));
        }
        else
            errors.Add(new ParseError("Pay", "UnknownUnionTag", null, AvailableTags()));

        // Cross-field check: gated only on its referenced fields (Subtotal, Total).
        if (subOk && totOk && !(tot >= sub))
            errors.Add(new ParseError("", "Custom:InvalidTotal", "Total cannot be less than subtotal"));

        return errors;
    }

    private static Dictionary<string, string> AvailableTags() => new() { ["availableTags"] = "Cash, Card" };

    private static Dictionary<string, string> Actual(object? raw) =>
        new() { ["actual"] = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? "null" };

    private static bool TryInt(object? raw, out int value)
    {
        if (raw is int i) { value = i; return true; }
        value = 0; return false;
    }

    private static bool TryDec(object? raw, out decimal value)
    {
        switch (raw)
        {
            case decimal d: value = d; return true;
            case int i: value = i; return true;
        }
        value = 0m; return false;
    }

    // -------------------------------------------------------------------------

    private static Assembly CompileFixture()
    {
        var module = TrulicParser.Parse(Fixture);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Boundary_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        if (!result.Success)
            throw new InvalidOperationException(
                "Fixture failed to compile:\n" + string.Join("\n",
                    result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }
}
