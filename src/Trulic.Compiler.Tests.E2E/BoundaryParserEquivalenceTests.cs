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
/// (#269 contract, #270 codegen). Emits a representative fixture module,
/// compiles and loads it, then invokes the generated <c>Parse</c> /
/// <c>ParseDraft</c> via reflection and asserts the <see cref="ParseError"/>
/// set — codes, paths, deterministic order, draft semantics, and <c>@PII</c>
/// redaction — matches a hand-written reference parser conforming to the same
/// contract, exactly as an adopter would write it.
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

        shape Order {
          @PII
          Email: Email
          Items: List<LineItem>
          Tags: Map<String, String>
          Note: Option<String>
          Subtotal: Decimal
          Total: Decimal
          Pay: Payment
          check Subtotal >= 0.0 rejects NegativeSubtotal because "Subtotal cannot be negative"
          check Total >= Subtotal rejects InvalidTotal because "Total cannot be less than subtotal"
        }
        """;

    private static readonly Assembly Compiled = CompileFixture();

    // -------------------------------------------------------------------------
    // Reflection invocation of the generated parsers
    // -------------------------------------------------------------------------

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors) Parse(
        string typeName, IReadOnlyDictionary<string, object?> input, bool draft = false)
    {
        var parserType = Compiled.GetType($"Test.Boundary.{typeName}Parser")
            ?? throw new InvalidOperationException($"{typeName}Parser not emitted");
        var method = parserType.GetMethod(draft ? "ParseDraft" : "Parse", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}Parser.{(draft ? "ParseDraft" : "Parse")} not found");
        var result = method.Invoke(null, new object?[] { input })!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errorsObj = result.GetType().GetProperty("Errors")!.GetValue(result)!;
        var errors = ((IEnumerable)errorsObj).Cast<ParseError>().ToList();
        return (isSuccess, errors);
    }

    private static Dictionary<string, object?> ValidOrder() => new()
    {
        ["Email"] = "a@b.com",
        ["Items"] = new List<object?> { Item("SKU-1", 2) },
        ["Tags"] = new Dictionary<string, object?> { ["region"] = "eu" },
        ["Subtotal"] = 10m,
        ["Total"] = 12m,
        ["Pay"] = new Dictionary<string, object?> { ["Cash"] = null },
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
        Assert.True(ok);
        Assert.Empty(errors);
    }

    [Fact]
    public void MissingRequiredFields_ReportedInDeclarationOrder()
    {
        var (ok, errors) = Parse("Order", new Dictionary<string, object?>());
        Assert.False(ok);
        // Email, Items, Tags, Note(optional → skipped), Subtotal, Total, Pay.
        Assert.Equal(
            new[] { "Email", "Items", "Tags", "Subtotal", "Total", "Pay" },
            errors.Select(e => e.Path).ToArray());
        Assert.All(errors, e => Assert.Equal("MissingRequired", e.Code));
    }

    [Fact]
    public void TypedAliasFailure_UsesInvalidTypeNameCode()
    {
        var input = ValidOrder();
        input["Email"] = "no-at-sign";
        var (_, errors) = Parse("Order", input);
        var emailErr = Assert.Single(errors, e => e.Path == "Email");
        Assert.Equal("InvalidEmail", emailErr.Code);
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
    public void UnknownUnionTag_ReportsAvailableTags()
    {
        var input = ValidOrder();
        input["Pay"] = new Dictionary<string, object?> { ["Cheque"] = null };
        var (_, errors) = Parse("Order", input);
        var payErr = Assert.Single(errors, e => e.Path == "Pay");
        Assert.Equal("UnknownUnionTag", payErr.Code);
        Assert.NotNull(payErr.Meta);
        Assert.Equal("Cash, Card", payErr.Meta!["availableTags"]);
    }

    [Fact]
    public void UnionVariantPayload_PathCarriesVariantName()
    {
        var input = ValidOrder();
        input["Pay"] = new Dictionary<string, object?> { ["Card"] = new Dictionary<string, object?>() };
        var (_, errors) = Parse("Order", input);
        var numErr = Assert.Single(errors, e => e.Path == "Pay.Card.Number");
        Assert.Equal("MissingRequired", numErr.Code);
    }

    [Fact]
    public void SingleFieldShapeCheck_IsFieldAnchored()
    {
        var input = ValidOrder();
        input["Subtotal"] = -1m;
        input["Total"] = -1m; // keep Total >= Subtotal so only the single-field check fires
        var (_, errors) = Parse("Order", input);
        var subErr = Assert.Single(errors, e => e.Path == "Subtotal");
        Assert.Equal("Custom:NegativeSubtotal", subErr.Code);
    }

    [Fact]
    public void CrossFieldCheck_IsRootAnchored_AndDeferred()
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
    public void CrossFieldCheck_SkippedWhenPerFieldFails()
    {
        var input = ValidOrder();
        input["Total"] = "not-a-number"; // per-field failure on Total
        input["Subtotal"] = 100m;        // would also trip the cross-field check
        var (_, errors) = Parse("Order", input);
        Assert.Contains(errors, e => e.Path == "Total" && e.Code == "InvalidFormat");
        Assert.DoesNotContain(errors, e => e.Path == "" && e.Code == "Custom:InvalidTotal");
    }

    [Fact]
    public void DraftMode_SkipsMissingRequiredAndCrossField()
    {
        var input = new Dictionary<string, object?> { ["Email"] = "bad" };
        var (ok, errors) = Parse("Order", input, draft: true);
        Assert.False(ok);
        // Only the present, invalid Email is reported; everything absent is silent.
        var only = Assert.Single(errors);
        Assert.Equal("Email", only.Path);
        Assert.Equal("InvalidEmail", only.Code);
    }

    [Fact]
    public void PiiField_FormatFailure_RedactsValue()
    {
        var input = ValidOrder();
        input["Email"] = 12345; // wrong runtime type → InvalidFormat on a @PII field
        var (_, errors) = Parse("Order", input);
        var emailErr = Assert.Single(errors, e => e.Path == "Email");
        Assert.Equal("InvalidFormat", emailErr.Code);
        // The offending value must never leak in Message or Meta for a PII field.
        Assert.Null(emailErr.Meta);
        Assert.Null(emailErr.Message);
    }

    [Fact]
    public void NonPiiField_FormatFailure_CarriesActualInMeta()
    {
        var input = ValidOrder();
        input["Subtotal"] = "NaN"; // wrong type on a non-PII field
        var (_, errors) = Parse("Order", input);
        var subErr = Assert.Single(errors, e => e.Path == "Subtotal");
        Assert.Equal("InvalidFormat", subErr.Code);
        Assert.NotNull(subErr.Meta);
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
                "Generated parser diverged from the reference for input:\n" +
                $"  generated: [{string.Join(", ", generated)}]\n" +
                $"  reference: [{string.Join(", ", reference)}]");
        }
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Corpus()
    {
        yield return ValidOrder();
        yield return new Dictionary<string, object?>();                       // all missing
        yield return Mutate(o => o["Email"] = "bad");                          // alias check
        yield return Mutate(o => o["Email"] = 7);                             // PII format
        yield return Mutate(o => o["Items"] = new List<object?> { Item("X", 0) }); // list elem
        yield return Mutate(o => o["Subtotal"] = "x");                         // non-PII format
        yield return Mutate(o => { o["Subtotal"] = 50m; o["Total"] = 10m; }); // cross-field
        yield return Mutate(o => o["Pay"] = new Dictionary<string, object?> { ["Nope"] = null }); // bad tag
    }

    private static Dictionary<string, object?> Mutate(Action<Dictionary<string, object?>> change)
    {
        var o = ValidOrder();
        change(o);
        return o;
    }

    /// <summary>
    /// The wrapper an adopter writes by hand to conform to the #269 contract,
    /// used as the equivalence oracle. Mirrors the generated accumulation order
    /// exactly: per-field in declaration order, single-field check, then the
    /// deferred cross-field check; PII value redaction on Email.
    /// </summary>
    private static List<ParseError> ReferenceParseOrder(IReadOnlyDictionary<string, object?> input)
    {
        var errors = new List<ParseError>();

        // Email (@PII, typed alias).
        if (!input.TryGetValue("Email", out var rawEmail) || rawEmail is null)
            errors.Add(new ParseError("Email", "MissingRequired"));
        else if (rawEmail is not string es)
            errors.Add(new ParseError("Email", "InvalidFormat")); // PII: redacted
        else if (!es.Contains('@'))
            errors.Add(new ParseError("Email", "InvalidEmail", "Invalid email format"));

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

        // Note: Option<String> — absent is fine.
        if (input.TryGetValue("Note", out var note) && note is not null && note is not string)
            errors.Add(new ParseError("Note", "InvalidFormat", null, Actual(note)));

        // Subtotal, Total: Decimal.
        var subPresent = input.TryGetValue("Subtotal", out var rawSub) && rawSub is not null;
        decimal sub = 0m; var subOk = false;
        if (!subPresent) errors.Add(new ParseError("Subtotal", "MissingRequired"));
        else if (!TryDec(rawSub, out sub)) errors.Add(new ParseError("Subtotal", "InvalidFormat", null, Actual(rawSub)));
        else subOk = true;
        // Single-field check on Subtotal.
        if (subOk && !(sub >= 0.0m)) errors.Add(new ParseError("Subtotal", "Custom:NegativeSubtotal", "Subtotal cannot be negative"));

        var totPresent = input.TryGetValue("Total", out var rawTot) && rawTot is not null;
        decimal tot = 0m;
        if (!totPresent) errors.Add(new ParseError("Total", "MissingRequired"));
        else if (!TryDec(rawTot, out tot)) errors.Add(new ParseError("Total", "InvalidFormat", null, Actual(rawTot)));

        // Pay: Payment union.
        if (!input.TryGetValue("Pay", out var rawPay) || rawPay is null)
            errors.Add(new ParseError("Pay", "MissingRequired"));
        else if (rawPay is not IReadOnlyDictionary<string, object?> pm || pm.Count != 1)
            errors.Add(new ParseError("Pay", "InvalidFormat"));
        else
        {
            var tag = pm.Keys.First();
            if (tag == "Cash") { /* nullary ok */ }
            else if (tag == "Card")
            {
                var payload = pm["Card"] as IReadOnlyDictionary<string, object?> ?? Empty;
                if (!payload.TryGetValue("Number", out var num) || num is null)
                    errors.Add(new ParseError("Pay.Card.Number", "MissingRequired"));
                else if (num is not string) errors.Add(new ParseError("Pay.Card.Number", "InvalidFormat", null, Actual(num)));
            }
            else
                errors.Add(new ParseError("Pay", "UnknownUnionTag", null,
                    new Dictionary<string, string> { ["availableTags"] = "Cash, Card" }));
        }

        // Cross-field check: deferred until every per-field check passed.
        if (errors.Count == 0 && !(tot >= sub))
            errors.Add(new ParseError("", "Custom:InvalidTotal", "Total cannot be less than subtotal"));

        return errors;
    }

    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new Dictionary<string, object?>();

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
