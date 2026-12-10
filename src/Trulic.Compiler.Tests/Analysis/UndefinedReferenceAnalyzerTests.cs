using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #391 — undefined function/value references are diagnosed during semantic
/// analysis (TRULIC2002),
/// with Damerau-Levenshtein "did you mean?" suggestions; unknown member calls
/// (not intrinsics, not UFCS-resolvable) are diagnosed instead of passing
/// through to uncompilable C#.
/// </summary>
public class UndefinedReferenceAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return UndefinedReferenceAnalyzer.Analyze(module, symbols);
    }

    // =========================================================================
    // Undefined function references
    // =========================================================================

    [Fact]
    public void UndefinedFunctionCall_ProducesTRULIC2002_WithSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return Clamps(x);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'Clamps'", error.Message);
        Assert.Contains("did you mean 'Clamp'?", error.Message);
        Assert.Equal(4, error.Location.Line);
        Assert.Equal(10, error.Location.Column);
    }

    [Fact]
    public void UndefinedFunctionCall_NoCloseName_NoSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(x: Integer): Integer {
              return Zzzzqqq(x);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Zzzzqqq'", error.Message);
        Assert.DoesNotContain("did you mean", error.Message);
    }

    [Fact]
    public void KnownFunctionCall_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return Clamp(x);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Theory]
    [InlineData("Integer(\"1\")")]
    [InlineData("List(1)")]
    [InlineData("Boolean(true)")]
    public void BareBuiltInTypeCall_ProducesTRULIC2002(string call)
    {
        var diags = Analyze($$"""
            module Test.Undef
            pure Use(): Integer {
              return {{call}};
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains(call[..call.IndexOf('(')], error.Message, StringComparison.Ordinal);
        Assert.Contains("built-in", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, error.Location.Line);
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void BuiltInShapedCallInPattern_IsNotAnEvaluatedConstructor()
    {
        var diags = Analyze("""
            module Test.Undef
            union Choice { Date(Value: Integer), Other }
            pure Use(value: Choice): Integer {
              return match value {
                Date(n) => n
                Other => 0
              };
            }
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void BareBuiltInCalls_AreFoundAcrossEvaluatedBinderRoutes()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Lambda(xs: List<Integer>): List<Integer> {
              return xs.map(x => Integer(x));
            }
            pure Match(flag: Boolean): Integer {
              return match flag {
                true => Integer(1)
                false => 0
              };
            }
            pure Table(flag: Boolean): Integer {
              return table (flag) {
                (true) => Integer(1)
                (_) => 0
              };
            }
            """);

        var errors = diags.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol).ToList();
        Assert.Equal(3, errors.Count);
        Assert.All(errors, error => Assert.Contains("'Integer'", error.Message, StringComparison.Ordinal));
        Assert.Equal([3, 7, 13], errors.Select(error => error.Location.Line));
    }

    [Theory]
    [InlineData("where", false)]
    [InlineData("input", false)]
    [InlineData("expected", false)]
    [InlineData("where", true)]
    [InlineData("input", true)]
    [InlineData("expected", true)]
    public void BareBuiltInCalls_ClaimsCrossPositionAndConstructorClassification(
        string position,
        bool supportedConstructor)
    {
        var type = supportedConstructor ? "Date" : "Integer";
        var parameter = supportedConstructor ? "d" : "n";
        var argument = supportedConstructor ? "\"2026-01-01\"" : "\"1\"";
        var call = $"{type}({argument})";
        var where = position == "where" ? $" where {call} == {parameter}" : "";
        var input = position == "input" ? call : parameter;
        var expected = position == "expected" ? call : parameter;
        var source = $$"""
            module Test.Undef
            pure Identity({{parameter}}: {{type}}): {{type}}
              verify "claim call" forall ({{parameter}}){{where}} {
                ({{input}}) == {{expected}}
              }
            { return {{parameter}}; }
            """;

        var errors = Analyze(source)
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol
                && d.Message.Contains("built-in type", StringComparison.Ordinal))
            .ToList();

        if (supportedConstructor)
        {
            Assert.Empty(errors);
            return;
        }

        var error = Assert.Single(errors);
        var offset = source.IndexOf(call, StringComparison.Ordinal);
        var before = source[..offset];
        Assert.Contains("'Integer'", error.Message, StringComparison.Ordinal);
        Assert.Equal(before.Count(c => c == '\n') + 1, error.Location.Line);
        Assert.Equal(offset - before.LastIndexOf('\n'), error.Location.Column);
    }

    /// <summary>
    /// A claim's scope contains only its bindings. An omitted parameter named
    /// <c>Integer</c> does not hide the built-in type constructor.
    /// </summary>
    [Theory]
    [InlineData("forall (n)", 1)]
    [InlineData("forall (n, Integer)", 0)]
    public void BareBuiltInCalls_ClaimsUseOnlyTheirBindings(
        string bindings,
        int expectedErrors)
    {
        var errors = Analyze($$"""
            module Test.Undef
            pure Use(Integer: Integer, n: Integer): Integer
              verify "claim scope" {{bindings}} {
                (n) == Integer()
              }
            { return n; }
            """)
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol
                && d.Message.Contains("built-in type", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(expectedErrors, errors.Count);
    }

    [Theory]
    [InlineData("where omitted > 0 { (listed) == listed }")]
    [InlineData("{ (listed) == omitted }")]
    public void FunctionClaim_OmittedParameter_IsTRULIC2184(string claimTail)
    {
        var source = $$"""
            module Test.Undef
            pure Use(omitted: Integer, listed: Integer): Integer
              verify "scope" forall (listed) {{claimTail}}
            { return listed; }
            """;
        var errors = Analyze(source);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2184");
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("omitted", error.Message, StringComparison.Ordinal);
        var offset = source.IndexOf("omitted", source.IndexOf("forall", StringComparison.Ordinal), StringComparison.Ordinal);
        var before = source[..offset];
        Assert.Equal((before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n')),
            (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void FunctionClaim_BareUnknownName_IsUndefinedSymbol()
    {
        var source = """
            module Test.Undef
            pure Use(listed: Integer): Integer
              verify "scope" forall (listed) { (listed) == typo }
            { return listed; }
            """;
        var errors = Analyze(source);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("typo", error.Message, StringComparison.Ordinal);
        var offset = source.IndexOf("typo", StringComparison.Ordinal);
        var before = source[..offset];
        Assert.Equal((before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n')),
            (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void FunctionClaim_InnerBindersDoNotReadSameNamedParameter()
    {
        var errors = Analyze("""
            module Test.Undef
            union Choice { Value(Number: Integer) }
            shape Holder { V: Integer }
            pure Use(k: Integer, xs: List<Integer>, c: Choice): Integer
              verify "lambda" forall (xs) { (xs.map(k => k * 0), 0) == 0 }
              verify "match" forall (c) { (c) == match c {
                Value(k) => k
                _ => 0
              } }
            { return k; }
            pure Keep(V: Integer, h: Holder): Holder
              verify "field" forall (h) { (h) is { V: 0 } }
            { return h; }
            """);

        Assert.DoesNotContain(errors, d => d.Code == "TRULIC2184");
    }

    [Theory]
    [InlineData("(h) is { V >= 0 }")]
    [InlineData("(h) is { V: > 0 }")]
    [InlineData("(h) is { V: 0 }")]
    [InlineData("(h) is { Amount: == amount }")]
    public void FunctionClaim_PredicateFieldsAreNotParameterReads(string row)
    {
        var diagnostics = Analyze($$"""
            module Test.PredicateScope
            shape Holder {
              V: Integer
              Amount: Integer
            }
            pure Keep(V: Integer, Amount: Integer, amount: Integer, h: Holder): Holder
              verify "field" forall (h, amount) { {{row}} }
            { return h; }
            """);

        Assert.DoesNotContain(diagnostics,
            d => d.Code is DiagnosticCodes.ForallParameterNotBound or DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// An <c>is { … }</c> item over a value reads its built-in members as a
    /// record's fields, everywhere in the item (#1353): <c>Length: &gt;= 2</c>
    /// as <c>Length: 2</c>, and <c>2 &lt;= Length</c> too. A record reads its
    /// declared fields only, and has no implicit <c>Text</c>.
    /// </summary>
    [Theory]
    [InlineData("Name", "Length: >= 2")]
    [InlineData("Name", "Value.Length: >= 2")]
    [InlineData("String", "Length >= 2")]
    [InlineData("String", "!(Length >= 2)")]
    [InlineData("String", "2 <= Length")]
    [InlineData("List<Integer>", "Distinct.Length: >= 1")]
    [InlineData("List<Integer>", "Distinct: { Length: >= 1 }")]
    [InlineData("List<Integer>", "Length >= Distinct.Length")]
    [InlineData("Bytes", "Reverse.Length: >= 1")]
    [InlineData("Date", "Year: >= 2026 && < 2100")]
    [InlineData("DayOfWeek", "Text: != \"\"")]
    [InlineData("Holder", "V: >= 0")]
    public void FunctionClaim_PredicateOverABuiltInValue_ReadsItsMembers(string type, string item)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.BuiltInSubject
            type Name: String
            shape Holder { V: Integer }
            pure Keep(v: {{type}}): {{type}}
              verify "member" forall (v) { (v) is { {{item}} } }
            { return v; }
            """)]).Diagnostics;

        // A claim alone leaves the happy path unverified; that is all it may report.
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
    }

    [Theory]
    [InlineData("Name", "Lenght: >= 2", "Lenght")]
    [InlineData("String", "Head: >= \"a\"", "Head")]
    [InlineData("Holder", "Length: >= 0", "Length")]
    [InlineData("String", "Text != \"\" && Length > 0 && Year", "Year")]
    public void FunctionClaim_PredicateOverAValue_StillRefusesAMemberItLacks(string type, string item, string name)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.BuiltInSubject
            type Name: String
            shape Holder { V: Integer }
            pure Keep(v: {{type}}): {{type}}
              verify "member" forall (v) { (v) is { {{item}} } }
            { return v; }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains($"'{name}'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A record has no implicit <c>Text</c> (#1353): its rendering is never
    /// what a row means, so <c>Text</c> is a field it declares or nothing.
    /// </summary>
    [Theory]
    [InlineData("Text: != \"\"")]
    [InlineData("Text != \"\"")]
    [InlineData("V >= 0 && Text != \"\"")]
    public void FunctionClaim_ARecordHasNoImplicitText(string item)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.BuiltInSubject
            shape Holder { V: Integer }
            pure Keep(v: Holder): Holder
              verify "member" forall (v) { (v) is { {{item}} } }
            { return v; }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Text'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A member spelled like a case of the union its slot asks for (#1353):
    /// the slot decides, as for any bare case (§3.5.1). The member is read
    /// where the slot takes no such case, the case where only the case fits,
    /// and two readings that both fit are refused (TRULIC2187).
    /// </summary>
    [Theory]
    [InlineData("Doc", "Kind: == Text", null)]
    [InlineData("Titled", "Kind: == Text", null)]
    [InlineData("Titled", "Text != \"\" && Kind == Text", null)]
    [InlineData("Titled", "Text: != \"\"", null)]
    [InlineData("Tagged", "Kind: == Text", DiagnosticCodes.SubjectMemberOrVariant)]
    [InlineData("Tagged", "Kind: == Markup.Text", null)]
    public void FunctionClaim_AMemberSpelledLikeACaseTakesItsSlotsReading(string type, string item, string? code)
    {
        var source = $$"""
            module Test.BuiltInSubject
            enum Markup {
              Text
              Html
            }
            shape Doc { Kind: Markup }
            shape Titled { Kind: Markup, Text: String }
            shape Tagged { Kind: Markup, Text: Markup }
            pure Keep(d: {{type}}): {{type}}
              verify "member" forall (d) { (d) is { {{item}} } }
            { return d; }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        if (code is null)
            Assert.Empty(errors);
        else
            Assert.Contains(errors, d => d.Code == code && d.Message.Contains("`Markup.Text`", StringComparison.Ordinal));
    }

    /// <summary>
    /// A comparison that reads the same member of the result on both sides
    /// proves nothing, so it is refused (#1353, TRULIC2188).
    /// </summary>
    [Theory]
    [InlineData("String", "Length == Length", true)]
    [InlineData("String", "Length: < Length", true)]
    [InlineData("Name", "Value.Length: >= Value.Length", true)]
    [InlineData("Titled", "Text: == Text", true)]
    [InlineData("Titled", "Text == Text.Trim", false)]
    [InlineData("String", "[1].all(Length => Length == Length)", false)]
    [InlineData("Titled", "Kind: == Text", false)]
    public void FunctionClaim_ASelfComparisonIsRefused(string type, string item, bool refused)
    {
        var source = $$"""
            module Test.BuiltInSubject
            type Name: String
            enum Markup {
              Text
              Html
            }
            shape Titled { Kind: Markup, Text: String }
            pure Keep(d: {{type}}): {{type}}
              verify "member" forall (d) { (d) is { {{item}} } }
            { return d; }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

        Assert.Equal(refused, diagnostics.Any(d => d.Code == DiagnosticCodes.SelfComparison));
    }

    [Theory]
    [InlineData("forall (h, amount)", 0)]
    [InlineData("forall (h)", 1)]
    public void FunctionClaim_TagArgumentsUseTheClaimScope(string bindings, int expected)
    {
        var diagnostics = Analyze($$"""
            module Test.TagScope
            tag Flag { V: Integer }
            shape Holder { V: Integer }
            pure Keep(amount: Integer, h: Holder): Holder
              verify "tag" {{bindings}} { (h) is h tagged [@Flag(V: amount)] }
            { return h; }
            """);

        Assert.Equal(expected, diagnostics.Count(d => d.Code == DiagnosticCodes.ForallParameterNotBound));
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void OmittedQualifiedHead_DoesNotAlsoReportUnknownMember()
    {
        var source = """
            module Test.Cascade
            shape Holder { V: Integer }
            pure Keep(omitted: Holder, listed: Holder): Holder
              verify "scope" forall (listed) { (listed) == omitted.V }
            { return listed; }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ForallParameterNotBound);
        Assert.DoesNotContain(diagnostics, d => d.Code == "TRULIC2123");
    }

    [Theory]
    [InlineData("{ (listed) == Omitted.V }", false)]
    [InlineData("where Omitted.V == listed { (listed) == listed }", true)]
    public void FunctionClaim_PascalCaseOmittedParameterUsesAQualifiedIdentifier(
        string claim, bool inWhere)
    {
        var source = $$"""
            module Test.QualifiedRead
            shape Holder { V: Integer }
            pure Keep(Omitted: Holder, listed: Holder): Holder
              verify "scope" forall (listed) {{claim}}
            { return listed; }
            """;
        var module = TrulicParser.Parse(source);
        var block = module.Declarations.OfType<FunctionDecl>().Single().ForallBlocks.Single();
        var expression = inWhere
            ? Assert.IsType<BinaryExpr>(block.Where).Left
            : block.Assertions.Single().Expected.EqualityValue;
        var qualified = Assert.IsType<QualifiedIdentifierExpr>(expression);
        Assert.Equal(["Omitted", "V"], qualified.Parts);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ForallParameterNotBound);
        var offset = source.IndexOf("Omitted.V", source.IndexOf("forall", StringComparison.Ordinal), StringComparison.Ordinal);
        var before = source[..offset];
        Assert.Equal((before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n')),
            (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    public static TheoryData<string, string> ForallReadCells()
    {
        var reads = new[] { "omitted", "omitted.V", "omitted(listed)" };
        var positions = new[]
        {
            "{ (__READ__) == listed }",
            "{ (listed) == __READ__ }",
            "where __READ__ == listed { (listed) == listed }",
            "{ (listed) is { V: __READ__ } }",
            "{ (listed) is { V == __READ__ } }",
            "{ (listed) == listed emits [Evt.Done(__READ__)] }",
            "{ (listed) is listed tagged [@Flag(V: __READ__)] }",
        };
        var data = new TheoryData<string, string>();
        foreach (var read in reads)
        foreach (var position in positions)
            data.Add(read, position.Replace("__READ__", read, StringComparison.Ordinal));
        return data;
    }

    [Fact]
    public void ForallReadGrid_HasEverySelectedCell() => Assert.Equal(21, ForallReadCells().Count);

    [Theory]
    [MemberData(nameof(ForallReadCells))]
    public void FunctionClaim_OmittedParameterReadSites_ReportExactlyOneDiagnostic(string read, string claim)
    {
        var source = $$"""
            module Test.ReadGrid
            tag Flag { V: Integer }
            union Evt { Done(V: Integer) }
            shape Holder { V: Integer }
            pure Keep(omitted: Holder, listed: Holder): Holder
              verify "scope" forall (listed) {{claim}}
            { return listed; }
            """;

        var diagnostic = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.ForallParameterNotBound);
        var offset = source.IndexOf(read, source.IndexOf("forall", StringComparison.Ordinal), StringComparison.Ordinal);
        var before = source[..offset];
        Assert.Equal((before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n')),
            (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("{ (omitted: 0, listed: listed, values: Map<Integer, Integer> { omitted: listed }) == true }")]
    [InlineData("where Map<Integer, Integer> { omitted: listed }.Length > 0 { (omitted: 0, listed: listed, values: values) == true }")]
    public void FunctionClaim_MapEntryKeyReadsAnOmittedParameter(string claim)
    {
        var diagnostics = Analyze($$"""
            module Test.MapKey
            pure Use(omitted: Integer, listed: Integer, values: Map<Integer, Integer>): Boolean
              verify "scope" forall (listed, values) {{claim}}
            { return true; }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ForallParameterNotBound);
    }

    [Theory]
    [InlineData("forall (k)")]
    [InlineData("forall (k: Decimal)")]
    public void FunctionClaim_ListedParameterIsInScope(string bindings)
    {
        var errors = Analyze($$"""
            module Test.Undef
            pure Use(k: Integer): Integer
              verify "scope" {{bindings}} { (k) == k }
            { return k; }
            """);

        Assert.DoesNotContain(errors, d => d.Code is "TRULIC2184" or DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void ForallParameterNotBound_IsANonOverridableBand2Error()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.ForallParameterNotBound));
    }

    [Fact]
    public void BuiltInShapedCallInClaimPattern_IsNotAnEvaluatedConstructor()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(n: Integer): Integer
              verify "claim pattern" forall (n) {
                (n) == match n {
                  Integer(value) => value
                  _ => 0
                }
              }
            { return n; }
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol
            && d.Message.Contains("built-in type", StringComparison.Ordinal));
    }

    /// <summary>A nested payload binder reads as a value in the body. Under
    /// D16 (#1241) a binder is lowercase, so it can no longer be spelled like
    /// a built-in type, and a PascalCase name there is a case.</summary>
    [Fact]
    public void NestedPatternBinder_IsAValueInTheBody()
    {
        var diags = Analyze("""
            module Test.Undef
            union Outer { Wrap(Inner: Inner) }
            union Inner { Value(Number: Integer) }
            pure Use(value: Outer): Integer {
              return match value {
                Wrap(Value(integer)) => integer
              };
            }
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NfdReference_ToNfcDeclaration_Resolves()
    {
        // #579: identifiers are NFC-normalized at lex time, so a function
        // declared with a precomposed "Caf\u00e9" (NFC) and referenced with the
        // decomposed spelling (NFD, e + combining U+0301 — editors differ)
        // is ONE symbol, not a baffling undefined-symbol error between two
        // visually identical names.
        var diags = Analyze("module Test.Undef\n"
            + "pure Caf\u00e9(raw: Integer): Integer { return raw; }\n"
            + "pure Use(x: Integer): Integer {\n"
            + "  return Cafe\u0301(x);\n"
            + "}\n");
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NfcReference_ToNfdDeclaration_Resolves()
    {
        // The mirror direction: declared NFD, referenced NFC.
        var diags = Analyze("module Test.Undef\n"
            + "pure Cafe\u0301(raw: Integer): Integer { return raw; }\n"
            + "pure Use(x: Integer): Integer {\n"
            + "  return Caf\u00e9(x);\n"
            + "}\n");
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void BareErrorVariantConstructorCall_NoDiagnostic()
    {
        // Alias checks construct rejection variants bare (`InvalidUserId(...)`),
        // so variant names must resolve as call targets.
        var diags = Analyze("""
            module Test.Undef
            error UserError { InvalidUserId(Reason: String) }
            type UserId: String
              check value.Length > 0 rejects InvalidUserId("User ID cannot be empty")
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    // =========================================================================
    // Undefined value references
    // =========================================================================

    [Fact]
    public void TypoedParameterReference_ProducesTRULIC2002_WithSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Double(total: Integer): Integer {
              return totall + totall;
            }
            """);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e =>
        {
            Assert.Contains("'totall'", e.Message);
            Assert.Contains("did you mean 'total'?", e.Message);
            Assert.Equal(3, e.Location.Line);
        });
    }

    [Fact]
    public void TypoedMemberAccessRoot_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            shape Order { Total: Decimal }
            pure Total(order: Order): Decimal {
              return orderr.Total;
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'orderr'", error.Message);
        Assert.Contains("did you mean 'order'?", error.Message);
    }

    [Fact]
    public void LetBindingAndLambdaParam_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Sum(items: List<Integer>): List<Integer> {
              let doubled = items.map(i => i + i);
              return doubled;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void MatchPatternBindings_InArmBodyAndGuard_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Outcome { Ok(Score: Integer), Failed(Reason: String) }
            pure Describe(o: Outcome): String {
              return match o {
                Ok(score) when score > 0 => "positive"
                Ok(score) => "zero"
                Failed(reason) => reason
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NamedRecordPatternBindings_InArmGuardAndBlockBody_NoDiagnostic()
    {
        // ADR-0013's named-record destructure binds payload values exactly as
        // the positional form does — `Rect { Width: w }` binds `w`. The binder
        // (ExpressionTypes.ArmBoundNames) has always known that; this analyzer
        // re-derived the bindings and handled only the positional form, so the
        // named form's bindings were invisible and every use raised a false
        // TRULIC2002 (#586).
        //
        // Both halves are load-bearing. The GUARD half always was: a two-field
        // variant CANNOT be destructured positionally (TRULIC2067), so the
        // named form is the only way to guard over its payload. The BODY half
        // reaches the walk through `WalkStatement` whichever shape it takes —
        // a block, or an expression the parser wraps in an ExprStatement
        // (#594, probes/594-expression-shaped-arm-body). The bodies below stay
        // BLOCKS, and either shape reports an unbound `w` / `h` / `r`.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Rect(Width: Integer, Height: Integer) }
            pure Describe(s: Shape): Integer {
              match s {
                Rect { Width: w, Height: h } when h > w => {
                  return h - w;
                }
                Rect { Width: w, Height: h } => {
                  return w * h;
                }
                Circle { Radius: r } => {
                  return r;
                }
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TableRowPatternBindings_InRowResult_NoDiagnostic()
    {
        // A `table` row destructures with the same pattern grammar a match arm
        // uses, and the emitted switch binds the payload identically — but the
        // analyzer's TableExpr case skipped row-pattern bindings outright, on
        // the stated assumption that "row patterns are literals / comparison
        // predicates over the inputs, not value references". Variant
        // destructuring falsifies that, so `r` raised a false TRULIC2002 and
        // analysis alone blocked a feature codegen handles correctly (#586).
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Rect(Width: Integer, Height: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r * 2
                (Circle(r), false) => r
                (Rect { Width: w, Height: h }, _) => w * h
                (_, _) => 0
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UndefinedName_InTableRowResult_StillProducesTRULIC2002()
    {
        // Widening the row scope to the pattern's bindings must not switch the
        // row-result check off: a name no column pattern bound is still
        // undefined, and each column contributes only its own bindings.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r + depth
                (_, _) => 0
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'depth'", error.Message);
        Assert.Equal(5, error.Location.Line);
        Assert.Equal(30, error.Location.Column);
    }

    [Fact]
    public void TableRowBinding_DoesNotLeakIntoAnotherRow()
    {
        // Row scopes are per-row: `r` bound by row 1's pattern must not make
        // row 2's use of `r` resolve. Without this the fix would trade a false
        // negative for a false positive-free-but-wrong scope.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r
                (Point, false) => r
                (_, _) => 0
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'r'", error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void UndefinedName_InNamedRecordArmGuard_StillProducesTRULIC2002()
    {
        // The fix must widen the arm scope to the pattern's bindings, not switch
        // the guard off: a name the pattern did not bind is still undefined.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Rect(Width: Integer, Height: Integer) }
            pure Describe(s: Shape): String {
              return match s {
                Rect { Width: w, Height: _ } when depth > w => "deep"
                _ => "flat"
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'depth'", error.Message);
        Assert.Equal(5, error.Location.Line);
        Assert.Equal(39, error.Location.Column);
    }

    /// <summary>
    /// A lowercase name at the top of an arm binds the whole value (#1241,
    /// D16), so a guard or body that reads it reads that value, in the guard
    /// and in the body. Before D16 a bare name was a variant, it bound nothing
    /// and each reference was TRULIC2002 (#611).
    /// </summary>
    [Theory]
    [InlineData("n: Integer", "n", "m when m > 0 => m\n    _ => 0")]
    [InlineData("s: Shape", "s", "Point => 0\n    other when other == other => 1\n    _ => 0")]
    [InlineData("s: Shape", "s", "Point => 0\n    blk => {\n      return 1;\n    }")]
    public void ALowercaseArmPatternAtTheTop_Binds_ItsReferencesResolve(
        string parameter, string subject, string arms)
    {
        var diags = Analyze($$"""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure A({{parameter}}): Integer {
              return match {{subject}} {
                {{arms}}
              };
            }
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>The error half: a name the pattern does not bind is still
    /// undefined beside a binding arm.</summary>
    [Fact]
    public void ANameNoArmBinds_IsStillTRULIC2002_BesideABindingArm()
    {
        var diags = Analyze("""
            module Test.Undef
            pure A(n: Integer): Integer {
              return match n {
                m when m > 0 => k
                _ => 0
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.StartsWith("Value 'k' is not defined", error.Message, StringComparison.Ordinal);
        Assert.Equal((4, 21), (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// The silence side of the same fix. A bare variant arm, a destructured
    /// payload in either spelling, and nested payload positions all keep the
    /// names they bind, and the body reads only real names.
    /// </summary>
    [Theory]
    [InlineData("a bare variant arm reading the subject", "Point => s\n    Circle(r) => s")]
    [InlineData("a positional payload", "Circle(r) when r > 0 => Shape.Circle(r)\n    _ => s")]
    [InlineData("a named-record payload", "Circle { Radius: r } => Shape.Circle(r)\n    _ => s")]
    [InlineData("a union-qualified bare variant", "Shape.Point => s\n    _ => s")]
    public void BareVariantAndPayloadBindings_StayBound_NoDiagnostic(string form, string arms)
    {
        Assert.NotEmpty(form);
        var diags = Analyze($$"""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure A(s: Shape): Shape {
              return match s {
                {{arms}}
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// Nested patterns: a payload position binds its identifier at any depth, in
    /// both spellings and through <c>Some</c>, and a lowercase name at the top
    /// of the arm binds the whole value (#1241, D16), while a reference no
    /// pattern binds is still TRULIC2002.
    /// </summary>
    [Fact]
    public void NestedPayloadBindings_StayBound_AndATopLevelNameBinds()
    {
        var diags = Analyze("""
            module Test.Undef
            union Box { Full(X: Integer), Empty }
            union Holder { Holds(Slot: Box), Maybe(Slot: Option<Box>), Nothing }
            pure A(h: Holder): Integer {
              return match h {
                Holds(Full(r)) => r
                Holds { Slot: Full { X: q } } => q
                Maybe(Some(Full(p))) => p
                Nothing => 0
                whole => missing
              };
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Value 'missing' is not defined", error.Message);
        Assert.Equal((10, 14), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void CapabilityReference_InContextualFunction_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            shape Stamp { At: Instant }
            contextual MakeStamp(): Stamp
              using [Moment]
            {
              return Stamp { At: Moment };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UndefinedValue_InFunctionCheckClause_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            error Limits { TooBig }
            pure Guard(amount: Integer): Integer
              check amuont > 0 rejects Limits.TooBig
            { return amount; }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'amuont'", error.Message);
        Assert.Contains("did you mean 'amount'?", error.Message);
        Assert.Equal(4, error.Location.Line);
    }

    // =========================================================================
    // Shape / entity scopes: checks, transitions
    // =========================================================================

    [Fact]
    public void ShapeCheck_FieldReferences_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            error Bad { Negative }
            shape Account {
              Balance: Decimal
              check Balance >= 0.0 rejects Bad.Negative
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TransitionCheck_FieldParamAndCapabilityReferences_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Status { Draft, Paid }
            error PayError { Wrong(Expected: Decimal, Received: Decimal) }
            shape Order {
              Status: Status
              Total: Decimal
              At: Option<Instant>
              transitions on Status {
                using [Moment]
                Pay(amount: Decimal) {
                  Draft => Paid
                    check amount == Total rejects PayError.Wrong(Total, amount)
                    with { At: Some(Moment) }
                }
              }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TransitionCheck_TypoedFieldReference_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            union Status { Draft, Paid }
            error PayError { Wrong }
            shape Order {
              Status: Status
              Total: Decimal
              transitions on Status {
                Pay(amount: Decimal) {
                  Draft => Paid
                    check amount == Totall rejects PayError.Wrong
                }
              }
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Totall'", error.Message);
        Assert.Contains("did you mean 'Total'?", error.Message);
        Assert.Equal(10, error.Location.Line);
    }

    // =========================================================================
    // Transition target payloads (#979)
    // =========================================================================

    /// <summary>The transition scope, spelled once for every target-payload case
    /// below. The block carries a capability, the entry a parameter, and the host
    /// a field, so one module crosses every source the arrow binds.</summary>
    private static string TargetModule(string target) => $$"""
        module Test.Undef
        union St {
          Draft
          Cancelled(Reason: String)
        }
        error Bad { Nope }
        pure Describe(text: String): String { return text; }
        pure Summarize(o: Order): String { return o.Note; }
        shape Order {
          Status: St
          Note: String
          transitions on Status {
            using [Moment]
            Cancel(reason: String) {
              Draft => {{target}}
            }
          }
        }
        """;

    [Fact]
    public void TransitionTargetPayload_UndefinedValue_ProducesTRULIC2002()
    {
        var diags = Analyze(TargetModule("Cancelled(reasn)"));
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal("Value 'reasn' is not defined; did you mean 'reason'?", error.Message);
        Assert.Equal(15, error.Location.Line);
        Assert.Equal(26, error.Location.Column);
    }

    [Fact]
    public void TransitionTargetPayload_UndefinedFunction_ProducesTRULIC2002()
    {
        var diags = Analyze(TargetModule("Cancelled(Describ(reason))"));
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Function 'Describ' is not defined; did you mean 'Describe'?", error.Message);
        Assert.Equal(15, error.Location.Line);
        Assert.Equal(26, error.Location.Column);
    }

    [Fact]
    public void TransitionTargetPayload_UndefinedQualifiedHead_ProducesTRULIC2002()
    {
        var diags = Analyze(TargetModule("Cancelled(Nonsense.Label)"));
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("Qualified name 'Nonsense.Label' is not defined", error.Message);
        Assert.Equal(15, error.Location.Line);
        Assert.Equal(26, error.Location.Column);
    }

    [Fact]
    public void TransitionTargetPayload_UndefinedValueUnderANestedBinder_ProducesTRULIC2002()
    {
        var diags = Analyze(TargetModule("""
            Cancelled(match Status {
                    Draft => reasn
                    Cancelled(r) => r
                  })
            """));
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Value 'reasn' is not defined; did you mean 'reason'?", error.Message);
        Assert.Equal(16, error.Location.Line);
    }

    [Fact]
    public void TransitionTargetPayload_QualifiedVariantCall_IsWalked()
    {
        var diags = Analyze(TargetModule("St.Cancelled(reasn)"));
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Value 'reasn' is not defined; did you mean 'reason'?", error.Message);
        Assert.Equal(15, error.Location.Line);
        Assert.Equal(29, error.Location.Column);
    }

    [Fact]
    public void TransitionTargetPayload_EveryNameTheArrowBinds_NoDiagnostic()
    {
        foreach (var payload in new[]
                 { "reason", "Note", "self.Note", "Describe(reason)", "Moment", "\"fixed\"" })
        {
            var diags = Analyze(TargetModule($"Cancelled({payload})"));
            Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        }
    }

    [Fact]
    public void TransitionTargetPayload_NestedBinderBindsItsPayload_NoDiagnostic()
    {
        var diags = Analyze(TargetModule("""
            Cancelled(match Status {
                    Draft => reason
                    Cancelled(r) => r
                  })
            """));
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// The target's HEAD names a state, and TRULIC2006 / TRULIC2066 own it. A
    /// walk that validated the head too would report one typo twice, in two
    /// vocabularies.
    /// </summary>
    [Fact]
    public void TransitionTargetHead_UnknownVariant_IsNotAValueReference()
    {
        var diags = Analyze(TargetModule("Cancelld(reason)"));
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// The emitted entry method takes the host as a parameter named <c>self</c>,
    /// so <c>self.&lt;field&gt;</c> is a READ that lowers in every arrow
    /// position. The scope carried the bare field names only, which made the
    /// written-out receiver a false refusal — in the guard as well as in the
    /// payload. Both answer the same way now, so one spelling does not get two
    /// verdicts inside one arrow.
    /// </summary>
    [Fact]
    public void TransitionArrow_SelfQualifiedField_IsAdmittedInEveryPosition()
    {
        Assert.DoesNotContain(
            Analyze(TargetModule("Cancelled(self.Note)")),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);

        Assert.DoesNotContain(
            Analyze(TargetModule("""
                Cancelled(reason)
                        check self.Note == reason rejects Bad.Nope
                        with { Note: self.Note }
                """)),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// The receiver is not a VALUE. <c>self.&lt;field&gt;</c> is a read the
    /// emitter lowers; <c>self</c> alone reaches no slot with a type for it, so
    /// <c>St.Cancelled(self)</c> is CS1503 and <c>check self == self</c> is
    /// CS0019. Admitting the read must not admit the receiver, and every arrow
    /// position answers the same way.
    /// <para>
    /// <c>self</c> is not WRITABLE either, and there the language says nothing:
    /// a <c>with</c> update reads its path as field names that no walk
    /// validates, so <c>with { self.Note: … }</c> passes the check and Roslyn
    /// refuses the emitted update
    /// (<c>probes/994-transition-self-path-with-update</c>).
    /// </para>
    /// </summary>
    [Fact]
    public void TransitionArrow_BareSelf_IsRefusedInEveryPosition()
    {
        var payload = Assert.Single(
            Analyze(TargetModule("Cancelled(self)")),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Value 'self' is not defined", payload.Message);

        var guardAndUpdate = Analyze(TargetModule("""
            Cancelled(reason)
                    check self == reason rejects Bad.Nope
                    with { Note: self }
            """))
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol)
            .ToList();
        Assert.Equal(2, guardAndUpdate.Count);
        Assert.All(guardAndUpdate, d => Assert.Equal("Value 'self' is not defined", d.Message));
    }

    /// <summary>
    /// What may follow <c>self.</c> is a question about the HOST TYPE, and
    /// <c>UfcsRewriter.MembersResolvingOn</c> owns it: the host's fields, plus
    /// every function the UFCS spelling lowers (#658). Author source puts other
    /// things after the dot, and each of those emits the receiver verbatim into
    /// a class with no such member. They keep their head, and the walk's
    /// ordinary rule answers them
    /// (<c>probes/994-transition-self-path-names-a-parameter</c>).
    /// <para>
    /// <c>SelfReceiverMemberAgreementTests</c> crosses the admitted set against
    /// what the emitted C# compiles; this theory pins the REFUSED half at the
    /// diagnostic, in each of the three arrow positions.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(
        "a transition parameter", "self.reason",
        "'reason' is in scope here, but it is not a member of 'Order'; "
        + "write 'reason' without the receiver")]
    [InlineData(
        "a capability", "self.Moment",
        "'Moment' is in scope here, but it is not a member of 'Order'; "
        + "write 'Moment' without the receiver")]
    [InlineData(
        "a function whose first parameter is not the host", "self.Describe(reason)",
        "'Describe' is a function, but the receiver does not reach it: 'Describe' on a "
        + "'Order' is not a call its emitted form accepts")]
    [InlineData(
        "a name that resolves to nothing", "self.Extra",
        "'Extra' is not a member of 'Order'")]
    public void TransitionArrow_SelfPathThatNoMemberAnswers_IsRefusedInEveryPosition(
        string form, string path, string expected)
    {
        Assert.NotEmpty(form);

        var payload = Assert.Single(
            Analyze(TargetModule($"Cancelled({path})")),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(expected, payload.Message);

        var guardAndUpdate = Analyze(TargetModule($$"""
            Cancelled(reason)
                    check {{path}} == reason rejects Bad.Nope
                    with { Note: {{path}} }
            """))
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol)
            .ToList();
        Assert.Equal(2, guardAndUpdate.Count);
        Assert.All(guardAndUpdate, d => Assert.Equal(expected, d.Message));
    }

    /// <summary>
    /// The admitted half. A function whose first parameter takes the host is the
    /// UFCS spelling the rewriter lowers, so <c>self.Summarize()</c> is a call
    /// the arrow makes and not a name that resolves to nothing. Refusing it was
    /// the defect three rounds of hand-written predicates each reproduced from a
    /// different direction.
    /// </summary>
    [Fact]
    public void TransitionArrow_SelfPathThatNamesAHostFirstFunction_IsAdmitted()
    {
        Assert.DoesNotContain(
            Analyze(TargetModule("Cancelled(self.Summarize())")),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);

        Assert.DoesNotContain(
            Analyze(TargetModule("""
                Cancelled(reason)
                        check self.Summarize() == reason rejects Bad.Nope
                        with { Note: self.Summarize() }
                """)),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    /// <summary>
    /// A member a transition parameter shadows is withheld, in every arrow
    /// position. The walk keeps the host's answer, but a second owner does not:
    /// <c>Binding.ExpressionTypes.PeelValueAccess</c> peels the receiver to the
    /// bare name and resolves it through the arrow's scope, where the parameter
    /// has won — so admitting the spelling would ship a program whose equality
    /// rule reads one type and whose emitter reads another. Withholding keeps
    /// the base's answer
    /// (<c>probes/994-transition-self-path-shadowed-by-a-parameter</c>).
    /// </summary>
    [Fact]
    public void TransitionArrow_SelfPathAParameterShadows_IsWithheld()
    {
        const string shadowed = """
            module Test.Undef
            union St { Draft, Paid }
            error Bad { Nope }
            shape Order {
              Status: St
              Count: Integer
              transitions on Status {
                Cancel(Count: String) {
                  Draft => Paid
                    check self.Count == 1 rejects Bad.Nope
                    with { Count: self.Count }
                }
              }
            }
            """;

        var errors = Analyze(shadowed)
            .Where(d => d.Code == DiagnosticCodes.UndefinedSymbol)
            .ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, d => Assert.Equal(
            "'Count' is a member of 'Order', but this transition declares 'Count' of its own, "
            + "and the receiver cannot reach the member while the name is taken",
            d.Message));
    }

    /// <summary>
    /// A FIELD is not callable, so <c>self.Note()</c> is the receiver used as
    /// something the host does not carry. The kinds
    /// <c>UfcsRewriter.MembersResolvingOn</c> returns are what tells the two
    /// positions apart; membership alone would pass this and reach CS1955.
    /// </summary>
    [Fact]
    public void TransitionArrow_FieldOfTheHostAsACallTarget_IsRefused()
    {
        var error = Assert.Single(
            Analyze(TargetModule("Cancelled(self.Note())")),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("'Note' is a field of 'Order', not a function", error.Message);
    }

    // =========================================================================
    // Statement-shaped match arm bodies (#594)
    // =========================================================================

    /// <summary>
    /// #594's own position, which no transition reaches: a function body whose
    /// <c>match</c> arms are expressions. <c>ParseMatchArmBody</c> wraps each in
    /// an <c>ExprStatement</c>, so the walk reads them through
    /// <c>WalkStatement</c>.
    /// </summary>
    [Fact]
    public void ExpressionShapedArmBody_UndefinedValue_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure A(s: Shape): Integer {
              return match s {
                Point => zzzUndefinedInArmBody
                Circle(r) => r
              };
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal("Value 'zzzUndefinedInArmBody' is not defined", error.Message);
        Assert.Equal(5, error.Location.Line);
        Assert.Equal(14, error.Location.Column);
    }

    /// <summary>
    /// The silence corpus for the same widening. Undefined-reference checking is
    /// now ON for an expression-shaped arm at every position the analyzer reads,
    /// so each binder form that can stand over such an arm needs a cell: a
    /// payload binding, an enclosing <c>let</c>, a lambda parameter, a table-row
    /// binding, and a guard. A scope this walk fails to thread reports a false
    /// TRULIC2002 on legal code, which is the direction that costs the author.
    /// </summary>
    [Theory]
    [InlineData("an arm payload binding", "match s {\n    Point => 0\n    Circle(r) => r\n  }")]
    [InlineData("an enclosing let", "match s {\n    Point => n\n    Circle(r) => r\n  }")]
    [InlineData(
        "a lambda parameter",
        "[1].map(x => match s {\n    Point => x\n    Circle(r) => r\n  }).Head")]
    [InlineData(
        "a guard over a binding",
        "match s {\n    Circle(r) when r > n => r\n    _ => n\n  }")]
    [InlineData("a table row binding", "table (s) {\n    (Circle(r)) => r\n    (_) => n\n  }")]
    public void ExpressionShapedArmBody_UnderEveryBinder_NoDiagnostic(string form, string body)
    {
        Assert.NotEmpty(form);
        var diags = Analyze($$"""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure A(s: Shape): Integer {
              let n: Integer = 1;
              return {{body}};
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    // =========================================================================
    // Fact scopes
    // =========================================================================
    //
    // Re-expressed from projection handlers (#744, D5): a fact binds its
    // variant under the name it writes, and reads the shape's fields by name.
    // Retired with the implicit `state` (#744, D5): ProjectionInit_State_
    // ProducesTRULIC2002_NamingTheInitBlock, ProjectionInit_StateInsideALambda_
    // ProducesTRULIC2002, ProjectionInit_ArmBindingNamedState_NoDiagnostic,
    // ProjectionInit_LambdaParameterNamedState_NoDiagnostic and
    // ProjectionHandler_StateInEveryPosition_NoDiagnostic (#619). A block's
    // `init { … }` and its facts have no accumulator to refuse or bind.

    [Fact]
    public void Fact_FieldAndBinding_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Evt { Bump(By: Integer) }
            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                Evt {
                  Bump evt: _ => with { Count: Count + evt.By }
                }
              }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void Fact_TypoedBinding_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            union Evt { Bump(By: Integer) }
            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                Evt {
                  Bump evt: _ => with { Count: Count + evnt.By }
                }
              }
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'evnt'", error.Message);
        Assert.Contains("did you mean 'evt'?", error.Message);
    }

    // =========================================================================
    // Unknown member calls
    // =========================================================================

    [Fact]
    public void LinqStyleMemberCall_ProducesTRULIC2002_WithIntrinsicSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Names(items: List<String>): List<String> {
              return items.Select(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Select'", error.Message);
        Assert.Contains("did you mean 'map'?", error.Message);
        Assert.Equal(3, error.Location.Line);
    }

    [Theory]
    [InlineData("Where", "filter")]
    [InlineData("Aggregate", "fold")]
    [InlineData("First", "Head")]
    [InlineData("OrderBy", "sort")]
    public void KnownLinqSynonyms_SuggestTheTrulicIntrinsic(string linqName, string intrinsic)
    {
        var diags = Analyze($$"""
            module Test.Undef
            pure Use(items: List<String>): List<String> {
              return items.{{linqName}}(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains($"'{linqName}'", error.Message);
        Assert.Contains($"did you mean '{intrinsic}'?", error.Message);
    }

    /// <summary>
    /// Every host spelling that <c>IntrinsicCallPolicy.HostSpelling</c> maps,
    /// read back through the analyzer, and the two <c>Equals</c> calls it must
    /// not map: an equality that does not ignore case is <c>==</c> (#792).
    /// </summary>
    [Fact]
    public void EveryHostSpelling_SuggestsItsTrulicMember()
    {
        var mapped = new (string Call, string Member)[]
        {
            ("Select(i => i)", "map"),
            ("Where(i => true)", "filter"),
            ("Aggregate(i => i)", "fold"),
            ("First()", "Head"),
            ("FirstOrDefault()", "FirstOrNone"),
            ("OrderBy(i => i)", "sort"),
            ("Count()", "Length"),
            ("Append(\"a\")", "add"),
            ("Sum(i => 1)", "sum"),
            ("Min(i => 1)", "min"),
            ("MinBy(i => 1)", "min"),
            ("Max(i => 1)", "max"),
            ("MaxBy(i => 1)", "max"),
            ("Replace(\"a\", \"b\")", "replace"),
            ("Replace(\"a\", \"b\", StringComparison.Ordinal)", "replace"),
            ("Join(\",\")", "join"),
            ("EqualsIgnoreCase(\"a\")", "equalsIgnoringCase"),
            ("Equals(\"a\", StringComparison.OrdinalIgnoreCase)", "equalsIgnoringCase"),
        };
        Assert.Equal(18, mapped.Length);
        foreach (var (call, member) in mapped)
        {
            var name = call[..call.IndexOf('(')];
            Assert.Equal(
                $"Member call '{name}' is not a Trulic intrinsic or a known function; did you mean '{member}'?",
                MemberCallError(call).Message);
        }

        foreach (var call in new[] { "Equals(\"a\")", "Equals(\"a\", StringComparison.Ordinal)" })
            Assert.DoesNotContain("equalsIgnoringCase", MemberCallError(call).Message);

        // A host spelling that does another job names no member, not even the
        // one edit distance would offer: `replace` is ordinal and
        // case-sensitive, and `join` concatenates text.
        var otherJobs = new[]
        {
            "Replace(\"a\", \"b\", StringComparison.OrdinalIgnoreCase)",
            "Replace(\"a\", \"b\", StringComparison.CurrentCulture)",
            "Replace(\"a\", \"b\", StringComparison.InvariantCultureIgnoreCase)",
            "Replace(\"a\", \"b\", true, CultureInfo.InvariantCulture)",
            "Join(items, a => a, b => b, a => b => a)",
            "Join(others, OuterKey, InnerKey, Project)",
        };
        foreach (var call in otherJobs)
        {
            var name = call[..call.IndexOf('(')];
            Assert.Equal(
                $"Member call '{name}' is not a Trulic intrinsic or a known function",
                MemberCallError(call).Message);
        }
    }

    /// <summary>The host's static <c>string.Join</c> reads its head <c>string</c>
    /// as an unknown value, so it is a member call and names <c>join</c>.</summary>
    [Fact]
    public void AStaticStringJoin_SuggestsTheJoinMember()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(items: List<String>): String {
              return string.Join(",", items);
            }
            """);
        var join = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol
            && d.Message.StartsWith("Member call", StringComparison.Ordinal));
        Assert.Equal("Member call 'Join' is not a Trulic intrinsic or a known function; did you mean 'join'?", join.Message);
        Assert.Equal((3, 10), (join.Location.Line, join.Location.Column));
    }

    private static Diagnostic MemberCallError(string call)
    {
        var name = call[..call.IndexOf('(')];
        var diags = Analyze($$"""
            module Test.Undef
            pure Use(items: List<String>): Boolean {
              return items.{{call}};
            }
            """);
        return Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol
            && d.Message.StartsWith($"Member call '{name}'", StringComparison.Ordinal));
    }

    [Fact]
    public void TypoedIntrinsicMemberCall_SuggestsByEditDistance()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(items: List<String>): List<String> {
              return items.mapp(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'mapp'", error.Message);
        Assert.Contains("did you mean 'map'?", error.Message);
    }

    [Fact]
    public void IntrinsicMemberCall_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(items: List<Integer>): List<Integer> {
              return items.filter(i => i > 0).map(i => i + 1);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UfcsMemberCall_ToKnownFunction_NoDiagnostic()
    {
        // UFCS lowering may fail to type the receiver, leaving the member call
        // in place — a member name that resolves to a known function is not an
        // unknown member.
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer, lo: Integer, hi: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return x.Clamp(0, 10);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void QualifiedConstructorCall_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(): Zone {
              return Zone.Of("UTC");
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void PropertyStyleMemberAccess_NoDiagnostic()
    {
        // `.Length` is a property access, not a call — member names are only
        // validated in call position.
        var diags = Analyze("""
            module Test.Undef
            pure Count(items: List<Integer>): Integer {
              return items.Length;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    // =========================================================================
    // All errors reported / full pipeline
    // =========================================================================

    [Fact]
    public void MultipleUndefinedReferences_AllReported()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(total: Integer): Integer {
              let a = Clamps(total);
              let b = totall;
              return a + b + missing;
            }
            """);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol).ToList();
        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("'Clamps'") && e.Location.Line == 4);
        Assert.Contains(errors, e => e.Message.Contains("'totall'") && e.Location.Line == 5);
        Assert.Contains(errors, e => e.Message.Contains("'missing'") && e.Location.Line == 6);
    }

    [Fact]
    public void UndefinedReference_SurfacedBySemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Undef
            pure Use(x: Integer): Integer {
              return Clamps(x);
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.UndefinedSymbol &&
            d.Message.Contains("'Clamps'") &&
            d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ImportedFunction_NoDiagnostic()
    {
        var shared = TrulicParser.Parse("""
            module Test.Shared
            pure Clamp(raw: Integer): Integer { return raw; }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer
            import Test.Shared
            pure Use(x: Integer): Integer {
              return Clamp(x);
            }
            """);
        var result = SemanticAnalyzer.Analyze([shared, consumer]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void ClosedVerifyRows_StaySilent()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            { return n + n; }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Theory]
    [InlineData("n")]
    [InlineData("if (true) { n } else { 0 }")]
    [InlineData("[n].Head.Value")]
    public void ConstructExpectation_CannotReadAFunctionParameter(string value)
    {
        var source = $$"""
            module Test.Undef
            shape Holder {
              V: Integer
            }
            pure Make(n: Integer): Holder
              verify "row" { (1) == Holder { V: {{value}} } }
            { return Holder { V: n }; }
            """;
        var diagnostics = Analyze(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Value 'n' is not defined", diagnostic.Message);
        Assert.Equal(6, diagnostic.Location.Line);
        Assert.Equal(source.Split('\n')[5].IndexOf(value, StringComparison.Ordinal)
            + value.IndexOf('n', StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    public static TheoryData<string, string, int, int> ClosedRootValueCells()
    {
        var roots = new Dictionary<string, string>
        {
            ["verify input"] = "pure F(n: Integer): Integer verify \"row\" { ({v}) == 1 } { return n; }",
            ["equality expectation"] = "pure F(n: Integer): Integer verify \"row\" { (1) == {v} } { return n; }",
            ["construct expectation"] = "pure F(n: Integer): Holder verify \"row\" { (1) == Holder { V: {v} } } { return Holder { V: n }; }",
            ["field expectation"] = "pure F(n: Integer): Holder verify \"row\" { (1) is { V: {v} } } { return Holder { V: n }; }",
            ["subject predicate"] = "pure F(n: Integer): Holder verify \"row\" { (1) is { V > {v} && V < 10 } } { return Holder { V: n }; }",
            ["example value"] = "shape Other {\n  V: Integer\n  example E {\n    V: {v}\n  }\n}",
            ["tag argument"] = "shape Tagged { @Flag(V: {v}) V: Integer }",
        };
        var data = new TheoryData<string, string, int, int>();
        foreach (var root in roots)
        foreach (var value in new[] { "unboundNumber", "Some(unboundNumber).Value", "if (true) { unboundNumber } else { 0 }" })
        {
            var before = root.Value[..root.Value.IndexOf("{v}", StringComparison.Ordinal)];
            data.Add(root.Key, root.Value.Replace("{v}", value, StringComparison.Ordinal),
                5 + before.Count(character => character == '\n'),
                before[(before.LastIndexOf('\n') + 1)..].Length + value.IndexOf("unboundNumber", StringComparison.Ordinal) + 1);
        }
        return data;
    }

    [Fact]
    public void TheClosedRootValueSubcube_HasEverySelectedCell() => Assert.Equal(21, ClosedRootValueCells().Count);

    [Theory]
    [MemberData(nameof(ClosedRootValueCells))]
    public void ClosedRoots_DoNotInheritUnrelatedValueBindings(string position, string body, int line, int column)
    {
        _ = position;
        var source = $$"""
            module Test.Scope
            tag Flag { V: Integer }
            shape Holder { V: Integer }
            pure Bound(unboundNumber: Integer): Integer { return unboundNumber; }
            {{body}}
            """;
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Value 'unboundNumber' is not defined", diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
        Assert.Equal(column, diagnostic.Location.Column);
    }

    [Fact]
    public void AQualifiedParameterInAnExpectation_IsNotAModuleHead()
    {
        var source = """
            module Test.Scope
            shape Holder { V: Integer }
            pure Make(EnclosingParameter: Holder): Holder
              verify "row" { (Holder { V: 1 }) == Holder { V: EnclosingParameter.V } }
            { return EnclosingParameter; }
            """;
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Qualified name 'EnclosingParameter.V' is not defined: 'EnclosingParameter' names no binding, field, type, function, variant, or import", diagnostic.Message);
        Assert.Equal(4, diagnostic.Location.Line);
        Assert.Equal(source.Split('\n')[3].IndexOf("EnclosingParameter.V", StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    [Fact]
    public void PredicateFields_RetainTheirTypeBeforeAndAfterTheRewriteAndRooting()
    {
        var original = TrulicParser.Parse("""
            module Test.FieldScope
            type Label: String
            type Marked: Label
            shape Holder { V: Marked }
            pure Make(V: String): Holder
              verify "field" { ("a") is { V.contains("a") } }
            { return Holder { V: Marked(V) }; }
            """);
        foreach (var candidateModule in new[] { original, UfcsRewriter.RewriteModule(original, allModules: [original]) })
        {
            var candidateRoot = Assert.Single(Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(candidateModule),
                candidate => candidate.PredicateSubject is not null);
            Assert.Equal("Holder", candidateRoot.PredicateSubject!.Name);
            var candidateAnalysis = ModuleAnalysis.Build(candidateModule, [candidateModule]);
            var site = Assert.Single(Trulic.Compiler.Analysis.Binding.BoundSites.Collect(
                candidateRoot, candidateAnalysis, node => node is CallExpr));
            Assert.Equal("Marked", site.Types["V"].Name);
        }
        var rewritten = UfcsRewriter.RewriteModule(original, allModules: [original]);
        var analysis = ModuleAnalysis.Build(rewritten, [rewritten]);
        var root = Assert.Single(
            Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(rewritten),
            candidate => candidate.PredicateSubject is not null);
        var fields = Trulic.Compiler.Analysis.Binding.SubjectMemberBindings.FieldTypes(
            root.PredicateSubject, analysis);
        var bindings = Trulic.Compiler.Analysis.Binding.SubjectMemberBindings.Collect(
            root.Node, fields, analysis);
        var rooted = ManifestEmitter.RootSubjectMembers(
            root.Node,
            new ManifestEmitter.PredicateRewrite("__value", new HashSet<string>(), "Functions", bindings, static (_, _) => []));
        var subject = root.PredicateSubject!;
        var rootedRoot = new Trulic.Compiler.Analysis.Binding.ExpressionRoot(
            rooted,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["__value"] = subject.Name },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal) { ["__value"] = subject });
        var rootedCall = Assert.IsType<CallExpr>(rooted);
        var rootedTarget = Assert.IsType<MemberAccessExpr>(rootedCall.Target);
        var rootedSite = Assert.Single(Trulic.Compiler.Analysis.Binding.BoundSites.Collect(
            rootedRoot, analysis, node => ReferenceEquals(node, rootedTarget)));
        var receiver = Trulic.Compiler.Analysis.Binding.ExpressionTypes.Synthesize(
            rootedTarget.Object, rootedSite.Scope, rootedSite.Types, rootedSite.BoundTypes, analysis, rootedSite.Binders)!;
        Assert.Equal("Marked", receiver.Type.Name);
        Assert.Equal(2, analysis.ResolveBaseType(receiver)!.AliasHops);
    }

    [Fact]
    public void RootedPredicateFields_RetainClosedGenericArguments()
    {
        var module = TrulicParser.Parse("""
            module Test.GenericFieldScope
            type Day: Date
            type MarkedDay: Day
            shape Box<T> { Value: T }
            pure Make(): Box<MarkedDay>
              verify "field" { () is { !(Value.Year != 2026) } }
            { return Box<MarkedDay> { Value: Date("2026-01-01") }; }
            """);
        var rewritten = UfcsRewriter.RewriteModule(module, allModules: [module]);
        var analysis = ModuleAnalysis.Build(rewritten, [rewritten]);
        var root = Assert.Single(
            Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(rewritten),
            candidate => candidate.PredicateSubject is not null);
        var fields = Trulic.Compiler.Analysis.Binding.SubjectMemberBindings.FieldTypes(
            root.PredicateSubject, analysis);
        var bindings = Trulic.Compiler.Analysis.Binding.SubjectMemberBindings.Collect(
            root.Node, fields, analysis);
        var rooted = ManifestEmitter.RootSubjectMembers(
            root.Node,
            new ManifestEmitter.PredicateRewrite("__value", new HashSet<string>(), "Functions", bindings, static (_, _) => []));
        var subject = root.PredicateSubject!;
        var rootedRoot = new Trulic.Compiler.Analysis.Binding.ExpressionRoot(
            rooted,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["__value"] = subject.Name },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal) { ["__value"] = subject });
        var site = Assert.Single(Trulic.Compiler.Analysis.Binding.BoundSites.Collect(
            rootedRoot, analysis, node => node is MemberAccessExpr { MemberName: "Year" }));
        var rootedAccess = Assert.IsType<MemberAccessExpr>(site.Node);
        var receiver = Trulic.Compiler.Analysis.Binding.ExpressionTypes.Synthesize(
            rootedAccess.Object, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)!;
        Assert.Equal("MarkedDay", receiver.Type.Name);
        Assert.Equal("Date", analysis.ResolveBaseType(receiver)!.Base.Type.Name);
        Assert.Single(TemporalMembers.Collect(rootedRoot, analysis));

        var path = new QualifiedIdentifierExpr(
            ["__value", "Value", "Year"], root.Node.Location) { End = root.Node.End };
        var pathRoot = rootedRoot with { Node = path };
        Assert.Single(TemporalMembers.Collect(pathRoot, analysis));
    }

    [Fact]
    public void DuplicatePredicateFields_ReportTheirDeclarationInsteadOfChoosingAType()
    {
        var module = TrulicParser.Parse("""
            module Test.DuplicatePredicateField
            shape Holder {
              V: String
              V: Integer
            }
            pure Make(): Holder
              verify "field" { () is { V.contains("a") } }
            { return Holder { V: "a" }; }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;

        var duplicate = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DuplicateFieldName);
        Assert.Equal(DiagnosticSeverity.Error, duplicate.Severity);
        Assert.Equal("Shape 'Holder' declares duplicate field 'V'", duplicate.Message);
    }

    // The direct entry point reads the tree as written, which carries no
    // handling form (language reference §4.2). It learns the forms from the
    // rewrite, so the success binding of one is not an undefined name.
    [Fact]
    public void HandlingForm_SuccessBinding_IsNotUndefined_AtTheDirectEntryPoint()
    {
        var diags = Analyze("""
            module Test.Undef

            error MathError {
              DivideByZero
            }

            pure Predecessor(n: Integer): Integer
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
            {
              return n - 1;
            }

            pure PredecessorOr(n: Integer): Integer {
              return match Predecessor(n) {
                DivideByZero => -1
                previous => previous
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }
}
