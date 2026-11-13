using System.Text.Encodings.Web;
using System.Text.Json;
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

        /// <summary>A parameter that carries <c>@PII</c>, which the docs show.</summary>
        PiiInput,

        /// <summary>A parameter without a tag.</summary>
        PlainInput,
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
        Assert.Equal(9 * 4, Cells().Count);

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
        _ => throw new ArgumentOutOfRangeException(nameof(protection)),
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

            pure Token(n: Integer): @Secret Integer
            {
              return n;
            }

            pure Rule({{parameters}}): {{returns}}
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

        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-Probe.Hide", "Probe.Hide", markdown, "Probe.Hide")], "");
        var shows = protection is Protection.PiiInput or Protection.PlainInput;
        foreach (var page in new[] { json, markdown, html })
            Assert.Equal(shows, page.Contains(Sentinel, StringComparison.Ordinal));
    }
}
