using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RejectionContract1517Tests
{
    public static IEnumerable<object[]> MixedConditionalHeads()
    {
        foreach (var check in new[] { true, false })
        {
            foreach (var form in new[] { "if", "match", "table" })
                foreach (var nested in new[] { false, true })
                    yield return [form, check, nested];
            yield return ["else if", check, true];
        }
    }

    [Fact]
    public void MixedConditionalHeadPopulation() => Assert.Equal(14, MixedConditionalHeads().Count());

    [Theory]
    [MemberData(nameof(MixedConditionalHeads))]
    public void MixedConditionalHeadReportsTheForeignError(string form, bool check, bool nested)
    {
        const string tail = "if (n == 3) { E.B } else { Other.X }";
        var arm = nested ? tail : "Other.X";
        var head = form switch
        {
            "if" => $"if (n == 2) {{ E.A }} else {{ {arm} }}",
            "match" => $"match n {{ 2 => E.A, _ => {arm} }}",
            "table" => $"table (n) {{ (2) => E.A\n(_) => {arm} }}",
            "else if" => $"if (n == 2) {{ E.A }} else {tail}",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var source = "module P.MX\nerror E { A, B }\nerror Other { X }\n"
            + "pure F(n: Integer): Integer rejects E\n"
            + (check ? $"check n == 1 rejects {head}\n" : "")
            + "verify \"f\" { (1) == 1 }\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        const string message = "Rejection value of 'Other' is not carried by 'rejects E' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", check ? 5 : 6, check ? 22 : 24, message) }, Errors(source));
    }

    [Theory]
    [InlineData(true, 5, 22)]
    [InlineData(false, 8, 24)]
    public void MixedConditionalHeadWithTwoCarriedOwnersKeepsTheJoinError(bool check, int line, int column)
    {
        const string head = "if (n == 2) { E.A } else { G.X }";
        var source = "module P.T06\nerror E { A }\nerror G { X }\npure F(n: Integer): Integer rejects E | G\n"
            + (check ? $"check n == 1 rejects {head}\n" : "")
            + "verify \"f\" { (1) == 1\n(2) rejects E.A\n(3) rejects G.X }\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        Assert.Equal(new[] { ("TRULIC2157", line, column, "the branches of this `if` share no type") }, Errors(source));
    }

    [Fact]
    public void MixedConditionalHeadKeepsTheJoinErrorInAMatchSubject()
    {
        const string source = """
            module P.MX
            error E { A, B }
            error Other { X, Mk(V: Integer) }
            error Third { Y }
            pure F(n: Integer): Integer rejects E
            check n == 1 rejects if (n == 2) { E.A } else { match (if (n == 4) { 1 } else { "s" }) { 3 => E.B, _ => Other.X } }
            verify "f" { (1) == 1 }
            { return n; }
            """;
        Assert.Equal(new[] { ("TRULIC2157", 6, 56, "the branches of this `if` share no type") }, Errors(source));
    }

    [Fact]
    public void MixedConditionalHeadKeepsTheJoinErrorInAnotherHead()
    {
        const string source = """
            module P.MX
            error E { A, B }
            error Other { X, Mk(V: Integer) }
            error Third { Y }
            pure F(n: Integer): Integer rejects E | Third
            check n == 1 rejects if (n == 2) { E.A } else if (n == 3) { E.B } else { Other.X }
            check n != 9 rejects if (n == 5) { E.A } else if (n == 6) { E.B } else { Third.Y }
            verify "f" { (1) == 1 }
            { return n; }
            """;
        Assert.Equal(new[]
        {
            ("TRULIC3004", 6, 22, "Rejection value of 'Other' is not carried by 'rejects E | Third' in function 'F'"),
            ("TRULIC2157", 7, 47, "the branches of this `if` share no type"),
        }, Errors(source));
    }

    [Fact]
    public void MixedHeadsKeepTheirIndependentErrors()
    {
        const string source = """
            module P.MX
            error E { A, Bad(Why: String) }
            error Other { X }
            pure F(n: Integer): Integer rejects E
            check n == 1 rejects if (n == 2) { A } else { Other.X }
            verify "f" { (1) == 1 }
            {
              if (n != 1) { reject if (n == 2) { E.Bad("xyz".slice(1)) } else { Other.X }; }
              return n;
            }
            """;
        Assert.Equal(new[]
        {
            ("TRULIC3004", 5, 22, "Rejection value of 'Other' is not carried by 'rejects E' in function 'F'"),
            ("TRULIC2120", 8, 44, "`slice` on a `String` takes 2 arguments, and this call passes 1."),
        }, Errors(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MemberClauseRejectsAnUncarriedArm(bool check)
    {
        const string head = "if (n == 2) { E.A } else { E.C }";
        var source = "module P.T16\nerror E { A, B, C }\npure F(n: Integer): Integer rejects E.A | E.B\n"
            + (check ? $"check n == 1 rejects {head}\n" : "")
            + "verify \"f\" { (1) == 1\n(2) rejects E.A }\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        const string message = "Rejection value of 'E' is not carried by 'rejects E.A | E.B' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", check ? 4 : 6, check ? 22 : 24, message) }, Errors(source));
    }

    public static IEnumerable<object[]> ForeignConditionalHeads()
    {
        foreach (var form in new[] { "if", "match" })
            foreach (var check in new[] { false, true })
                foreach (var clause in new[] { "E", "E | Third" })
                    yield return [form, check, clause];
    }

    [Fact]
    public void ForeignConditionalHeadPopulation() => Assert.Equal(8, ForeignConditionalHeads().Count());

    [Theory]
    [MemberData(nameof(ForeignConditionalHeads))]
    public void ForeignConditionalHeadReportsOneChannelError(string form, bool check, string clause)
    {
        var head = form == "if" ? "if (n == 2) { Other.X } else { Other.Y }"
            : "match n { 2 => Other.X, _ => Other.Y }";
        var source = "module Test.ForeignHeads\nerror E { Bad }\nerror Other { X, Y }\nerror Third { Spare }\n"
            + $"pure F(n: Integer): Integer rejects {clause}\n"
            + (check ? $"  check n == 1 rejects {head}\n" : "")
            + "  verify \"f\" { (1) == 1 }\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        var message = $"Rejection value of 'Other' is not carried by 'rejects {clause}' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", check ? 6 : 7, 24, message) }, Errors(source));
        Assert.Empty(IfRejectPreconditionAnalyzer.Collect(TrulicParser.Parse(source)));
    }

    [Theory]
    [InlineData(true, "Code.Low | Code.High")]
    [InlineData(false, "Code.Low | Code.High")]
    [InlineData(true, "E")]
    [InlineData(false, "E")]
    public void BooleanArmsMustFitTheChannel(bool check, string clause)
    {
        const string head = "if (n == 2) { true } else { false }";
        var source = "module Test.BooleanArms\nerror E { Bad }\n"
            + "type Code: Integer check value > 0 rejects Low check value < 100 rejects High\n"
            + "verify \"code\" { (1) == 1\n(0) rejects Low\n(100) rejects High }\n"
            + $"pure F(n: Integer): Integer rejects {clause}\n"
            + (check ? $"  check n == 1 rejects {head}\n" : "")
            + "  verify \"f\" { (1) == 1 }\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        var message = $"Rejection value of 'Boolean' is not carried by 'rejects {clause}' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", check ? 8 : 9, 24, message) }, Errors(source));
    }

    [Theory]
    [InlineData("slice(1)", "TRULIC2120", "`slice` on a `String` takes 2 arguments, and this call passes 1.")]
    [InlineData("missing()", "TRULIC2002", "Member call 'missing' is not a Trulic intrinsic or a known function")]
    public void InvalidOwnedRejectionArgumentKeepsItsOwnDiagnostic(string call, string code, string message)
    {
        var source = "module Test.Argument\n" + Alias
            + "pure F(n: Integer): Integer rejects Code.Worse\n"
            + "verify \"f\" { (1) == 1\n(7) rejects Code.Worse }\n"
            + $$"""
                {
                  if (n == 7) { reject Worse("xyz".{{call}}); }
                  return n;
                }
                """;
        Assert.Equal(new[] { (code, 8, 30, message) }, Errors(source));
    }

    [Theory]
    [InlineData("text", "Pred", "Boolean", "true")]
    [InlineData("head", "Pred", "Boolean", "true")]
    [InlineData("text", "Mk", "Other", "Other.Spare")]
    [InlineData("Audit", "Pred", "Boolean", "true")]
    public void QualifiedCallsKeepTheirReturnType(string module, string callee, string type, string value)
    {
        var call = $"P.{module}.{callee}(s)";
        var source = $$"""
            module P.{{module}}
            error E { Bad }
            error Other { Spare }
            pure {{callee}}(s: String): {{type}} verify "call" { ("b") == {{value}} } { return {{value}}; }
            pure F(s: String): String rejects E
              check s != "" rejects {{call}}
              verify "f" { ("b") == "b" }
            { if (s == "x") { reject {{call}}; } return s; }
            """;
        var message = $"Rejection value of '{type}' is not carried by 'rejects E' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", 6, 25, message), ("TRULIC3004", 8, 26, message) }, Errors(source));
        Assert.Empty(IfRejectPreconditionAnalyzer.Collect(TrulicParser.Parse(source)));
    }

    [Theory]
    [InlineData("s.contains(s.slice(1))", 12, "TRULIC2120", "`slice` on a `String` takes 2 arguments, and this call passes 1.")]
    [InlineData("s.contains(s.missing())", 12, "TRULIC2002", "Member call 'missing' is not a Trulic intrinsic or a known function")]
    [InlineData("P() == true", 1, "TRULIC2128", "'P' takes 1 argument, and this call passes 0.")]
    [InlineData("s.slice(1) == \"a\"", 1, "TRULIC2120", "`slice` on a `String` takes 2 arguments, and this call passes 1.")]
    [InlineData("s.missing() == \"x\"", 1, "TRULIC2002", "Member call 'missing' is not a Trulic intrinsic or a known function")]
    [InlineData("s.contains()", 1, "TRULIC2120", "`contains` on a `String` takes 1 argument, and this call passes 0.")]
    public void InvalidCallKeepsItsOwnDiagnostic(string head, int start, string code, string message)
    {
        var source = $$"""
            module Test.Computed
            error E { Bad }
            pure P(s: String): Boolean verify "p" { ("b") == true } { return true; }
            pure F(s: String): String rejects E.Bad
              check s != "" rejects {{head}}
              verify "f" { ("b") == "b" }
            { if (s == "x") { reject {{head}}; } return s; }
            """;
        Assert.Equal(new[] { (code, 5, 24 + start, message), (code, 7, 25 + start, message) }, Errors(source));
    }

    [Fact]
    public void DeclaredCallArityAtTheHeadKeepsBothDiagnostics()
    {
        const string source = """
            module Test.Computed
            error E { Bad }
            pure P(s: String): Boolean verify "p" { ("b") == true } { return true; }
            pure F(s: String): String rejects E
              check s != "" rejects P()
              verify "f" { ("b") == "b" }
            { if (s == "x") { reject P(); } return s; }
            """;
        const string type = "Rejection value of 'Boolean' is not carried by 'rejects E' in function 'F'";
        const string arity = "'P' takes 1 argument, and this call passes 0.";
        Assert.Equal(new[] { ("TRULIC3004", 5, 25, type), ("TRULIC2128", 5, 25, arity),
            ("TRULIC3004", 7, 26, type), ("TRULIC2128", 7, 26, arity) }, Errors(source));
    }

    [Theory]
    [InlineData("nested", 8, 41)]
    [InlineData("match", 9, 21)]
    [InlineData("extern", 5, 24)]
    public void ComputedRejectionUsesTheChannelAcrossSites(string site, int line, int column)
    {
        var source = site switch
        {
            "nested" => """
                module P.Audit
                error E { Bad }
                pure F(s: String): String
                  rejects E

                  verify "f" { ("b") == "b" }
                {
                  if (s == "x") { if (s != "") { reject s.startsWith("x"); } }
                  return s;
                }
                """,
            "match" => """
                module P.Audit
                error E { Bad }
                pure F(s: String): String
                  rejects E

                  verify "f" { ("b") == "b" }
                {
                  match s {
                    "x" => { reject s.contains("a"); }
                    _ => { return s; }
                  };
                }
                """,
            _ => """
                extern module P.Ex impl "Ext.impl.cs"
                error E { Bad }
                public extern F(s: String): Result<String, E>
                 because "host"
                 check s != "" rejects s.contains("a")
                 verify "f" { ("ok") == "ok" }
                """,
        };
        Assert.Equal(new[] { ("TRULIC3004", line, column,
            "Rejection value of 'Boolean' is not carried by 'rejects E' in function 'F'") }, Errors(source));
    }

    [Fact]
    public void QualifiedClauseFreeBodyCannotSupplyAnAliasMessage()
    {
        const string source = """
            module P.Audit
            type Code: Integer
              check value > 0 rejects Worse("declared here")
              verify "c" { (1) == 1
                (0) rejects Worse }
            pure F(n: Integer): Integer


              verify "f" { (1) == 1
                 }
            {
              if (n == 7) { reject Code.Worse("x"); }
              return n;
            }
            """;
        Assert.Equal(new[] { ("TRULIC2172", 12, 24,
            "'Code.Worse' gets its message from the check that declares it. Write the member alone, without arguments.") }, Errors(source));
    }
    private const string Alias = "type Code: Integer check value > 0 rejects Worse verify \"code\" { (1) == 1\n(0) rejects Worse }\n";

    public static IEnumerable<object[]> ComputedHeads()
    {
        foreach (var clause in new[] { "E", "E.Bad", "E | Other" })
            foreach (var (head, type) in new[] { ("true", "Boolean"), ("s == \"x\"", "Boolean"),
                ("s.contains(\"a\")", "Boolean"), ("s.slice(0, 1)", "String") })
                yield return [clause, head, type];
    }

    [Fact]
    public void ComputedHeadPopulation_IsTwentyFour() => Assert.Equal(24, 2 * ComputedHeads().Count());

    [Theory]
    [MemberData(nameof(ComputedHeads))]
    public void ComputedHeadsMustFitTheChannel(string clause, string head, string type)
    {
        var source = $$"""
            module Test.Computed
            error E { Bad }
            error Other { Spare }
            pure F(s: String): String rejects {{clause}}
              check s != "" rejects {{head}}
              verify "f" { ("b") == "b" }
            {
              if (s == "x") { reject {{head}}; }
              return s;
            }
            """;
        var message = $"Rejection value of '{type}' is not carried by 'rejects {clause}' in function 'F'";
        Assert.Equal(new[] { ("TRULIC3004", 5, 25, message), ("TRULIC3004", 8, 26, message) }, Errors(source));
    }

    [Fact]
    public void CallingAValueMemberKeepsTheSpellingDiagnostic()
    {
        const string source = """
            module Test.Computed
            error E { Bad }
            pure F(s: String): String rejects E
              check s != "" rejects s.Length()
              verify "f" { ("b") == "b" }
            { if (s == "x") { reject s.Length(); } return s; }
            """;
        const string message = "`Length` is a value, not a call: write `.Length` without parentheses. `trulic compile fix` drops them.";
        Assert.Equal(new[] { ("TRULIC2175", 4, 27, message), ("TRULIC2175", 6, 28, message) }, Errors(source));
    }

    public static IEnumerable<object[]> OwnedMessageHeads()
    {
        foreach (var record in new[] { false, true })
            foreach (var imported in new[] { false, true })
                foreach (var qualified in new[] { false, true })
                    foreach (var argument in new[] { "", "(\"x\")", "(n)" })
                        yield return [record, imported, qualified, argument];
    }

    [Fact]
    public void OwnedMessagePopulation_IsFortyEight() => Assert.Equal(48, 2 * OwnedMessageHeads().Count());

    [Theory]
    [MemberData(nameof(OwnedMessageHeads))]
    public void OwnedRejectionUsesTheDeclarationMessage(bool record, bool imported, bool qualified, string argument)
    {
        var declarations = record ? "shape Code { N: Integer\n check N > 0 rejects Worse(\"declared\") }\n"
            : Alias.Replace("rejects Worse verify", "rejects Worse(\"declared\") verify", StringComparison.Ordinal);
        var owner = imported ? "L.Code" : "Code";
        var head = (qualified ? owner + ".Worse" : "Worse") + argument;
        var source = "module Test.Messages\n" + (imported ? "import Test.Lib as L\n" : declarations)
            + $"pure F(n: Integer): Integer rejects {owner}.Worse\n"
            + $"  check n != 8 rejects {head}\n"
            + $"  verify \"f\" {{ (1) == 1\n(7) rejects {owner}.Worse\n(8) rejects {owner}.Worse }}\n"
            + $"{{ if (n == 7) {{ reject {head}; }} return n; }}";
        var checkLine = imported ? 4 : 5;
        var errors = Errors(source, imported ? "module Test.Lib\n" + declarations : null);
        const string message = "'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload.";
        Assert.Equal(argument.Length == 0 ? []
            : new[] { ("TRULIC2172", checkLine, 24, message), ("TRULIC2172", checkLine + 4, 24,
                "'Code.Worse' gets its message from the check that declares it. Write the member alone, without arguments.") }, errors);
    }

    private static IEnumerable<(string Code, int Line, int Column, string Message)> Errors(string source, string? library = null)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze(library is null ? [module] : [TrulicParser.Parse(library), module])
            .Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.DeadContractMember)
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message));
    }

    [Theory]
    [InlineData("reject Mk(n);", "E")]
    [InlineData("reject n.Mk();", "E")]
    [InlineData("check", "E")]
    [InlineData("check-ufcs", "E")]
    [InlineData("reject Mk(n);", "E | Other")]
    [InlineData("reject n.Mk();", "E | Other")]
    [InlineData("check", "E | Other")]
    [InlineData("check-ufcs", "E | Other")]
    public void ErrorProducingCall_IsAValue(string head, string clause)
    {
        var source = "module Test.Calls\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad } { return E.Bad; }\n"
            + $"pure F(n: Integer): Integer rejects {clause}\n"
            + (head.StartsWith("check", StringComparison.Ordinal) ? "check n != 7 rejects " + (head == "check-ufcs" ? "n.Mk()" : "Mk(n)") + "\n" : "")
            + (clause.Contains('|') ? "check n != 8 rejects Other.Spare\n" : "")
            + "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n"
            + (clause.Contains('|') ? "(8) rejects Other.Spare\n" : "") + "}\n{ "
            + (head.StartsWith("check", StringComparison.Ordinal) ? "" : $"if (n == 7) {{ {head} }} ") + "return n; }";
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Equal(head.StartsWith("check", StringComparison.Ordinal)
                ? Array.Empty<string>()
                : [$"TRULIC6001:this `if`-reject can be expressed as a precondition: `check n != 7 rejects {head[7..^1]}`"],
            result.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
    }

    public static IEnumerable<object[]> ForeignRows()
    {
        foreach (var record in new[] { false, true })
            foreach (var imported in new[] { false, true })
                foreach (var suffix in new[] { "", "(\"x\")", " { Foo: 1 }" })
                    yield return [record, imported, suffix];
    }

    [Fact]
    public void ForeignRowPopulation_IsTwelve() => Assert.Equal(12, ForeignRows().Count());

    [Theory]
    [MemberData(nameof(ForeignRows))]
    public void ForeignAliasRow_ReportsOwnerBeforePayload(bool record, bool imported, string suffix)
    {
        var declarations = record ? "shape Code { N: Integer\n check N > 0 rejects Worse }\n" : Alias;
        var expected = (imported ? "L." : "") + "Code.Worse" + suffix;
        var source = "module Test.Rows\n" + (imported ? "import Test.Lib as L\n" : declarations) + "error Fault { Bad }\n"
            + "pure F(n: Integer): Integer rejects Fault.Bad check n != 7 rejects Fault.Bad\n"
            + $"verify \"f\" {{ (1) == 1\n(7) rejects Fault.Bad\n(7) rejects {expected} }} {{ return n; }}";
        var modules = imported ? new[] { TrulicParser.Parse("module Test.Lib\n" + declarations), TrulicParser.Parse(source) } : new[] { TrulicParser.Parse(source) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var diagnostic = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
        Assert.Equal($"Rejection '{(imported ? "L." : "")}Code.Worse' belongs to 'Code', not to 'Fault.Bad', in function 'F'.", diagnostic.Message);
        Assert.Equal(source[..source.LastIndexOf(expected, StringComparison.Ordinal)].Count(c => c == '\n') + 1, diagnostic.Location.Line);
        Assert.Equal(13, diagnostic.Location.Column);
    }

    [Theory]
    [InlineData("Worse(\"x\")")]
    [InlineData("Code.Worse(\"x\")")]
    public void FunctionCheck_CannotSupplyAnAliasMessage(string head)
    {
        var source = "module Test.Messages\n" + Alias
            + $"pure F(n: Integer): Integer rejects Code.Worse check n != 7 rejects {head}\n"
            + "verify \"f\" { (1) == 1\n(7) rejects Code.Worse } { return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var diagnostic = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.RejectionMessageAsPayload, diagnostic.Code);
        Assert.Equal("'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload.", diagnostic.Message);
        var at = source.IndexOf("rejects " + head, StringComparison.Ordinal) + "rejects ".Length;
        Assert.Equal(source[..at].Count(c => c == '\n') + 1, diagnostic.Location.Line);
        Assert.Equal(at - source.LastIndexOf('\n', at), diagnostic.Location.Column);
    }

    [Theory]
    [InlineData("Mk(n)")]
    [InlineData("n.Mk()")]
    public void ForeignErrorCall_CannotBypassTheClause(string head)
    {
        var source = "module Test.ForeignCall\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure Mk(n: Integer): Other verify \"mk\" { (7) == Other.Spare } { return Other.Spare; }\n"
            + $"pure F(n: Integer): Integer rejects E check n != 7 rejects {head}\n"
            + "verify \"f\" { (1) == 1 } { return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(new[] { DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticCodes.DeadContractMember },
            errors.Select(d => d.Code));
    }

    [Theory]
    [InlineData("Mk(n)")]
    [InlineData("n.Mk()")]
    [InlineData("n")]
    public void NonErrorValue_CannotBypassTheClause(string head)
    {
        var source = "module Test.NonError\nerror E { Bad }\n"
            + "pure Mk(n: Integer): Integer verify \"mk\" { (7) == 7 } { return n; }\n"
            + "pure F(n: Integer): Integer rejects E\n"
            + (head == "n" ? "" : $"check n != 7 rejects {head}\n")
            + "verify \"f\" { (1) == 1 } { "
            + (head == "n" ? "if (n == 7) { reject n; } " : "") + "return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(new[] { DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticCodes.DeadContractMember },
            errors.Select(d => d.Code));
    }

    [Fact]
    public void RefusedBracedHead_HasNoPreconditionFinding()
    {
        var module = TrulicParser.Parse("module Test.Fix\n" + Alias
            + "pure F(n: Integer): Integer rejects Code.Worse verify \"f\" { (1) == 1\n(7) rejects Code.Worse } "
            + "{ if (n == 7) { reject Code.Worse {}; } return n; }");
        Assert.Empty(IfRejectPreconditionAnalyzer.Collect(module));
    }
}
