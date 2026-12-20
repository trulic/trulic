using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// A function's rule hides what its rows hide (ADR-0017, #1384): every rule
/// form, crossed with each way a value is hidden and with the two controls
/// that show it. The sentinel <c>9137</c> is written only where the hidden
/// value is, so its presence on a page is the leak.
/// </summary>
public partial class DocRuleDisclosureTests
{
    // A revision digest can contain a four-digit test value by chance.
    private static string WithoutDigests(DocSystem system, string output) =>
        output.Replace(system.Revision!.SourceDigest, "", StringComparison.Ordinal)
            .Replace(system.Revision.LogicDigest, "", StringComparison.Ordinal);

    private const string Sentinel = "9137";
    private const string PositiveTest = ""","test":{"parameter":"x","operator":">","literal":"0"}""";
    private const string EqualityTest = ""","test":{"parameter":"x","operator":"==","literal":"9137"}""";

    /// <summary>How the rule's value is protected, or not.</summary>
    public enum Protection
    {
        /// <summary>A parameter that carries <c>@Secret</c>.</summary>
        SecretInput,

        /// <summary>A parameter that carries a declared tag with <c>redacts</c>.</summary>
        CustomInput,

        /// <summary>A return that carries <c>@Secret</c>.</summary>
        SecretReturn,

        /// <summary>A record built with a value at a tagged field, by name.</summary>
        NamedField,

        /// <summary>A variant built with a value at a tagged field, by position.</summary>
        PositionalField,

        /// <summary>A read of a tagged field.</summary>
        FieldRead,

        /// <summary>A call to a function whose return carries <c>@Secret</c>.</summary>
        HiddenCall,

        /// <summary>A name a positional pattern binds at a tagged variant field (C1).</summary>
        PositionalBinding,

        /// <summary>A name a named pattern binds at a tagged shape field, spelled apart from the field (C1).</summary>
        NamedBinding,

        /// <summary>A name bound at a tagged field one destructure deeper (C1).</summary>
        NestedBinding,

        /// <summary>A name bound below a tagged outer field whose own field is untagged (C1).</summary>
        TaggedOuterBinding,

        /// <summary>A literal passed to a callee's <c>@Secret</c> parameter, whose return is ordinary (C2).</summary>
        CallSlot,

        /// <summary>A match subject built with a value at a tagged field (C3).</summary>
        ConstructedSubject,

        /// <summary>A literal passed to a callee's <c>@Secret</c> second parameter (C2).</summary>
        LaterSlot,



        /// <summary>A parameter that carries <c>@PII</c>, which the docs show.</summary>
        PiiInput,

        /// <summary>A parameter without a tag.</summary>
        PlainInput,

        /// <summary>A name bound at an untagged sibling field of a tagged one, which the docs show.</summary>
        SiblingBinding,

        /// <summary>A name bound at a <c>@PII</c> variant field, which the docs show.</summary>
        PiiBinding,

        /// <summary>A literal passed to an untagged parameter, which the docs show.</summary>
        PlainCall,


        /// <summary>A literal passed to a <c>@PII</c> second parameter, which the docs show.</summary>
        PiiLaterSlot,
    }

    /// <summary>The rule forms.</summary>
    public enum Form { Formula, Conditional, Table, Cases, WithLet }

    public static TheoryData<Protection, Form> Cells()
    {
        var data = new TheoryData<Protection, Form>();
        foreach (var protection in Enum.GetValues<Protection>())
            foreach (var form in Enum.GetValues<Form>())
                data.Add(protection, form);
        return data;
    }

    [Fact]
    public void TheGrid_CrossesEveryProtectionWithEveryForm() =>
        Assert.Equal(20 * 5, Cells().Count);

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Shown(string text) => $"{{\"kind\":\"shown\",\"text\":{JsonSerializer.Serialize(text, Relaxed)}}}";

    private static string WithStep(string rule, string name, string value) =>
        rule[..^1] + $",\"steps\":[{{\"name\":\"{name}\",\"value\":{value}}}]}}";

    private const string Hidden = "{\"kind\":\"redacted\"}";

    private static (string Parameters, string Returns) Signature(Protection protection) => protection switch
    {
        Protection.SecretInput => ("x: @Secret Integer", "Integer"),
        Protection.CustomInput => ("x: @Credential Integer", "Integer"),
        Protection.PiiInput => ("x: @PII Integer", "Integer"),
        Protection.PlainInput => ("x: Integer", "Integer"),
        Protection.SecretReturn => ("x: Integer", "@Secret Integer"),
        Protection.NamedField => ("x: Integer", "User"),
        Protection.PositionalField => ("x: Integer", "Payment"),
        Protection.FieldRead => ("u: User, x: Integer", "Integer"),
        Protection.HiddenCall => ("x: Integer", "Integer"),
        Protection.PositionalBinding => ("p: Payment, x: Integer", "Integer"),
        Protection.NamedBinding or Protection.SiblingBinding => ("u: User, x: Integer", "Integer"),
        Protection.NestedBinding => ("w: Wallet, x: Integer", "Integer"),
        Protection.TaggedOuterBinding => ("v: Vault, x: Integer", "Integer"),
        Protection.PiiBinding => ("c: Contact, x: Integer", "Integer"),
        Protection.CallSlot or Protection.PlainCall or Protection.ConstructedSubject
            or Protection.LaterSlot or Protection.PiiLaterSlot => ("x: Integer", "Integer"),
        _ => throw new ArgumentOutOfRangeException(nameof(protection)),
    };

