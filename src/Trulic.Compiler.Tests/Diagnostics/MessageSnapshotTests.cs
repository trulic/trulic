using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Diagnostics;

/// <summary>
/// Snapshot harness for rendered diagnostic messages (#263). Every case feeds
/// a source fragment through the pipeline, renders all diagnostics with
/// <see cref="DiagnosticRenderer"/>, and compares the result to a committed
/// golden under <c>Diagnostics/MessageSnapshots/</c>.
/// <para>
/// Regenerate intentionally-changed goldens with <c>UPDATE_GOLDENS=1</c>.
/// Diagnostic <em>codes</em> are contract (see <c>DiagnosticCodeContractTests</c>);
/// rendered <em>messages</em> are not — but they are quality, and this harness is
/// what makes message regressions visible in review.
/// </para>
/// </summary>
public class MessageSnapshotTests
{
    /// <summary>
    /// Named syntax-error cases. Each produces at least one parser or lexer
    /// diagnostic whose rendered form is locked by a golden file.
    /// </summary>
    public static TheoryData<string> SyntaxCaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in SyntaxCases.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    internal static readonly IReadOnlyDictionary<string, string> SyntaxCases =
        new Dictionary<string, string>
        {
            ["missing-semicolon-after-return"] = """
                module Test.Pay

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a + b
                }
                """,

            ["missing-semicolon-after-let"] = """
                module Test.Pay

                pure Calc(x: Integer): Integer
                {
                  let y = x + 1
                  return y;
                }
                """,

            ["missing-semicolon-in-if-block"] = """
                module Test.Bad

                pure F(x: Integer): Integer
                {
                  if (x > 0) {
                    let y = x + 1
                    return x;
                  }
                  return 0;
                }
                """,

            ["else-invalid-statement"] = "module Test.Bad\npure F(): Integer { if (true) { return 1; } else 2 }",
            ["else-invalid-expression"] = "module Test.Bad\npure F(): Integer { return if (true) { 1 } else 2; }",
            ["else-if-missing-final-else"] = "module Test.Bad\npure F(): Integer { return if (true) { 1 } else if (false) { 2 }; }",

            ["missing-module-header"] = """
                shape Order {
                  Id: String
                }
                """,

            ["module-without-name"] = "module",

            ["shape-missing-closing-brace"] = """
                module Test.Bad

                shape Order {
                  Id: String
                """,

            ["shape-missing-colon-in-field"] = """
                module Test.Bad

                shape Order {
                  Id String
                }
                """,

            ["function-missing-return-type"] = """
                module Test.Bad

                pure Process(input: String)
                {
                  return input;
                }
                """,

            ["if-without-parentheses"] = """
                module Test.Bad

                pure Max(a: Integer, b: Integer): Integer
                {
                  if a > b {
                    return a;
                  } else {
                    return b;
                  }
                }
                """,

            ["incomplete-expression"] = """
                module Test.Bad

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a +;
                }
                """,

            ["unterminated-string"] = """
                module Test.Bad

                pure Greet(name: String): String
                {
                  return "hello;
                }
                """,

            ["namespace-without-name"] = """
                module Test.Orders
                namespace
                """,

            ["match-missing-arrow"] = """
                module Test.Bad
                pure Fn(x: String): Integer
                {
                  return match x {
                    "a" 1
                  };
                }
                """,

            ["union-empty"] = """
                module Test.Bad

                union Status {
                }
                """,

            ["let-missing-equals"] = """
                module Test.Bad
                pure Fn(x: Integer): Integer
                {
                  let y x + 1;
                  return y;
                }
                """,

            ["multiple-errors-in-one-file"] = """
                module Test.Bad

                shape Order {
                  Id String
                }

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a + b
                }

                union Status {
                }
                """,

            // A lone unquoted `{` in the rationale prose leaves the body
            // unbalanced, so the lexer bails and the parser reports the missing
            // rationale body. The message must read "rationale text" — the
            // human phrasing — never the internal token-kind name (#512).
            ["rationale-unbalanced-brace"] = """
                module Test.Rationale

                rationale {
                  Weird note about { characters.
                }
                """,

            // The missing-`;` caret must anchor one column past the closing
            // quote, not inside the string literal (`Value` drops the quotes),
            // so the rendered caret sits after `"hello"` (#483).
            ["caret-after-string-literal"] = "module Test.Bad\n"
                + "pure Greet(): String\n"
                + "{\n"
                + "  return \"hello\"\n"
                + "}\n",

            // A leading comparison operator outside a pattern position is a
            // missing left-hand operand, not a comparison pattern (#483).
            ["comparison-pattern-in-expression"] = """
                module Test.Bad

                pure F(x: Integer): Integer
                {
                  let y = >= 5;
                  return y;
                }
                """,

            // Constructor fields need commas; a newline between them must name
            // the missing comma rather than cascade on the next field (#483).
            ["constructor-missing-comma"] = """
                module Test.Bad

                pure Make(): Money
                {
                  return Money {
                    Amount: 1
                    Currency: "USD"
                  };
                }
                """,

            // A `/*` with no closing `*/` reports an error at the opener instead
            // of silently swallowing the rest of the file (#483).
            ["unterminated-block-comment"] = """
                module Test.Bad
                /* note that never closes
                """,

            // `__foo` is one reserved identifier, diagnosed at the opener, not a
            // `_` wildcard split from `_foo` (#483).
            ["double-underscore-identifier"] = """
                module Test.Bad

                pure F(__x: Integer): Integer
                {
                  return __x;
                }
                """,

            // #399 case 5 — a `<` after a function name is an attempted
            // type-parameter list; generic functions are not allowed (TRULIC2091),
            // named and pointed at the data-not-logic rule rather than dying on
            // the parameter list's expected `(`.
            ["generic-function"] = """
                module Test.Bad

                pure Process<T>(x: T): T {
                  return x;
                }
                """,
        };

