using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A value name starts lowercase (#1241, D16). A PascalCase parameter, lambda
/// parameter or <c>forall</c> binding is
/// <see cref="DiagnosticCodes.PascalCaseValueName"/> (TRULIC2165), once, at
/// the declaration, and the message names the rename that
/// <see cref="ValueNameCaseRewriter"/> applies to the declaration and every
/// read of it.
/// </summary>
public class ValueNameCaseTests
{
    private static List<Diagnostic> Analyze(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static string Render(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));

    [Theory]
    [InlineData("parameter", "pure F(amount: Integer): Integer {\n  return amount;\n}")]
    [InlineData("lambda parameter", "pure F(xs: List<Integer>): List<Integer> {\n  return xs.map(x => x + 1);\n}")]
    [InlineData("forall binding",
        "pure F(n: Integer): Integer\n  verify \"id\" forall (n: Integer) {\n    (n) == n\n  }\n{\n  return n;\n}")]
    [InlineData("underscore", "pure F(_amount: Integer): Integer {\n  return _amount;\n}")]
    public void ALowercaseValueName_IsSilent(string kind, string function)
    {
        Assert.NotEmpty(kind);
        var diagnostics = Analyze("module Probe.App\n\n" + function);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.True(diagnostics.Count == 0, Render(diagnostics));
    }

    [Theory]
    [InlineData("parameter", "Amount", "amount",
        "pure F(Amount: Integer): Integer {\n  return Amount;\n}", 3, 8)]
    [InlineData("lambda parameter", "X", "x",
        "pure F(xs: List<Integer>): List<Integer> {\n  return xs.map(X => X + 1);\n}", 4, 17)]
    [InlineData("forall binding", "N", "n",
        "pure F(n: Integer): Integer\n  verify \"id\" forall (N: Integer) {\n    (N) == N\n  }\n{\n  return n;\n}", 4, 23)]
    [InlineData("parameter", "ProductId", "productId",
        "pure F(ProductId: Uuid): Uuid {\n  return ProductId;\n}", 3, 8)]
    public void APascalCaseValueName_IsOneError_NamingTheRename(
        string kind, string name, string rename, string function, int line, int column)
    {
        var diagnostics = Analyze("module Probe.App\n\n" + function);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.PascalCaseValueName, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"The {kind} '{name}' is a value, and a value name starts lowercase: rename it to '{rename}'. "
            + $"A PascalCase name is a type or a case, so in a pattern '{name}' could never bind; "
            + "`trulic compile fix` renames it and every read of it.",
            diagnostic.Message);
        Assert.Equal((line, column), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Equal(name.Length, diagnostic.Length);
    }

    /// <summary>
    /// A transition's parameter is a value name wherever its block stands:
    /// on a shape's field or on the union whose value is the state (#744's
    /// union-owned block, merged into D16).
    /// </summary>
    [Theory]
    [InlineData("union Door {\n  Open\n  Shut\n\n  transitions {\n    Close(Reason: String): Open => Shut\n  }\n}", 8, 11)]
    [InlineData("union Door {\n  Open\n  Shut\n}\n\nshape Gate {\n  State: Door\n\n  transitions on State {\n    Close(Reason: String) {\n      Open => Shut\n    }\n  }\n}", 12, 11)]
    public void ATransitionsParameter_IsAValueName(string declarations, int line, int column)
    {
        var diagnostics = Analyze("module Probe.App\n\n" + declarations);

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.Contains("'reason'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal((line, column), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>
    /// A binding of a claim about a transition is a value name, as a
    /// function's <c>forall</c> binding is (#744's claims, merged into D16).
    /// </summary>
    [Fact]
    public void ATransitionClaimsBinding_IsAValueName()
    {
        var diagnostics = Analyze(ClaimMachine("Tries"));

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.Contains("The forall binding 'Tries' is a value", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("rename it to 'tries'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal((10, 35), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.DoesNotContain(Analyze(ClaimMachine("tries")), d => d.Code == DiagnosticCodes.PascalCaseValueName);
    }

    /// <summary>
    /// A parameter of a clauses-only transition, which a shape's block over a
    /// union that declares its own graph adds (#744's decorated unions,
    /// merged into D16), is a value name as any transition parameter is, and
    /// is refused once although the block's clauses are copied into the
    /// union's transition.
    /// </summary>
    [Fact]
    public void ADecoratingTransitionParameter_IsAValueName()
    {
        var diagnostics = Analyze(DecoratedMachine("Amount"));

        var diagnostic = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.Contains("rename it to 'amount'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal((22, 9), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.DoesNotContain(Analyze(DecoratedMachine("amount")), d => d.Code == DiagnosticCodes.PascalCaseValueName);
    }

    internal static string DecoratedMachine(string parameter) => $$"""
        module Probe.App

        error OrderError {
          WrongAmount
        }

        union OrderStatus {
          Draft
          Paid

          transitions {
            Pay: Draft => Paid
          }
        }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          transitions on Status {
            Pay({{parameter}}: Integer)
              check {{parameter}} == Total rejects OrderError.WrongAmount
              with { PaidAmount: {{parameter}} }
          }
        }
        """;

    private static string ClaimMachine(string binding) => $$"""
        module Probe.App

        union Job {
          Candidate
          Failed

          transitions {
            Fail(tries: Integer): Candidate => Failed

            verify "fails" forall (state, {{binding}}: Integer) where {{binding}} > 0 {
              Fail(state, {{binding}}) == Failed
            }
          }
        }
        """;

    /// <summary>A parameter named like its own type was the Color Color
    /// rule's case; it is now one refusal, and the reads that the rule
    /// resolved still resolve, so nothing cascades.</summary>
    [Fact]
    public void AParameterNamedLikeItsType_IsOneError()
    {
        var diagnostics = Analyze("""
            module Probe.App

            union Status {
              Draft
              Ready(N: Integer)
            }

            pure Make(Status: Status): Status {
              return match Status {
                Draft => Status.Ready(1)
                _ => Status
              };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.PascalCaseValueName, diagnostic.Code);
        Assert.Contains("rename it to 'status'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Amount", "amount")]
    [InlineData("ProductId", "productId")]
    [InlineData("ID", "id")]
    [InlineData("URLPath", "urlPath")]
    [InlineData("Cfg2", "cfg2")]
    [InlineData("X", "x")]
    [InlineData("amount", null)]
    [InlineData("In", null)]
    [InlineData("Match", null)]
    public void Suggest_LowersTheLeadingCapitals_AndDeclinesAKeyword(string name, string? expected) =>
        Assert.Equal(expected, ValueNameCase.Suggest(name));

    [Fact]
    public void AKeywordSpelling_GetsAMessageWithNoRename()
    {
        var diagnostic = Assert.Single(Analyze(
            "module Probe.App\n\npure F(Match: Integer): Integer {\n  return Match;\n}"));
        Assert.Equal(DiagnosticCodes.PascalCaseValueName, diagnostic.Code);
        Assert.DoesNotContain("rename it to '", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("not a keyword", diagnostic.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // The compile fix rename
    // -----------------------------------------------------------------------

    [Fact]
    public void TheRename_ReachesTheDeclarationAndEveryRead_AndLeavesTheTypeAndItsCases()
    {
        const string source = """
            module Probe.App

            union Status {
              Draft
              Ready(N: Integer)
            }

            pure Make(Status: Status, Count: Integer): Status {
              let next = match Status {
                Draft => Status.Ready(Count)
                Ready(n) when n > Count => Status.Ready(n + Count)
                _ => Status
              };
              if ([Count].map(Item => Item + 1).Length > 0) {
                return next;
              }
              return Status;
            }
            """;

        var result = ValueNameCaseRewriter.Rewrite(source);

        Assert.Equal("""
            module Probe.App

            union Status {
              Draft
              Ready(N: Integer)
            }

            pure Make(status: Status, count: Integer): Status {
              let next = match status {
                Draft => Status.Ready(count)
                Ready(n) when n > count => Status.Ready(n + count)
                _ => status
              };
              if ([count].map(item => item + 1).Length > 0) {
                return next;
              }
              return status;
            }
            """, result.Output);
        Assert.DoesNotContain(Analyze(result.Output), d => d.Code == DiagnosticCodes.PascalCaseValueName);
    }

    [Fact]
    public void TheRename_ReachesAMemberPathsHead()
    {
        const string source = """
            module Probe.App

            shape Settings {
              Name: String
            }

            pure Pick(Cfg: Settings): String {
              return Cfg.Name;
            }
            """;

        var result = ValueNameCaseRewriter.Rewrite(source.ReplaceLineEndings("\n"));

        Assert.Contains("pure Pick(cfg: Settings): String {\n  return cfg.Name;", result.Output, StringComparison.Ordinal);
        Assert.Empty(Analyze(result.Output));
    }

    /// <summary>
    /// A dotted name whose head is not the value stays as written: a Color
    /// Color head that keeps the static reading of its type (a built-in value,
    /// a variant of an imported union), and a verify predicate's subject
    /// field spelled like the parameter. Renaming either would change what the
    /// program reads.
    /// </summary>
    [Theory]
    [InlineData(
        "pure Utc(Zone: Zone): String {\n  return Zone.Utc.Text;\n}",
        "pure Utc(zone: Zone): String {\n  return Zone.Utc.Text;\n}")]
    [InlineData(
        "pure Size(Bytes: Bytes): Integer {\n  return Bytes.Empty.Length;\n}",
        "pure Size(bytes: Bytes): Integer {\n  return Bytes.Empty.Length;\n}")]
    [InlineData(
        "pure Make(Status: Status): Status {\n  return Status.Ready(1);\n}",
        "pure Make(status: Status): Status {\n  return Status.Ready(1);\n}")]
    [InlineData(
        "pure Make(V: String): Holder\n  verify \"reads the field\" {\n    (\"a\") is { V.contains(\"a\") }\n  }\n{\n  return Holder { V: V };\n}",
        "pure Make(v: String): Holder\n  verify \"reads the field\" {\n    (\"a\") is { V.contains(\"a\") }\n  }\n{\n  return Holder { V: v };\n}")]
    public void TheRename_LeavesADottedNameItsValueDoesNotHead(string function, string expected)
    {
        const string lib = "module Probe.Lib\n\nunion Status {\n  Draft\n  Ready(N: Integer)\n}\n";
        const string header = "module Probe.App\n\nimport Probe.Lib\n\nshape Holder {\n  V: String\n}\n\n";

        var results = ValueNameCaseRewriter.Rewrite([header + function, lib]);

        Assert.Equal(header + expected, results[0].Output);
        Assert.DoesNotContain(Analyze(results[0].Output, lib), d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>The error path: a rename that would capture a name already in
    /// the declaration declines, and so does a keyword spelling, so the
    /// source is left as written and the diagnostic stays.</summary>
    [Theory]
    [InlineData("pure F(Amount: Integer, amount: Integer): Integer {\n  return Amount + amount;\n}")]
    [InlineData("pure F(Amount: Integer): Integer {\n  let amount = 1;\n  return Amount + amount;\n}")]
    [InlineData("pure F(Match: Integer): Integer {\n  return Match;\n}")]
    public void TheRename_Declines_WhereItWouldCaptureOrCannotSpell(string function)
    {
        var source = "module Probe.App\n\n" + function;
        var result = ValueNameCaseRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    /// <summary>A fact's binding (#744) is a value name the parser reads
    /// only in lowercase, as a projection's event binding was: it is a site,
    /// so a rename that would spell it in the same declaration declines.</summary>
    [Fact]
    public void AFactsBinding_IsASite_AndARenameThatWouldCaptureItDeclines()
    {
        var source = """
            module Probe.App

            union Ev {
              Paid(N: Integer)
            }

            shape Tally {
              Total: Integer

              transitions {
                init { Total: 0 }
                Add(Amount: Integer): _ => with { Total: Total + Amount }
                Ev {
                  Paid amount: _ => with { Total: Total + amount.N }
                }
              }
            }
            """;

        Assert.Contains(
            ValueNameCase.Sites(TrulicParser.Parse(source)),
            site => site is { Kind: "fact binding", Name: "amount" });
        var result = ValueNameCaseRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    /// <summary>The declarations below each bind <c>amount</c> by position
    /// or by field, in a <c>match</c> arm, a <c>table</c> row, a fact's head
    /// and an arrow's source (#1241 D16, #744). Each is a site, so renaming
    /// <c>Amount</c> to <c>amount</c> would capture it, and the rename
    /// declines.</summary>
    public static TheoryData<string, string> PositionalBinders() => new()
    {
        {
            "arm binding",
            """
            union Signal {
              Idle
              Ready(Amount: Integer)
            }

            pure F(Amount: Integer, s: Signal): Integer {
              return match s {
                Ready(amount) => Amount + amount
                Idle => Amount
              };
            }
            """
        },
        {
            "arm binding",
            """
            union Signal {
              Idle
              Ready(Amount: Integer)
            }

            pure F(Amount: Integer, s: Signal): Integer {
              return match s {
                Ready { Amount: amount } => Amount + amount
                Idle => Amount
              };
            }
            """
        },
        {
            "arm binding",
            """
            union Signal {
              Idle
              Ready(Amount: Integer)
            }

            pure F(Amount: Integer, s: Signal): Integer {
              return table (s) {
                (Ready(amount)) => Amount + amount
                (_) => Amount
              };
            }
            """
        },
        {
            "fact binding",
            """
            union Ev {
              Paid(N: Integer)
            }

            shape Tally {
              Total: Integer

              transitions {
                init { Total: 0 }
                Add(Amount: Integer): _ => with { Total: Total + Amount }
                Ev {
                  Paid(amount): _ => with { Total: Total + amount }
                }
              }
            }
            """
        },
        {
            "source binding",
            """
            union Room {
              Free
              Booked(Guest: Integer)

              transitions {
                init Free
                Book(Amount: Integer): Free => Booked(Amount)
                Move(Amount: Integer): Booked(amount) => Booked(Amount + amount)
              }
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(PositionalBinders))]
    public void APositionalOrFieldBinder_IsASite_AndARenameThatWouldCaptureItDeclines(string kind, string declarations)
    {
        var source = "module Probe.App\n\n" + declarations;

        Assert.Contains(
            ValueNameCase.Sites(TrulicParser.Parse(source)),
            site => site.Kind == kind && site.Name == "amount");
        var result = ValueNameCaseRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    /// <summary>A <c>forall</c> binding is renamed with its reads, in the
    /// condition and the row, as a parameter is.</summary>
    [Fact]
    public void TheRename_ReachesAForallBinding()
    {
        var result = ValueNameCaseRewriter.Rewrite(
            "module Probe.App\n\npure F(x: Integer): Integer\n  verify \"id\" forall (N: Integer) where N > 0 {\n    (N) == N\n  }\n{\n  return x;\n}");

        Assert.Equal(
            "module Probe.App\n\npure F(x: Integer): Integer\n  verify \"id\" forall (n: Integer) where n > 0 {\n    (n) == n\n  }\n{\n  return x;\n}",
            result.Output);
        Assert.DoesNotContain(Analyze(result.Output), d => d.Code == DiagnosticCodes.PascalCaseValueName);
    }

    /// <summary>Over a system, each source keeps its own result: a source
    /// with nothing to rename comes back as it was, beside one that is
    /// renamed, and a system with nothing to rename is not analyzed.</summary>
    [Fact]
    public void TheRename_OverASystem_LeavesEachSourceWithNothingToRename()
    {
        const string lib = "module Probe.Lib\n\npure Twice(n: Integer): Integer {\n  return n * 2;\n}\n";
        const string app = "module Probe.App\n\nimport Probe.Lib\n\npure F(Amount: Integer): Integer {\n  return Twice(Amount);\n}\n";
        const string clean = "module Probe.App\n\nimport Probe.Lib\n\npure F(amount: Integer): Integer {\n  return Twice(amount);\n}\n";

        var renamed = ValueNameCaseRewriter.Rewrite([app, lib]);
        Assert.Equal(clean, renamed[0].Output);
        Assert.Equal(2, renamed[0].Applied);
        Assert.Same(lib, renamed[1].Output);
        Assert.Equal(0, renamed[1].Applied);

        var untouched = ValueNameCaseRewriter.Rewrite([lib, clean]);
        Assert.Same(lib, untouched[0].Output);
        Assert.Same(clean, untouched[1].Output);
    }

    [Fact]
    public void TheRename_RefusesNoSources() =>
        Assert.Throws<ArgumentNullException>(() => ValueNameCaseRewriter.Rewrite((IReadOnlyList<string>)null!));

    [Fact]
    public void TheRename_LeavesASourceThatDoesNotParse()
    {
        const string source = "module Probe.App\n\npure F(Amount: Integer): Integer {\n  return Amount\n";
        Assert.Same(source, ValueNameCaseRewriter.Rewrite(source).Output);
    }

    /// <summary>
    /// The rename reads each declaration's roots in the scope the whole
    /// module gives them (#744; Codex 4405054657's sweep): a source pattern
    /// over a union another declaration of the module declares binds its
    /// name, typed by the case's field, as it does in the module's own roots.
    /// Read one declaration at a time, the union was out of reach and the
    /// binder dropped out of the root's scope. No rename went wrong for it:
    /// a rename follows a PascalCase parameter, which a root always holds,
    /// and a pattern binds lowercase names only.
    /// </summary>
    [Fact]
    public void TheRenamesRoots_HaveTheScopeTheModuleGivesThem()
    {
        var module = TrulicParser.Parse("""
            module Probe.Fix

            union Phase {
              Owing(Amount: Integer)
              Settled
            }

            shape Account {
              Status: Phase
              Total: Integer

              transitions on Status {
                Settle(Extra: Integer): Owing(amt) => Settled with { Total: amt + Extra }
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var rewritten = analysis.Modules[0];
        var account = rewritten.Declarations.OfType<Trulic.Compiler.Ast.ShapeDecl>().Single();
        var moduleWide = Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.Enumerate(rewritten, [rewritten]).ToList();
        static string Spelled(IReadOnlyDictionary<string, string> scope) =>
            string.Join(", ", scope.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {p.Value}"));

        var roots = ValueNameCaseRewriter.DeclarationRoots(rewritten, account, [rewritten]).ToList();
        Assert.NotEmpty(roots);
        Assert.Contains(roots, root => root.Scope.ContainsKey("amt"));
        foreach (var root in roots)
            Assert.Contains(Spelled(root.Scope),
                moduleWide.Where(wide => ReferenceEquals(wide.Node, root.Node)).Select(wide => Spelled(wide.Scope)));
    }
}