    /// <summary>The subject, the binding pattern, the pattern as a page shows
    /// it, and whether the bound name is hidden, of each binding protection.</summary>
    private static (string Subject, string Pattern, string Shown, bool Hides)? Binding(Protection protection) => protection switch
    {
        Protection.PositionalBinding => ("p", "Payment.Card(m)", "Payment.Card([redacted])", true),
        Protection.NamedBinding => ("u", "User { Pin: m }", "User { Pin: [redacted] }", true),
        Protection.NestedBinding => ("w", "Wallet.Held(Payment.Card(m))", "Wallet.Held(Payment.Card([redacted]))", true),
        Protection.TaggedOuterBinding => ("v", "Vault.Locked(Code.Digits(m))", "Vault.Locked([redacted])", true),
        Protection.SiblingBinding => ("u", "User { N: m }", "User { N: m }", false),
        Protection.PiiBinding => ("c", "Contact.Mail(m)", "Contact.Mail(m)", false),
        _ => null,
    };

    /// <summary>The call of each call protection as written, and as a page shows it.</summary>
    private static (string Written, string Shown)? Call(Protection protection) => protection switch
    {
        Protection.CallSlot => ("Check(9137)", "Check([redacted])"),
        Protection.PlainCall => ("Plain(9137)", "Plain(9137)"),
        Protection.LaterSlot => ("Seal(x, 9137)", "Seal(x, [redacted])"),
        Protection.PiiLaterSlot => ("Mail(x, 9137)", "Mail(x, 9137)"),
        _ => null,
    };

    private static bool IsInput(Protection protection) =>
        protection is Protection.SecretInput or Protection.CustomInput or Protection.PiiInput or Protection.PlainInput;