    [Theory]
    [MemberData(nameof(SyntaxCaseNames))]
    public void SyntaxDiagnostic_RenderedMessage_MatchesSnapshot(string caseName)
    {
        var source = SyntaxCases[caseName];
        var (_, diagnostics) = TrulicParser.TryParse(source);

        Assert.NotEmpty(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, $"{caseName}.trulic");

        AssertMatchesSnapshot(caseName, rendered);
    }

    /// <summary>
    /// Semantic (2xxx) messages get the same snapshot discipline. Two
    /// representative cases establish the pattern; new semantic diagnostics
    /// should add cases here.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> SemanticCases =
        new Dictionary<string, string>
        {
            ["semantic-undefined-type"] = """
                module Test.Sem

                shape Order {
                  Id: DoesNotExist
                }
                """,

            ["semantic-duplicate-declaration"] = """
                module Test.Sem

                shape Order {
                  Id: String
                }

                shape Order {
                  Id: String
                }
                """,

            ["semantic-tag-declassification-violation"] = """
                module Test.Sem

                tag PII propagates
                tag Public

                pure Leak(input: @PII String): @Public String
                {
                  return input;
                }
                """,

            ["semantic-unknown-tag-reference"] = """
                module Test.Sem

                tag PII propagates

                pure Store(email: @PI String): String
                {
                  return email;
                }
                """,

            // Retired with the implicit `state` accumulator (#744, D5):
            // semantic-state-in-projection-init pinned #619's refusal of
            // `state` in a projection's `init`. A block's `init { … }` has no
            // accumulator to name, so the sentence has no position left.

            ["semantic-tag-assertion-impossible"] = """
                module Test.Sem

                tag PII propagates

                pure Constant(count: Integer): String
                  verify "impossible claim" {
                    (1) is "x" tagged [@PII]
                  }
                {
                  return "x";
                }
                """,

            // #397 case 1 — two traits require the same field at incompatible
            // types; one dedicated conflict diagnostic at the declaration.
            ["semantic-cross-trait-field-conflict"] = """
                module Test.Sem

                trait Auditable {
                  Recorded: Decimal
                }

                trait Scheduled {
                  Recorded: Integer
                }

                shape Event : Auditable, Scheduled {
                  Recorded: Decimal
                }
                """,

            // #397 case 2 — an implement alias shadows a same-named direct
            // field; the alias wins, flagged as a deliberate shadow (warning).
            ["semantic-trait-alias-shadows-field"] = """
                module Test.Sem

                trait Scheduled {
                  Recorded: Integer
                }

                shape Event : Scheduled {
                  Recorded: Decimal
                  ScheduledAt: Integer
                  implement Scheduled {
                    Recorded = ScheduledAt
                  }
                }
                """,

            // #678 — TRULIC2101's two message forms, in a `match` arm and in a
            // `table` cell. One rule and one reporter serve both constructs
            // (TransitionAnalyzer.ReportLiteralPatternTyping), and only the
            // position label and the branch noun differ, so the pair is what
            // pins that parameterisation against drift.
            ["semantic-literal-pattern-match-arm"] = """
                module Test.Sem

                pure Classify(n: Integer): Integer
                  verify "the catch-all" {
                    (1) == 2
                  }
                {
                  return match n {
                    true => 2
                    _ => 2
                  };
                }

                pure Narrow(b: Integer): Integer
                  verify "the catch-all" {
                    (1) == 2
                  }
                {
                  return match b {
                    9223372036854775808 => 2
                    _ => 2
                  };
                }
                """,

            ["semantic-literal-pattern-table-cell"] = """
                module Test.Sem

                pure Classify(n: Integer): Integer
                  verify "the catch-all" {
                    (1) == 2
                  }
                {
                  return table (n) {
                    (true) => 2
                    (_) => 2
                  };
                }

                pure Narrow(b: Integer): Integer
                  verify "the catch-all" {
                    (1) == 2
                  }
                {
                  return table (b) {
                    (9223372036854775808) => 2
                    (_) => 2
                  };
                }
                """,

            // #397 case 4 — `==` on trait-typed operands is refused.
            ["semantic-trait-operand-equality"] = """
                module Test.Sem

                trait Auditable {
                  Recorded: Integer
                }

                pure SameAudit(a: Auditable, b: Auditable): Boolean {
                  return a == b;
                }
                """,
        };

