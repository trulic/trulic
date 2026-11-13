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
public class DocRuleDisclosureTests
{
    private const string Sentinel = "9137";

    /// <summary>How the rule's value is protected, or not.</summary>
    public enum Protection
    {
        /// <summary>A parameter that carries <c>@Secret</c>.</summary>
        SecretInput,

        /// <summary>A parameter that carries a declared tag with <c>blocks [...]</c>.</summary>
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

        /// <summary>A literal passed, after a receiver written first, to a callee's <c>@Secret</c> second parameter (C2).</summary>
        ReceiverLaterSlot,

        /// <summary>A literal written as the receiver of a callee whose first parameter carries <c>@Secret</c> (C2).</summary>
        ProtectedReceiver,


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

        /// <summary>A literal written as the receiver of an untagged first parameter, which the docs show.</summary>
        PlainReceiver,

        /// <summary>A literal passed, after a receiver, to a <c>@PII</c> second parameter, which the docs show.</summary>
        PiiLaterSlot,
    }

    /// <summary>The rule forms.</summary>
    public enum Form { Formula, Table, Cases, Source }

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
        Assert.Equal(22 * 4, Cells().Count);

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Shown(string text) => $"{{\"kind\":\"shown\",\"text\":{JsonSerializer.Serialize(text, Relaxed)}}}";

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
            or Protection.ReceiverLaterSlot or Protection.ProtectedReceiver or Protection.PlainReceiver or Protection.PiiLaterSlot => ("x: Integer", "Integer"),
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
        Protection.ReceiverLaterSlot => ("x.Seal(9137)", "x.Seal([redacted])"),
        Protection.ProtectedReceiver => ("(9137).Check()", "[redacted].Check()"),
        Protection.PlainReceiver => ("(9137).Plain()", "9137.Plain()"),
        Protection.PiiLaterSlot => ("x.Mail(9137)", "x.Mail(9137)"),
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
        string Row(string cell, string result, string outcome) => $"{{\"cells\":[{cell}],\"result\":{result},\"outcome\":{outcome}}}";
        string Table(Func<int, string> at, params (string Cell, string Result)[] rows) =>
            $"{{\"kind\":\"table\",\"columns\":[{Shown("x")}],\"rows\":[{string.Join(",", rows.Select((row, i) => Row(row.Cell, row.Result, at(i))))}]}}";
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
                Form.Formula => ($"return 1 + {Indented(match, "  ")};", _ => Formula(hidesName ? Hidden : Shown($"1 + ({match})"))),
                Form.Table => ($"return table (x) {{\n    (1) => {Indented(match, "    ")}\n    (_) => 2\n  }};",
                    at => Table(at, (Shown("1"), hidesName ? Hidden : Shown(match)), (Shown("_"), Shown("2")))),
                Form.Cases => ($"return {Indented(match, "  ")};",
                    at => Cases(at, Shown(subject), (Shown(written), hidesName ? Hidden : Shown("m == 9137"), Shown("1")), (Shown("_"), null, Shown("0")))),
                _ => ($"let r = {Indented(match, "  ")};\n  return r;",
                    _ => Source(hidesName ? Hidden : Shown($"{{\n    let r = {Indented(match, "    ")};\n    return r;\n}}"))),
            };
        }
        if (Call(protection) is var (call, shown))
            return form switch
            {
                Form.Formula => ($"return {call} + 1;", _ => Formula(Shown($"{shown} + 1"))),
                Form.Table => ($"return table (x) {{\n    (1) => {call}\n    (_) => 2\n  }};",
                    at => Table(at, (Shown("1"), Shown(shown)), (Shown("_"), Shown("2")))),
                Form.Cases => ($"return match x {{\n    1 => {call}\n    _ => 2\n  }};",
                    at => Cases(at, Shown("x"), (Shown("1"), null, Shown(shown)), (Shown("_"), null, Shown("2")))),
                _ => ($"let c = {call};\n  return c;", _ => Source(Shown($"{{\n    let c = {shown};\n    return c;\n}}"))),
            };
        if (protection == Protection.ConstructedSubject)
            return form switch
            {
                Form.Formula => ("return 1 + match Payment.Card(9137) {\n    _ => 1\n  };",
                    _ => Formula(Shown("1 + (match Payment.Card([redacted]) {\n    _ => 1\n})"))),
                Form.Table => ("return table (x) {\n    (1) => match Payment.Card(9137) {\n      _ => 1\n    }\n    (_) => 2\n  };",
                    at => Table(at, (Shown("1"), Shown("match Payment.Card([redacted]) {\n    _ => 1\n}")), (Shown("_"), Shown("2")))),
                Form.Cases => ("return match Payment.Card(9137) {\n    _ => 1\n  };",
                    at => Cases(at, Shown("Payment.Card([redacted])"), (Shown("_"), null, Shown("1")))),
                _ => ("let r = match Payment.Card(9137) {\n    _ => 1\n  };\n  return r;",
                    _ => Source(Shown("{\n    let r = match Payment.Card([redacted]) {\n        _ => 1\n    };\n    return r;\n}"))),
            };
        if (IsInput(protection))
            return form switch
            {
                Form.Formula => ("return x == 9137;", _ => Formula(hides ? Hidden : Shown("x == 9137"))),
                Form.Table => ("return table (x) {\n    (9137) => 1\n    (_) => 2\n  };",
                    at => Table(at, (hides ? Hidden : Shown("9137"), Shown("1")), (Shown("_"), Shown("2")))),
                Form.Cases => ("return match x {\n    9137 => 1\n    n when n > 9137 => 2\n    _ => 3\n  };",
                    at => Cases(at, Shown("x"), (hides ? Hidden : Shown("9137"), null, Shown("1")),
                        (hides ? Hidden : Shown("n"), hides ? Hidden : Shown("n > 9137"), Shown("2")), (Shown("_"), null, Shown("3")))),
                _ => ("let y = x;\n  if (y == 9137) {\n    return 1;\n  }\n  return 2;",
                    _ => Source(hides ? Hidden : Shown("{\n    let y = x;\n    if (y == 9137) {\n        return 1;\n    }\n    return 2;\n}"))),
            };
        return (protection, form) switch
        {
            (Protection.SecretReturn, Form.Formula) => ("return x + 9137;", _ => Formula(Hidden)),
            (Protection.SecretReturn, Form.Table) => ("return table (x) {\n    (1) => 9137\n    (_) => 2\n  };",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Hidden))),
            (Protection.SecretReturn, Form.Cases) => ("return match x {\n    1 => 9137\n    _ => 2\n  };",
                at => Cases(at, Shown("x"), (Shown("1"), null, Hidden), (Shown("_"), null, Hidden))),
            (Protection.SecretReturn, _) => ("let y = x + 9137;\n  return y;", _ => Source(Hidden)),

            (Protection.NamedField, Form.Formula) => ("return User { Pin: 9137, N: x };", _ => Formula(Shown("User { Pin: [redacted], N: x }"))),
            (Protection.NamedField, Form.Table) => ("return table (x) {\n    (1) => User { Pin: 9137, N: 1 }\n    (_) => User { Pin: 0, N: x }\n  };",
                at => Table(at, (Shown("1"), Shown("User { Pin: [redacted], N: 1 }")), (Shown("_"), Shown("User { Pin: [redacted], N: x }")))),
            (Protection.NamedField, Form.Cases) => ("return match x {\n    1 => User { Pin: 9137, N: 1 }\n    _ => User { Pin: 0, N: x }\n  };",
                at => Cases(at, Shown("x"), (Shown("1"), null, Shown("User { Pin: [redacted], N: 1 }")), (Shown("_"), null, Shown("User { Pin: [redacted], N: x }")))),
            (Protection.NamedField, _) => ("let u = User { Pin: 9137, N: x };\n  return u;",
                _ => Source(Shown("{\n    let u = User { Pin: [redacted], N: x };\n    return u;\n}"))),

            (Protection.PositionalField, Form.Formula) => ("return Payment.Card(9137);", _ => Formula(Shown("Payment.Card([redacted])"))),
            (Protection.PositionalField, Form.Table) => ("return table (x) {\n    (1) => Payment.Card(9137)\n    (_) => Payment.Cash\n  };",
                at => Table(at, (Shown("1"), Shown("Payment.Card([redacted])")), (Shown("_"), Shown("Payment.Cash")))),
            (Protection.PositionalField, Form.Cases) => ("return match x {\n    1 => Payment.Card(9137)\n    _ => Payment.Cash\n  };",
                at => Cases(at, Shown("x"), (Shown("1"), null, Shown("Payment.Card([redacted])")), (Shown("_"), null, Shown("Payment.Cash")))),
            (Protection.PositionalField, _) => ("let p = Payment.Card(9137);\n  return p;",
                _ => Source(Shown("{\n    let p = Payment.Card([redacted]);\n    return p;\n}"))),

            (Protection.FieldRead, Form.Formula) => ("return if (u.Pin == 9137) { 1 } else { 2 };", _ => Formula(Hidden)),
            (Protection.FieldRead, Form.Table) => ("return table (x) {\n    (1) => if (u.Pin == 9137) { 1 } else { 0 }\n    (_) => 2\n  };",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Shown("2")))),
            (Protection.FieldRead, Form.Cases) => ("return match u.Pin {\n    9137 => 1\n    _ => 2\n  };",
                at => Cases(at, Shown("u.Pin"), (Hidden, null, Shown("1")), (Shown("_"), null, Shown("2")))),
            (Protection.FieldRead, _) => ("if (u.Pin == 9137) {\n    return 1;\n  }\n  return 2;", _ => Source(Hidden)),

            (Protection.HiddenCall, Form.Formula) => ("return Token(x) == 9137;", _ => Formula(Hidden)),
            (Protection.HiddenCall, Form.Table) => ("return table (x) {\n    (1) => if (Token(x) == 9137) { 1 } else { 0 }\n    (_) => 2\n  };",
                at => Table(at, (Shown("1"), Hidden), (Shown("_"), Shown("2")))),
            (Protection.HiddenCall, Form.Cases) => ("return match Token(x) {\n    9137 => 1\n    _ => 2\n  };",
                at => Cases(at, Hidden, (Hidden, null, Shown("1")), (Shown("_"), null, Shown("2")))),
            (Protection.HiddenCall, _) => ("let t = Token(x);\n  if (t == 9137) {\n    return 1;\n  }\n  return 2;", _ => Source(Hidden)),
            _ => throw new ArgumentOutOfRangeException(nameof(protection)),
        };
    }

    private static string Module(Protection protection, Form form)
    {
        var (parameters, returns) = Signature(protection);
        return $$"""
            module Probe.Hide

            tag Secret propagates blocks [Logging]
            tag Credential propagates blocks [Docs]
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
              verify "own" { (1) == 1 }
            {
              return n;
            }

            pure Check(pin: @Secret Integer): Integer
              verify "own" { (2) == 1 }
            {
              return 1;
            }

            pure Plain(n: Integer): Integer
              verify "own" { (1) == 1 }
            {
              return 1;
            }

            pure Seal(n: Integer, pin: @Secret Integer): Integer
              verify "own" { (n: 1, pin: 2) == 1 }
            {
              return 1;
            }

            pure Mail(n: Integer, address: @PII Integer): Integer
              verify "own" { (n: 1, address: 2) == 1 }
            {
              return 1;
            }

            pure Rule({{parameters}}): {{returns}}
              {{(Call(protection) is var (input, _) ? "verify \"call\" { (x: " + input.Replace("x.", "(1).", StringComparison.Ordinal) + ") == " + (form == Form.Formula ? "2" : "1") + " }" : "")}}
            {
              {{Case(protection, form).Body}}
            }
            """.Replace("\r\n", "\n");
    }

    private static string Expected(Protection protection, Form form, string source)
    {
        var site = form switch
        {
            Form.Table => "table (x)",
            Form.Cases => "match ",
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
        var kind = form == Form.Table ? "Table" : "Match";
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

            tag Secret propagates blocks [Logging]

            pure Check(pin: @Secret Integer): Integer
              verify "own" { (2) == 1 }
            {
              return 1;
            }

            pure Pin(n: Integer, pin: @Secret Integer): Integer
              verify "own" { (n: 1, pin: 2) == 1 }
            {
              return 1;
            }
            """);
        var qualified = TrulicParser.Parse("""
            module Probe.Qualified

            import Probe.Lock as Lock

            pure Plain(n: Integer): Integer
              verify "own" { (1) == 1 }
            {
              return 1;
            }

            pure Both(x: Integer): Integer
              verify "own" { (1) == 2 }
            {
              return Lock.Check(9137) + Plain(9138);
            }
            """);
        var selective = TrulicParser.Parse("""
            module Probe.Selective

            import Probe.Lock { Check, Pin }

            pure Selected(x: Integer): Integer
              verify "selected" {
                (Check(9141)) == 1
                ((9142).Check()) == 1
                ((1).Pin(9143)) == 1
                ((1).Pin(Check(9144))) == 1
              }
            {
              return Check(9139);
            }

            pure Receiver(x: Integer): Integer
              verify "own" { (1) == 4 }
            {
              return (9140).Check() + x.Pin(9145) + x.Pin(9147 + 1) + Check(9146).Pin(x);
            }
            """);
        var local = TrulicParser.Parse("""
            module Probe.Local
            pure Check(n: Integer): Integer
              verify "own" { (1) == 1 }
            { return 1; }
            pure Local(x: Integer): Integer
              verify "own" { (1) == 1 }
            { return Check(9138); }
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
        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("[redacted].Check() + x.Pin([redacted]) + x.Pin([redacted]) + Check([redacted]).Pin([redacted])")}}}",
            Rule("Probe.Selective", "Receiver"));

        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("Check(9138)")}}}", Rule("Probe.Local", "Local"));
        var pages = system.Modules.Select(module => DocumentationMarkdownEmitter.Emit(system, module)).ToList();
        var html = DocumentationHtmlEmitter.Emit(system,
            [.. system.Modules.Select((module, i) => new HtmlDocPage("m-" + module.Name, module.Name, pages[i], module.Name))], "");
        foreach (var page in pages.Append(json).Append(html))
        {
            foreach (var hidden in new[] { "9137", "9139", "9140", "9141", "9142", "9143", "9144", "9145", "9146", "9147" })
                Assert.DoesNotContain(hidden, page, StringComparison.Ordinal);
        }
        Assert.Contains("9138", json, StringComparison.Ordinal);
        Assert.Contains("9138", html, StringComparison.Ordinal);
        Assert.Contains("""
            - **selected** _[not run]_
              - `Check([redacted])` == 1
              - `[redacted].Check()` == 1
              - `1.Pin([redacted])` == 1
              - `1.Pin([redacted])` == 1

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
            Assert.Equal(shown.Replace("x.", "1.", StringComparison.Ordinal), Assert.IsType<DocValue.Shown>(input.Value).Text);
        }

        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-Probe.Hide", "Probe.Hide", markdown, "Probe.Hide")], "");
        var shows = protection is Protection.PiiInput or Protection.PlainInput
            or Protection.SiblingBinding or Protection.PiiBinding or Protection.PlainCall
            or Protection.PlainReceiver or Protection.PiiLaterSlot;
        foreach (var page in new[] { json, markdown, html })
            Assert.Equal(shows, page.Contains(Sentinel, StringComparison.Ordinal));
    }
}