    /// <summary>The body of the rule and the rule the model must hold,
    /// without the outcomes, which <see cref="Expected"/> adds.</summary>
    private static (string Body, Func<Func<int, string>, string> Rule) Case(Protection protection, Form form)
    {
        var hides = protection is Protection.SecretInput or Protection.CustomInput;
        string Formula(string text) => $"{{\"kind\":\"formula\",\"text\":{text}}}";
        string Conditional(Func<int, string> at, string condition, string then, string @else, string test) =>
            $"{{\"kind\":\"conditional\",\"condition\":{condition},\"then\":{then},\"else\":{@else},\"thenOutcome\":{at(1)},\"elseOutcome\":{at(0)}{test}}}";
        string Row(string cell, string result, string outcome) => $"{{\"cells\":[{cell},{Shown("_")}],\"result\":{result},\"outcome\":{outcome}}}";
        string Table(Func<int, string> at, params (string Cell, string Result)[] rows) =>
            $"{{\"kind\":\"table\",\"columns\":[{Shown("x")},{Shown("x")}],\"rows\":[{string.Join(",", rows.Select((row, i) => Row(row.Cell, row.Result, at(i))))}]}}";
        string Arm(string pattern, string? guard, string result, string outcome) =>
            $"{{\"pattern\":{pattern},{(guard is null ? "" : $"\"guard\":{guard},")}\"result\":{result},\"outcome\":{outcome}}}";
        string Cases(Func<int, string> at, string subject, params (string Pattern, string? Guard, string Result)[] arms) =>
            $"{{\"kind\":\"cases\",\"subject\":{subject},\"arms\":[{string.Join(",", arms.Select((arm, i) => Arm(arm.Pattern, arm.Guard, arm.Result, at(i))))}]}}";
        string Source(string body) => $"{{\"kind\":\"source\",\"body\":{body}}}";

        if (Binding(protection) is var (subject, pattern, written, hidesName))
        {
            var match = $"match {subject} {{\n    {pattern} when m == 9137 => 1\n    _ => 0\n}}";
            string Indented(string text, string by) => text.Replace("\n", "\n" + by);
            return form switch
            {
                Form.Formula => ($"return 1 + {Indented(match, "  ")}", _ => Formula(hidesName ? Hidden : Shown($"1 + ({match})"))),
                Form.Conditional => ($"return x > 0 ? {Indented(match, "  ")} : 2",
                    at => Conditional(at, Shown("x > 0"), hidesName ? Hidden : Shown(match), Shown("2"), PositiveTest)),
                Form.Table => ($"return match (x, x) {{\n    (1, _) => {Indented(match, "    ")}\n    (_, _) => 2\n  }}",
                    at => Table(at, (Shown("1"), hidesName ? Hidden : Shown(match)), (Shown("_"), Shown("2")))),
                Form.Cases => ($"return {Indented(match, "  ")}",
                    at => Cases(at, Shown(subject), (Shown(written), hidesName ? Hidden : Shown("m == 9137"), Shown("1")), (Shown("_"), null, Shown("0")))),
                _ => ($"let r = {Indented(match, "  ")}\n  return r",
                    _ => Source(hidesName ? Hidden : Shown($"{{\n    let r = {Indented(match, "    ")}\n    return r\n}}"))),
            };
        }
        if (Call(protection) is var (call, shown))
            return form switch
            {
                Form.Formula => ($"return {call} + 1", _ => Formula(Shown($"{shown} + 1"))),
                Form.Conditional => ($"return x > 0 ? {call} : 2",
                    at => Conditional(at, Shown("x > 0"), Shown(shown), Shown("2"), PositiveTest)),
                Form.Table => ($"return match (x, x) {{\n    (1, _) => {call}\n    (_, _) => 2\n  }}",
                    at => Table(at, (Shown("1"), Shown(shown)), (Shown("_"), Shown("2")))),
                Form.Cases => ($"return match x {{\n    1 => {call}\n    _ => 2\n  }}",
                    at => Cases(at, Shown("x"), (Shown("1"), null, Shown(shown)), (Shown("_"), null, Shown("2")))),
                _ => ($"let c = {call}\n  return c", _ => WithStep(Formula(Shown("c")), "c", Shown(shown))),
            };
        if (protection == Protection.ConstructedSubject)
            return form switch
            {
                Form.Formula => ("return 1 + match Payment.Card(9137) {\n    _ => 1\n  }",
                    _ => Formula(Shown("1 + (match Payment.Card([redacted]) {\n    _ => 1\n})"))),
                Form.Conditional => ("return x > 0 ? match Payment.Card(9137) {\n    _ => 1\n  } : 2",
                    at => Conditional(at, Shown("x > 0"), Shown("match Payment.Card([redacted]) {\n    _ => 1\n}"), Shown("2"), PositiveTest)),
                Form.Table => ("return match (x, x) {\n    (1, _) => match Payment.Card(9137) {\n      _ => 1\n    }\n    (_, _) => 2\n  }",
                    at => Table(at, (Shown("1"), Shown("match Payment.Card([redacted]) {\n    _ => 1\n}")), (Shown("_"), Shown("2")))),
                Form.Cases => ("return match Payment.Card(9137) {\n    _ => 1\n  }",
                    at => Cases(at, Shown("Payment.Card([redacted])"), (Shown("_"), null, Shown("1")))),
                _ => ("let r = match Payment.Card(9137) {\n    _ => 1\n  }\n  return r",
                    _ => Source(Shown("{\n    let r = match Payment.Card([redacted]) {\n        _ => 1\n    }\n    return r\n}"))),
            };
        if (IsInput(protection))
            return form switch
            {
                Form.Formula => ("return x == 9137", _ => Formula(hides ? Hidden : Shown("x == 9137"))),
                Form.Conditional => ("return x == 9137 ? 1 : 2",
                    at => Conditional(at, hides ? Hidden : Shown("x == 9137"), Shown("1"), Shown("2"), hides ? "" : EqualityTest)),
                Form.Table => ("return match (x, x) {\n    (9137, _) => 1\n    (_, _) => 2\n  }",
                    at => Table(at, (hides ? Hidden : Shown("9137"), Shown("1")), (Shown("_"), Shown("2")))),
                Form.Cases => ("return match x {\n    9137 => 1\n    n when n > 9137 => 2\n    _ => 3\n  }",
                    at => Cases(at, Shown("x"), (hides ? Hidden : Shown("9137"), null, Shown("1")),
                        (hides ? Hidden : Shown("n"), hides ? Hidden : Shown("n > 9137"), Shown("2")), (Shown("_"), null, Shown("3")))),
                _ => ("let y = x\n  if (y == 9137) {\n    return 1\n  }\n  return 2",
                    at => WithStep(Conditional(at, hides ? Hidden : Shown("y == 9137"), Shown("1"), Shown("2"), ""), "y", hides ? Hidden : Shown("x"))),
            };
        return (protection, form) switch
        {
            (Protection.SecretReturn, Form.Formula) => ("return x + 9137", _ => Formula(Hidden)),
            (Protection.SecretReturn, Form.Conditional) => ("return x > 0 ? 9137 : 2",
                at => Conditional(at, Shown("x > 0"), Hidden, Hidden, PositiveTest)),
            (Protection.SecretReturn, Form.Table) => ("return match (x, x) {\n    (1, _) => 9137\n    (_, _) => 2\n  }",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Hidden))),
            (Protection.SecretReturn, Form.Cases) => ("return match x {\n    1 => 9137\n    _ => 2\n  }",
                at => Cases(at, Shown("x"), (Shown("1"), null, Hidden), (Shown("_"), null, Hidden))),
            (Protection.SecretReturn, _) => ("let y = x + 9137\n  return y", _ => WithStep(Formula(Hidden), "y", Hidden)),

            (Protection.NamedField, Form.Formula) => ("return User { Pin: 9137, N: x }", _ => Formula(Shown("User { Pin: [redacted], N: x }"))),
            (Protection.NamedField, Form.Conditional) => ("return x > 0 ? User { Pin: 9137, N: 1 } : User { Pin: 0, N: x }",
                at => Conditional(at, Shown("x > 0"), Shown("User { Pin: [redacted], N: 1 }"), Shown("User { Pin: [redacted], N: x }"), PositiveTest)),
            (Protection.NamedField, Form.Table) => ("return match (x, x) {\n    (1, _) => User { Pin: 9137, N: 1 }\n    (_, _) => User { Pin: 0, N: x }\n  }",
                at => Table(at, (Shown("1"), Shown("User { Pin: [redacted], N: 1 }")), (Shown("_"), Shown("User { Pin: [redacted], N: x }")))),
            (Protection.NamedField, Form.Cases) => ("return match x {\n    1 => User { Pin: 9137, N: 1 }\n    _ => User { Pin: 0, N: x }\n  }",
                at => Cases(at, Shown("x"), (Shown("1"), null, Shown("User { Pin: [redacted], N: 1 }")), (Shown("_"), null, Shown("User { Pin: [redacted], N: x }")))),
            (Protection.NamedField, _) => ("let u = User { Pin: 9137, N: x }\n  return u",
                _ => WithStep(Formula(Shown("u")), "u", Shown("User { Pin: [redacted], N: x }"))),

            (Protection.PositionalField, Form.Formula) => ("return Payment.Card(9137)", _ => Formula(Shown("Payment.Card([redacted])"))),
            (Protection.PositionalField, Form.Conditional) => ("return x > 0 ? Payment.Card(9137) : Payment.Cash",
                at => Conditional(at, Shown("x > 0"), Shown("Payment.Card([redacted])"), Shown("Payment.Cash"), PositiveTest)),
            (Protection.PositionalField, Form.Table) => ("return match (x, x) {\n    (1, _) => Payment.Card(9137)\n    (_, _) => Payment.Cash\n  }",
                at => Table(at, (Shown("1"), Shown("Payment.Card([redacted])")), (Shown("_"), Shown("Payment.Cash")))),
            (Protection.PositionalField, Form.Cases) => ("return match x {\n    1 => Payment.Card(9137)\n    _ => Payment.Cash\n  }",
                at => Cases(at, Shown("x"), (Shown("1"), null, Shown("Payment.Card([redacted])")), (Shown("_"), null, Shown("Payment.Cash")))),
            (Protection.PositionalField, _) => ("let p = Payment.Card(9137)\n  return p",
                _ => WithStep(Formula(Shown("p")), "p", Shown("Payment.Card([redacted])"))),

            (Protection.FieldRead, Form.Formula) => ("return u.Pin + 9137", _ => Formula(Hidden)),
            (Protection.FieldRead, Form.Conditional) => ("return u.Pin == 9137 ? 1 : 2",
                at => Conditional(at, Hidden, Shown("1"), Shown("2"), "")),
            (Protection.FieldRead, Form.Table) => ("return match (x, x) {\n    (1, _) => u.Pin == 9137 ? 1 : 0\n    (_, _) => 2\n  }",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Shown("2")))),
            (Protection.FieldRead, Form.Cases) => ("return match u.Pin {\n    9137 => 1\n    _ => 2\n  }",
                at => Cases(at, Shown("u.Pin"), (Hidden, null, Shown("1")), (Shown("_"), null, Shown("2")))),
            (Protection.FieldRead, _) => ("let k = 9137\n  if (u.Pin == k) {\n    return 1\n  }\n  return 2", at => WithStep(Conditional(at, Hidden, Shown("1"), Shown("2"), ""), "k", Hidden)),

            (Protection.HiddenCall, Form.Formula) => ("return Token(x) == 9137", _ => Formula(Hidden)),
            (Protection.HiddenCall, Form.Conditional) => ("return Token(x) == 9137 ? 1 : 2",
                at => Conditional(at, Hidden, Shown("1"), Shown("2"), "")),
            (Protection.HiddenCall, Form.Table) => ("return match (x, x) {\n    (1, _) => Token(x) == 9137 ? 1 : 0\n    (_, _) => 2\n  }",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Shown("2")))),
            (Protection.HiddenCall, Form.Cases) => ("return match Token(x) {\n    9137 => 1\n    _ => 2\n  }",
                at => Cases(at, Hidden, (Hidden, null, Shown("1")), (Shown("_"), null, Shown("2")))),
            (Protection.HiddenCall, _) => ("let t = Token(x)\n  if (t == 9137) {\n    return 1\n  }\n  return 2", at => WithStep(Conditional(at, Hidden, Shown("1"), Shown("2"), ""), "t", Hidden)),
            _ => throw new ArgumentOutOfRangeException(nameof(protection)),
        };
    }

    private static string Module(Protection protection, Form form)
    {
        var (parameters, returns) = Signature(protection);
        return $$"""
            module Probe.Hide

            tag Secret propagates redacts
            tag Credential propagates redacts
            tag PII propagates

            shape User {
              @Secret
              Pin: Integer
              N: Integer
            }

            union Payment {
              Card(@Secret Number: Integer)
              Cash
            }

            union Wallet {
              Held(Item: Payment)
              Empty
            }

            union Code {
              Digits(Value: Integer)
              Blank
            }

            union Vault {
              Locked(@Secret Inner: Code)
              Open
            }

            union Contact {
              Mail(@PII Address: Integer)
              Phone
            }

            pure Token(n: Integer): @Secret Integer
            {
              return n

              verify "own" { (1) == 1 }
            }

            pure Check(pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (2) == 1 }
            }

            pure Plain(n: Integer): Integer
            {
              return 1

              verify "own" { (1) == 1 }
            }

            pure Seal(n: Integer, pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (n: 1, pin: 2) == 1 }
            }

            pure Mail(n: Integer, address: @PII Integer): Integer
            {
              return 1

              verify "own" { (n: 1, address: 2) == 1 }
            }

            pure Rule({{parameters}}): {{returns}}
            {
              {{Case(protection, form).Body}}

              {{(Call(protection) is var (input, _) ? "verify \"call\" { (x: " + input.Replace("(x,", "(1,", StringComparison.Ordinal) + ") == " + (form == Form.Formula ? "2" : "1") + " }" : "")}}
            }
            """.Replace("\r\n", "\n");
    }

    private static string Expected(Protection protection, Form form, string source)
    {
        var site = form switch
        {
            Form.Conditional => "?",
            Form.Table => "match (x, x)",
            Form.Cases => "match ",
            Form.WithLet when IsInput(protection) || protection is Protection.FieldRead or Protection.HiddenCall => "if (",
            _ => null,
        };
        var at = (Line: 0, Column: 0);
        if (site is not null)
        {
            var index = source.IndexOf("pure Rule", StringComparison.Ordinal);
            index = source.IndexOf(site, index, StringComparison.Ordinal);
            var before = source[..index];
            at = (before.Count(c => c == '\n') + 1, index - (before.LastIndexOf('\n') + 1) + 1);
        }
        var kind = form switch
        {
            Form.Conditional or Form.WithLet => "If",
            Form.Table => "Table",
            _ => "Match",
        };
        return Case(protection, form).Rule(ordinal =>
            $"{{\"owner\":\"Probe.Hide.Rule\",\"line\":{at.Line},\"column\":{at.Column},\"kind\":\"{kind}\",\"ordinal\":{ordinal}}}");
    }

    /// <summary>
    /// A literal passed to a protected parameter hides by the declaration the
    /// call resolves to (C2): through a module qualifier and a selective
    /// import, and with a receiver written first, which fills the first
    /// parameter and moves each written argument one slot over, a nested call
    /// included, in a rule and in a verify row. A local function of the same
    /// name whose parameter is untagged shows its literal.
    /// </summary>
    [Fact]
    public void ACallSlot_HidesItsLiteralByTheDeclarationTheCallNames()
    {
        var lockModule = TrulicParser.Parse("""
            module Probe.Lock

            tag Secret propagates redacts

            pure Check(pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (2) == 1 }
            }

            pure Pin(n: Integer, pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (n: 1, pin: 2) == 1 }
            }
            """);
        var qualified = TrulicParser.Parse("""
            module Probe.Qualified

            import Probe.Lock as Lock

            pure Plain(n: Integer): Integer
            {
              return 1

              verify "own" { (1) == 1 }
            }

            pure Both(x: Integer): Integer
            {
              return Lock.Check(9137) + Plain(9138)

              verify "own" { (1) == 2 }
            }
            """);
        var selective = TrulicParser.Parse("""
            module Probe.Selective

            import Probe.Lock { Check, Pin }

            pure Selected(x: Integer): Integer
            {
              return Check(9139)

              verify "selected" {
                (Check(9141)) == 1
                (Pin(1, 9143)) == 1
                (Pin(1, Check(9144))) == 1
              }
            }

            pure Receiver(x: Integer): Integer
            {
              return Check(9140) + Pin(x, 9145) + Pin(x, 9147 + 1) + Pin(Check(9146), x)

              verify "own" { (1) == 4 }
            }
            """);
        var local = TrulicParser.Parse("""
            module Probe.Local
            pure Check(n: Integer): Integer
            {
              return 1

              verify "own" { (1) == 1 }
            }
            pure Local(x: Integer): Integer
            {
              return Check(9138)

              verify "own" { (1) == 1 }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([lockModule, qualified, selective, local]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([lockModule, qualified, selective, local]).System;
        var json = DocumentationJsonEmitter.Emit(system);
        using var parsed = JsonDocument.Parse(json);
        string Rule(string module, string function) => JsonSerializer.Serialize(parsed.RootElement.GetProperty("modules").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == module).GetProperty("functions").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == function).GetProperty("rule"), Relaxed);

        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("Lock.Check([redacted]) + Plain(9138)")}}}", Rule("Probe.Qualified", "Both"));
        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("Check([redacted])")}}}", Rule("Probe.Selective", "Selected"));
        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("Check([redacted]) + Pin(x, [redacted]) + Pin(x, [redacted]) + Pin(Check([redacted]), [redacted])")}}}",
            Rule("Probe.Selective", "Receiver"));

        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("Check(9138)")}}}", Rule("Probe.Local", "Local"));
        var pages = system.Modules.Select(module => DocumentationMarkdownEmitter.Emit(system, module)).ToList();
        var html = DocumentationHtmlEmitter.Emit(system,
            [.. system.Modules.Select((module, i) => new HtmlDocPage("m-" + module.Name, module.Name, pages[i], module.Name))], "");
        foreach (var page in pages.Append(json).Append(html).Select(text => WithoutDigests(system, text)))
        {
            foreach (var hidden in new[] { "9137", "9139", "9140", "9141", "9142", "9143", "9144", "9145", "9146", "9147" })
                Assert.DoesNotContain(hidden, page, StringComparison.Ordinal);
        }
        Assert.Contains("9138", WithoutDigests(system, json), StringComparison.Ordinal);
        Assert.Contains("9138", WithoutDigests(system, html), StringComparison.Ordinal);
        Assert.Contains("""
            - **selected** _[not run]_
              - `Check([redacted])` == 1
              - `Pin(1, [redacted])` == 1
              - `Pin(1, [redacted])` == 1

            """.Replace("\r\n", "\n"), pages[2], StringComparison.Ordinal);
    }

    /// <summary>The model holds exactly the cells the grid states, and the
    /// hidden value is on no page: not in <c>docs.json</c>, the Markdown
    /// page or the HTML page. A control shows it, so the observable can
    /// fail.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void ARule_HidesExactlyWhatItsRowsHide(Protection protection, Form form)
    {
        var source = Module(protection, form);
        var module = TrulicParser.Parse(source);
        var system = DocSystemBuilder.Build([module]).System;
        var json = DocumentationJsonEmitter.Emit(system);
        using var parsed = JsonDocument.Parse(json);
        var rule = parsed.RootElement.GetProperty("modules")[0].GetProperty("functions").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "Rule").GetProperty("rule");
        Assert.Equal(Expected(protection, form, source), JsonSerializer.Serialize(rule, Relaxed));
        if (Call(protection) is var (_, shown))
        {
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var input = system.Modules[0].Functions.Single(f => f.Name == "Rule").Verifications[0].Assertions[0].Inputs.Single();
            Assert.Equal("x", input.Path);
            Assert.Equal(shown.Replace("(x,", "(1,", StringComparison.Ordinal), Assert.IsType<DocValue.Shown>(input.Value).Text);
        }

        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-Probe.Hide", "Probe.Hide", markdown, "Probe.Hide")], "");
        var shows = protection is Protection.PiiInput or Protection.PlainInput
            or Protection.SiblingBinding or Protection.PiiBinding or Protection.PlainCall
            or Protection.PiiLaterSlot;
        foreach (var page in new[] { json, markdown, html })
            Assert.Equal(shows, WithoutDigests(system, page).Contains(Sentinel, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("@Secret ", "true", false)]
    [InlineData("@Secret ", "code > 0", false)]
    [InlineData("@PII ", "true", false)]
    [InlineData("", "code > 0", true)]
    public void NamedValues_PassedToAProtectedParameter_StayHidden(string tag, string condition, bool visible)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.Codes
            tag Secret
            tag PII redacts

            pure Accept(code: {{tag}}Integer): Boolean {
              return {{condition}}

              verify "positive" { (1) == true }
            }

            pure Submit(total: Integer): Boolean {
              let due = total + 5
              let first = 9137123
              let code = first
              let accepted = Accept(code)
              return match (accepted, due) {
                (true, > 1) => true
                (_, _) => false
              }

              verify "accepted" {
                (1) == true
                (-4) == false
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var rule = Assert.IsType<DocRule.Table>(system.Modules.Single().Functions.Single(f => f.Name == "Submit").Rule);
        Assert.Equal(["total + 5", visible ? "9137123" : null, visible ? "first" : null,
                visible ? "Accept(code)" : condition == "true" ? "Accept([redacted])" : null],
            rule.Steps.Select(step => (step.Value as DocValue.Shown)?.Text));
        var mark = DocumentationHtmlEmitter.NewBadgeMark();
        var html = DocumentationHtmlEmitter.Emit(system, [.. DocumentationMarkdownEmitter.ModulePages(system, mark)], "", mark);
        foreach (var page in new[] { DocumentationJsonEmitter.Emit(system), DocumentationMarkdownEmitter.Emit(system, system.Modules.Single()), html })
            Assert.Equal(visible, WithoutDigests(system, page).Contains("9137123", StringComparison.Ordinal));
    }

    public enum ParameterScope { LocalBuiltin, AliasVisible, AliasOmitted, AliasShadowed }
    public enum ParameterRoute { Bare, Qualified, ImportAlias, Nested, LaterArgument }
    public enum ParameterProtection { Secret, Blocking, Pii, Plain }

    public static TheoryData<ParameterScope, ParameterRoute, ParameterProtection, Form> DeclaredCells()
    {
        var cells = new TheoryData<ParameterScope, ParameterRoute, ParameterProtection, Form>();
        foreach (var scope in Enum.GetValues<ParameterScope>())
        foreach (var route in Enum.GetValues<ParameterRoute>())
        foreach (var protection in Enum.GetValues<ParameterProtection>())
        foreach (var form in Enum.GetValues<Form>())
            if (scope != ParameterScope.LocalBuiltin || route != ParameterRoute.ImportAlias)
                cells.Add(scope, route, protection, form);
        return cells;
    }

    [Fact]
    public void DeclaredCells_CrossEveryLegalScopeRouteProtectionAndForm()
    {
        Assert.Equal(380, DeclaredCells().Count);
        Assert.Equal(80, DeclaredCells().Count(cell => (ParameterScope)cell[0] == ParameterScope.LocalBuiltin));
        foreach (var scope in new[] { ParameterScope.AliasVisible, ParameterScope.AliasOmitted, ParameterScope.AliasShadowed })
            Assert.Equal(100, DeclaredCells().Count(cell => (ParameterScope)cell[0] == scope));
        foreach (var protection in Enum.GetValues<ParameterProtection>())
            Assert.Equal(95, DeclaredCells().Count(cell => (ParameterProtection)cell[2] == protection));
        foreach (var form in Enum.GetValues<Form>())
            Assert.Equal(76, DeclaredCells().Count(cell => (Form)cell[3] == form));
        foreach (var route in Enum.GetValues<ParameterRoute>())
            Assert.Equal(route == ParameterRoute.ImportAlias ? 60 : 80, DeclaredCells().Count(cell => (ParameterRoute)cell[1] == route));
    }

    [Theory]
    [MemberData(nameof(DeclaredCells))]
    public void DeclaredProtection_DoesNotDependOnCallerTyping(
        ParameterScope scope, ParameterRoute route, ParameterProtection protection, Form form)
    {
        var local = scope == ParameterScope.LocalBuiltin;
        var owner = local ? "Scope.Caller" : "Scope.Library";
        var type = local ? "Integer" : "Count";
        var tag = protection switch
        {
            ParameterProtection.Secret => "@Secret ",
            ParameterProtection.Blocking => "@Credential ",
            ParameterProtection.Pii => "@PII ",
            _ => "",
        };
        var declarations = $$"""
            tag Secret propagates redacts
            tag Credential propagates redacts
            tag PII propagates
            {{(local ? "" : "type Count: Integer")}}
            pure Make(n: Integer): {{type}}
            {
              return n

              verify "own" { (1) == 1 }
            }
            pure Check(pin: {{tag}}{{type}}): Integer
            {
              return 1

              verify "own" { (2) == 1 }
            }
            pure Later(n: Integer, pin: {{tag}}{{type}}): Integer
            {
              return 1

              verify "own" { (n: 1, pin: 2) == 1 }
            }
            """;
        var prefix = route switch
        {
            ParameterRoute.Qualified => owner + ".",
            ParameterRoute.ImportAlias => "Lib.",
            _ => "",
        };
        string Call(string value) => "Identity(" + (route switch
        {
            ParameterRoute.Nested => $"Check(Make(Identity({value})))",
            ParameterRoute.LaterArgument => $"Later(x, Identity({value}))",
            _ => $"{prefix}Check(Identity({value}))",
        }) + ")";
        var hides = protection is ParameterProtection.Secret or ParameterProtection.Blocking;
        string Disclosed(string value) => "Identity(" + (route switch
        {
            ParameterRoute.Nested => hides ? "Check([redacted])" : $"Check(Make(Identity({value})))",
            ParameterRoute.LaterArgument => hides ? "Later(x, [redacted])" : $"Later(x, Identity({value}))",
            _ => prefix + (hides ? "Check([redacted])" : $"Check(Identity({value}))"),
        }) + ")";
        var call = Call("9137");
        var shown = Disclosed("9137");
        var body = form switch
        {
            Form.Formula => $"return {call}",
            Form.Conditional => $"return x > 0 ? {call} : 0",
            Form.Table => $"return match (x, x) {{\n  (1, _) => {call}\n  (_, _) => 0\n}}",
            Form.Cases => $"return match x {{\n  1 => {call}\n  _ => 0\n}}",
            _ => $"let v = {call}; return v",
        };
        var import = local ? "" : "import Scope.Library" + (route == ParameterRoute.ImportAlias ? " as Lib" : "") + " { Check, Later, Make" + (scope == ParameterScope.AliasVisible ? ", Count" : "") + " }";
        var caller = $$"""
            module Scope.Caller
            {{import}}
            {{(scope == ParameterScope.AliasShadowed ? "type Count: Decimal" : "")}}
            {{(local ? declarations : "")}}
            pure Identity(n: Integer): Integer
            {
              return n

              verify "own" { (1) == 1 }
            }
            pure Rule(x: Integer): Integer
            {
              {{body}}

              verify "row" { (x: {{Call("9139").Replace("Later(x,", "Later(1,", StringComparison.Ordinal)}}) == {{Call("9140").Replace("Later(x,", "Later(1,", StringComparison.Ordinal)}} }
            }
            """;
        var modules = local ? new[] { TrulicParser.Parse(caller) }
            : new[] { TrulicParser.Parse("module Scope.Library\n" + declarations), TrulicParser.Parse(caller) };
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build(modules, analysis).System;
        var function = system.Modules[^1].Functions.Single(f => f.Name == "Rule");
        var json = DocumentationJsonEmitter.Emit(system);
        using var parsed = JsonDocument.Parse(json);
        var actual = parsed.RootElement.GetProperty("modules")[system.Modules.Count - 1].GetProperty("functions").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "Rule").GetProperty("rule");
        var site = form switch
        {
            Form.Conditional => "?",
            Form.Table => "match (x, x)",
            _ => "match x",
        };
        var index = caller.IndexOf(site, StringComparison.Ordinal);
        var line = index < 0 ? 0 : caller[..index].Count(c => c == '\n') + 1;
        var column = index < 0 ? 0 : index - caller.LastIndexOf('\n', index);
        var outcomeKind = form switch
        {
            Form.Conditional => "If",
            Form.Table => "Table",
            _ => "Match",
        };
        string Outcome(int ordinal) => $"{{\"owner\":\"Scope.Caller.Rule\",\"line\":{line},\"column\":{column},\"kind\":\"{outcomeKind}\",\"ordinal\":{ordinal}}}";
        var expected = form switch
        {
            Form.Formula => $"{{\"kind\":\"formula\",\"text\":{Shown(shown)}}}",
            Form.Conditional => $"{{\"kind\":\"conditional\",\"condition\":{Shown("x > 0")},\"then\":{Shown(shown)},\"else\":{Shown("0")},\"thenOutcome\":{Outcome(1)},\"elseOutcome\":{Outcome(0)}{PositiveTest}}}",
            Form.Table => $"{{\"kind\":\"table\",\"columns\":[{Shown("x")},{Shown("x")}],\"rows\":[{{\"cells\":[{Shown("1")},{Shown("_")}],\"result\":{Shown(shown)},\"outcome\":{Outcome(0)}}},{{\"cells\":[{Shown("_")},{Shown("_")}],\"result\":{Shown("0")},\"outcome\":{Outcome(1)}}}]}}",
            Form.Cases => $"{{\"kind\":\"cases\",\"subject\":{Shown("x")},\"arms\":[{{\"pattern\":{Shown("1")},\"result\":{Shown(shown)},\"outcome\":{Outcome(0)}}},{{\"pattern\":{Shown("_")},\"result\":{Shown("0")},\"outcome\":{Outcome(1)}}}]}}",
            _ => WithStep($"{{\"kind\":\"formula\",\"text\":{Shown("v")}}}", "v", Shown(shown)),
        };
        Assert.Equal(expected, JsonSerializer.Serialize(actual, Relaxed));
        var row = function.Verifications.Single().Assertions.Single();
        Assert.Equal("x", row.Inputs.Single().Path);
        Assert.Equal(Disclosed("9139").Replace("Later(x,", "Later(1,", StringComparison.Ordinal), Assert.IsType<DocValue.Shown>(row.Inputs.Single().Value).Text);
        Assert.Equal(Disclosed("9140").Replace("Later(x,", "Later(1,", StringComparison.Ordinal), Assert.IsType<DocValue.Shown>(Assert.IsType<DocExpected.Compares>(row.Expected).Value).Text);
        var md = DocumentationMarkdownEmitter.Emit(system, system.Modules[^1]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("caller", "Caller", md, "Caller")], "");
        foreach (var output in new[] { json, md, html }.Select(text => WithoutDigests(system, text)))
        foreach (var value in new[] { "9137", "9139", "9140" })
            Assert.Equal(!hides, output.Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredProtection_PreservesFunctionConstructorIntrinsicAndAliasedFieldOwners()
    {
        var module = TrulicParser.Parse("""
            module Scope.Owners
            tag Secret propagates redacts
            type Check: Integer
            type Base: Integer
            type Count: Base
            union Payload { Held(Value: Integer) }
            shape Account {
              @Secret
              Pin: Integer
              N: Integer
            }
            type AccountView: Account
            pure Check(pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (2) == 1 }
            }
            pure Trim(pin: @Secret String): String
            {
              return "x"

              verify "own" { ("x") == "x" }
            }
            pure Rule(x: Integer): Integer
            {
              return Check(9137)

              verify "own" { (1) == 1 }
            }
            pure Alias(x: Integer): Count
            {
              return Count(9138)

              verify "own" { (1) == Count(9138) }
            }
            pure Variant(x: Integer): Payload
            {
              return Held(9139)

              verify "own" { (1) == Held(9139) }
            }
            pure Intrinsic(x: Integer): String
            {
              return "9140".Trim

              verify "own" { (1) == "9140" }
            }
            pure Field(a: AccountView): Integer
            {
              return a.N

              verify "own" { (Account { Pin: 9150, N: 1 }) == 1 }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Rule"] = "Check([redacted])",
            ["Alias"] = "Count(9138)",
            ["Variant"] = "Held(9139)",
            ["Intrinsic"] = "\"9140\".Trim",
        };
        foreach (var (name, text) in expected)
            Assert.Equal(new DocValue.Shown(text, null), Assert.IsType<DocRule.Formula>(system.Modules[0].Functions.Single(f => f.Name == name).Rule).Text);
        var field = system.Modules[0].Functions.Single(f => f.Name == "Field").Verifications.Single().Assertions.Single().Inputs.Single();
        Assert.Equal("Account { Pin: [redacted], N: 1 }", Assert.IsType<DocValue.Shown>(field.Value).Text);
        var json = DocumentationJsonEmitter.Emit(system);
        var md = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("owners", "Owners", md, "Owners")], "");
        foreach (var output in new[] { json, md, html }.Select(text => WithoutDigests(system, text)))
        {
            Assert.DoesNotContain("9137", output, StringComparison.Ordinal);
            Assert.DoesNotContain("9150", output, StringComparison.Ordinal);
            foreach (var value in new[] { "9138", "9139", "9140" })
                Assert.Contains(value, output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DifferentParameterTags_DoNotMakeAmbiguousImportsLegal(bool reverse)
    {
        var first = TrulicParser.Parse("""
            module Scope.First
            tag Secret propagates redacts
            pure Check(pin: @Secret Integer): Integer
            {
              return 1

              verify "own" { (1) == 1 }
            }
            """);
        var second = TrulicParser.Parse("""
            module Scope.Second
            pure Check(value: Integer): Integer
            {
              return 1

              verify "own" { (1) == 1 }
            }
            """);
        var imports = reverse ? "import Scope.Second\nimport Scope.First" : "import Scope.First\nimport Scope.Second";
        var caller = TrulicParser.Parse("module Scope.Caller\n" + imports + "\npure Rule(x: Integer): Integer {\n  return Check(9137)\n\n  verify \"own\" { (1) == 1 }\n}");
        var errors = SemanticAnalyzer.Analyze([first, second, caller]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(new[] { "TRULIC2082", "TRULIC2157" }, errors.Select(e => e.Code));
        Assert.All(errors, error =>
        {
            Assert.Contains("Check", error.Message, StringComparison.Ordinal);
            Assert.True(error.Location.Line > 0 && error.Location.Column > 0);
        });
    }

    [Fact]
    public void ExcludedFunction_DoesNotSupplyProtectionToALocalFunction()
    {
        var library = TrulicParser.Parse("""
            module Scope.Library
            tag Secret propagates redacts
            pure Check(pin: @Secret Integer): Integer {
              return 1

              verify "own" { (1) == 1 }
            }
            pure Other(n: Integer): Integer {
              return 1

              verify "own" { (1) == 1 }
            }
            """);
        var caller = TrulicParser.Parse("""
            module Scope.Caller
            import Scope.Library { Other }
            pure Check(n: Integer): Integer {
              return 1

              verify "own" { (1) == 1 }
            }
            pure Rule(x: Integer): Integer {
              return Check(9137)

              verify "own" { (1) == 1 }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([library, caller]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([library, caller], analysis).System;
        Assert.Equal(new DocValue.Shown("Check(9137)", null), Assert.IsType<DocRule.Formula>(system.Modules[1].Functions.Single(f => f.Name == "Rule").Rule).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrimitiveReceiver_KeepsItsUnavailableAliasTypingRefusal(bool shadow)
    {
        var library = TrulicParser.Parse("""
            module Scope.Library
            tag Secret propagates redacts
            type Count: Integer
            pure Check(pin: @Secret Count): Integer {
              return 1

              verify "own" { (2) == 1 }
            }
            """);
        var caller = TrulicParser.Parse("module Scope.Caller\nimport Scope.Library { Check }\n"
            + (shadow ? "type Count: Decimal\n" : "")
            + "pure Rule(x: Integer): Integer {\n  return (9137).Check()\n\n  verify \"own\" { (1) == 1 }\n}");
        var error = Assert.Single(SemanticAnalyzer.Analyze([library, caller]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("TRULIC2123", error.Code);
        Assert.Contains("Check", error.Message, StringComparison.Ordinal);
        Assert.True(error.Location.Line > 0 && error.Location.Column > 0);
    }

}