    public static TheoryData<string> SemanticCaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in SemanticCases.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(SemanticCaseNames))]
    public void SemanticDiagnostic_RenderedMessage_MatchesSnapshot(string caseName)
    {
        var source = SemanticCases[caseName];
        var (module, parseDiags) = TrulicParser.TryParse(source);

        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        Assert.NotEmpty(result.Diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            result.Diagnostics, source, $"{caseName}.trulic");

        AssertMatchesSnapshot(caseName, rendered);
    }

    /// <summary>
    /// Refactoring-suggestion (6xxx) messages. Rendered from the
    /// <see cref="IfRejectPreconditionAnalyzer"/> alone so the golden captures
    /// the suggestion text without unrelated name-resolution noise (#209).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RefactorCases =
        new Dictionary<string, string>
        {
            ["refactor-if-reject-precondition"] = """
                module Test.Refactor

                pure AddItem(order: Order): Order
                  rejects OrderError
                {
                  if (order.Items.Length >= 10) {
                    reject OrderError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 };
                  }
                  return order;
                }
                shape Order { Items: List<Integer> }
                error OrderError { TooManyItems(Count: Integer, Limit: Integer) }
                """,

            ["refactor-if-reject-let-bound"] = """
                module Test.Refactor

                pure AddItem(order: Order): Order
                  rejects OrderError
                {
                  let n = order.Items.Length;
                  if (n >= 10) {
                    reject OrderError.TooManyItems { Count: n, Limit: 10 };
                  }
                  return order;
                }
                shape Order { Items: List<Integer> }
                error OrderError { TooManyItems(Count: Integer, Limit: Integer) }
                """,

            ["refactor-if-reject-compound"] = """
                module Test.Refactor

                pure Rate(value: Decimal): Decimal
                  rejects RateError
                {
                  if (value < 0.0 && value > 1.0) {
                    reject RateError.InvalidRate("out of range");
                  }
                  return value;
                }
                error RateError { InvalidRate(Reason: String) }
                """,
        };

    public static TheoryData<string> RefactorCaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in RefactorCases.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(RefactorCaseNames))]
    public void RefactorDiagnostic_RenderedMessage_MatchesSnapshot(string caseName)
    {
        var source = RefactorCases[caseName];
        var module = TrulicParser.Parse(source);

        var diagnostics = IfRejectPreconditionAnalyzer.Analyze(module);
        Assert.NotEmpty(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, $"{caseName}.trulic");

        AssertMatchesSnapshot(caseName, rendered);
    }

    /// <summary>
    /// Examples-tier boundary (#277, TRULIC2051). Unlike the single-module
    /// cases above, this one needs the imported example module present so the
    /// import resolves and the diagnostic is the boundary violation alone (a
    /// missing target would be TRULIC2009 instead). The <c>samples/bad/</c>
    /// corpus can't host it — that harness is parser-only and asserts a failed
    /// parse, whereas this is a semantic error on syntactically-valid code.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_ExamplesImport_RenderedMessage_MatchesSnapshot()
    {
        var shared = TrulicParser.Parse("""
            module Examples.Shared

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);
        const string app = """
            module Acme.Billing

            import Examples.Shared { Money }

            shape Invoice {
              Total: Money
            }
            """;

        var result = SemanticAnalyzer.Analyze(new[] { shared, TrulicParser.Parse(app) });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExamplesImportRestriction)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(diagnostics, app, "Acme.Billing.trulic");

        AssertMatchesSnapshot("semantic-examples-import", rendered);
    }

    /// <summary>
    /// Variant-match non-exhaustiveness (#396, TRULIC2077). Filtered to the one
    /// code — like the examples-import case — so the golden captures the variant
    /// message alone, not the unrelated happy-path-verification note (TRULIC3001)
    /// the same pure function also raises. The rendered text must name both the
    /// union and the uncovered variant.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_NonExhaustiveVariantMatch_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            union Status { Draft, Active, Archived }

            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              };
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-nonexhaustive-variant-match.trulic");

        AssertMatchesSnapshot("semantic-nonexhaustive-variant-match", rendered);
    }

    /// <summary>
    /// The OTHER remedy TRULIC2077 renders. The fixture above has no arm for
    /// the uncovered variant, so it can only ever carry the missing-arm help;
    /// an author who wrote a constraining arm reads "does not cover variant
    /// 'Rect'" beside an arm that plainly names <c>Rect</c>, and the help line
    /// is what resolves that. Rendered here so both branches of the remedy are
    /// pinned as text rather than only as an equality in an analyzer test.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_PartiallyCoveredVariant_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Circle(R: Integer)
            }

            pure Area(s: Shape): Integer {
              return match s {
                Rect { Width: 1, Height: 1 } => 1
                Circle(r) => r
              };
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-partially-covered-variant.trulic");

        AssertMatchesSnapshot("semantic-partially-covered-variant", rendered);
    }

    /// <summary>
    /// #587 / TRULIC2097. The snapshot holds the analyzer to naming the match
    /// subject and the offending arm, and holds the caret to the guarded arm
    /// rather than the match head.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_GuardedArmCannotCloseMatch_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
              };
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-guarded-arm-cannot-close-match.trulic");

        AssertMatchesSnapshot("semantic-guarded-arm-cannot-close-match", rendered);
    }

    /// <summary>
    /// Type-parameter opacity in a generic shape check (#399 case 1, TRULIC2089).
    /// Filtered to the one code — like the examples-import case — so the golden
    /// captures the parametricity message alone, not the unrelated undefined-
    /// rejection-type note the same shape also raises. The rendered text names the
    /// shape, the operation, and the type parameter.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_TypeParamCheckOperation_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            shape Range<T> {
              Start: T
              End: T
              check Start <= End rejects BadRange("order")
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeParamCheckOperation)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-generic-check-type-param.trulic");

        AssertMatchesSnapshot("semantic-generic-check-type-param", rendered);
    }

    /// <summary>
    /// Generic type as entity identity (#399 case 3, TRULIC2090). Filtered to the
    /// one code so the golden captures the identity-restriction message alone. The
    /// rendered text names the entity, the field, and the generic type.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_GenericIdentityField_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            shape Wrapper<T> {
              Inner: T
            }

            entity Widget {
              Id: Wrapper<Uuid>
              Name: String
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.GenericIdentityField)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-generic-identity.trulic");

        AssertMatchesSnapshot("semantic-generic-identity", rendered);
    }

    /// <summary>
    /// Direct `with` write to a transitions-governed field (#365, TRULIC2092).
    /// Filtered to the one code so the golden captures the governed-write
    /// message alone. The rendered text names the field, the declaring shape,
    /// and the sanctioned alternatives (transition / construction).
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_TransitionGovernedFieldWrite_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            union OrderStatus { Draft, Shipped }

            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }

            pure Reset(o: Order): Order {
              return o with { Status: OrderStatus.Draft };
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-transition-governed-field-write.trulic");

        AssertMatchesSnapshot("semantic-transition-governed-field-write", rendered);
    }

    /// <summary>
    /// `==` mixing two distinct constrained aliases (#374, TRULIC2093).
    /// Filtered to the one code so the golden captures the nominal-mixing
    /// message alone. The rendered text names both alias types and the
    /// explicit-unwrap fix.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_DistinctAliasMixing_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            type UserId: Integer
            type OrderId: Integer

            pure Same(a: UserId, b: OrderId): Boolean
            { return a == b; }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-distinct-alias-mixing.trulic");

        AssertMatchesSnapshot("semantic-distinct-alias-mixing", rendered);
    }

    /// <summary>
    /// `==` comparing a constrained alias with its own base type (#374,
    /// TRULIC2094). The rendered text names the alias, its base, and the
    /// explicit-unwrap fix.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_AliasBaseComparison_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            type Email: String

            pure Check(e: Email, s: String): Boolean
            { return e == s; }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.AliasBaseComparison)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-alias-base-comparison.trulic");

        AssertMatchesSnapshot("semantic-alias-base-comparison", rendered);
    }

    /// <summary>
    /// Duplicate Decimal literal match arm (#373, TRULIC2087). Filtered to the
    /// one code so the golden captures the duplicate-arm message alone, not the
    /// happy-path-verification note the same pure function also raises. The
    /// rendered text must name both literals and state the ratified rule —
    /// Decimal equality is value-based and scale-insignificant.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_DuplicateDecimalLiteralArm_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            pure Classify(d: Decimal): String {
              return match d {
                1.0  => "a"
                1.00 => "b"
                _    => "c"
              };
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.LiteralPatternHostCollision)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-duplicate-decimal-literal-arm.trulic");

        AssertMatchesSnapshot("semantic-duplicate-decimal-literal-arm", rendered);
    }

    /// <summary>
    /// A <c>check … rejects</c> in a fact whose <c>handles</c> group declares
    /// no contract (#370, TRULIC2095; re-expressed from a projection handler's
    /// <c>reject</c>, #744 D5). The rendered text must name the read model,
    /// the fact, the offending rejection, and offer the contract as the fix.
    /// </summary>
    [Fact]
    public void SemanticDiagnostic_ProjectionRejectionWithoutContract_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Withdrawn(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer

              transitions {
                init { Balance: 0 }

                LedgerEvent {
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount <= Balance rejects Overdrawn(evt.Amount)
                }
              }
            }
            """;

        var (module, parseDiags) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        var diagnostics = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ProjectionRejectionWithoutContract)
            .ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, "semantic-projection-reject-no-contract.trulic");

        AssertMatchesSnapshot("semantic-projection-reject-no-contract", rendered);
    }

    [Theory]
    [InlineData(DiagnosticCodes.CapabilityLabelCaseMismatch, "semantic-capability-label-case")]
    [InlineData(DiagnosticCodes.SameTypedRowInputsShouldBeLabelled, "semantic-row-label-advisory")]
    public void SemanticDiagnostic_RowLabels_RenderedMessage_MatchesSnapshot(
        string code, string snapshot)
    {
        const string source = """
            module Test.RowLabels

            contextual Between(start: Instant, finish: Instant): Boolean using [Moment]
              verify "row" {
                ("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", moment: "2026-01-01T12:00:00Z") == true
              }
            {
              return start <= Moment && Moment <= finish;
            }
            """;

        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == code);
        var rendered = DiagnosticRenderer.RenderAll(
            [diagnostic], source, "semantic-row-labels.trulic");

        AssertMatchesSnapshot(snapshot, rendered);
    }

    [Fact]
    public void SemanticDiagnostic_ForallParameterNotBound_RenderedMessage_MatchesSnapshot()
    {
        const string source = """
            module Test.Sem

            pure Same(omitted: Integer, listed: Integer): Integer
              verify "scope" forall (listed) {
                (listed) == omitted
              }
            { return listed; }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var diagnostic = Assert.Single(result.Diagnostics,
            d => d.Code == DiagnosticCodes.ForallParameterNotBound);

        var rendered = DiagnosticRenderer.Render(
            diagnostic, source, "semantic-forall-parameter-not-bound.trulic");

        AssertMatchesSnapshot("semantic-forall-parameter-not-bound", rendered);
    }

    // -----------------------------------------------------------------------
    // Golden-file plumbing
    // -----------------------------------------------------------------------

    private static void AssertMatchesSnapshot(string caseName, string rendered)
    {
        var snapshotPath = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Diagnostics",
            "MessageSnapshots", caseName + ".snap");

        GoldenFile.AssertMatches(
            snapshotPath, rendered,
            $"Rendered diagnostic drift for case '{caseName}'.");
    }
}
