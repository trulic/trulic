using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The docs-snippets gate (ADR-0017): every fenced <c>```trulic</c> block in
/// <c>docs/**</c>, the adopter skill under <c>skills/**</c> and the top-level
/// <c>README.md</c> must parse and pass
/// semantic analysis. This is the mechanical enforcement of "nothing is
/// documented as shipped unless it is implemented" — a documented construct that
/// does not exist fails to parse or fails to resolve, and this test goes red.
///
/// A block that is a deliberately-invalid example, an illustrative fragment, or
/// pseudo-code opts out with an <c>ignore</c> flag on its info string
/// (<c>```trulic ignore</c>).
/// <para>
/// A block that is a complete, copy-pasteable module opts IN to the stronger
/// contract with an <c>emit</c> flag: its emitted C# must also compile. Semantic
/// analysis cannot see a codegen defect, so a documented example can pass
/// analysis and still fail to build — which is how #586 shipped a
/// language-reference guard example whose generated pattern Roslyn rejected.
/// </para>
/// <para>
/// A block that SHOWS a refused program inverts the gate with a
/// <c>fails &lt;CODE&gt;</c> flag: it must raise that code, and a block that
/// analyses clean fails here. That is how a doc demonstrates a rule the build
/// enforces instead of asserting it in prose nothing re-reads (#859).
/// </para>
/// <para>
/// An <c>emit</c>-gated block's rows are also EXECUTED — the rule and its
/// reason are stated in ADR-0017, and a block whose rows cannot run says so
/// with a <c>no-verify</c> flag (#866).
/// </para>
/// </summary>
public class DocsSnippetsCompilationTests
{
    [Fact]
    public void EveryDocTrulicSnippet_PassesCompileCheck()
    {
        var root = GoldenFile.RepoRoot();
        var failures = new StringBuilder();
        var checkedCount = 0;
        var ignoredCount = 0;

        foreach (var file in DocMarkdownFiles(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var snippets = DocSnippetExtractor.Extract(relative, File.ReadAllText(file));

            foreach (var snippet in snippets)
            {
                if (snippet.IsIgnored)
                {
                    ignoredCount++;
                    continue;
                }

                checkedCount++;
                if (snippet.DemonstratedFailure is { } demonstrated)
                {
                    var raised = RaisedErrors(snippet);
                    if (raised.Exists(d => d.Code == demonstrated))
                        continue;

                    failures.AppendLine(
                        $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine}) "
                        + $"claims to demonstrate {demonstrated} and does not raise it.");
                    foreach (var d in raised)
                        failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
                    if (raised.Count == 0)
                        failures.AppendLine("    (the snippet analyses clean)");
                    continue;
                }

                var fatal = DocSnippetChecker.Check(snippet.Code);
                if (fatal.Count == 0)
                    continue;

                failures.AppendLine(
                    $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})");
                foreach (var d in fatal)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
            }
        }

        Assert.True(
            failures.Length == 0,
            $"Documentation contains ```trulic blocks that do not compile " +
            $"(checked {checkedCount}, ignored {ignoredCount}). Fix the example, or mark " +
            $"an illustrative fragment with ```trulic ignore.\n\n{failures}");
    }

    /// <summary>
    /// The doc locations that carry the <c>emit</c> flag, pinned exactly. The
    /// gate is opt-in per block, so a flag lost to an edit would silently stop
    /// gating the very example it was added for (#586) — and a bare
    /// "at least one" assertion would not notice. Add a line here when a new
    /// block opts in.
    /// </summary>
    private static readonly string[] ExpectedEmitGatedBlocks =
    [
        "README.md#Commerce.Orders",
        "docs/guide/integration/README.md#Shop.Shipping",
        "docs/design-philosophy.md#Billing.Refusal",
        "docs/explanations/TRULIC3017.md#Shop.ConfirmedRates",
        "docs/explanations/TRULIC3020.md#Shop.CappedStock",
        "docs/explanations/TRULIC3020.md#Shop.RefusedStock",
        "docs/explanations/TRULIC3028.md#Site.SharedLock",
        "docs/guide/getting-started/README.md#Commerce.Orders",
        "docs/guide/language/README.md#Shop.Fees",
        "docs/guide/language/aliases.md#Shop.Seats",
        "docs/guide/language/arithmetic.md#Shop.Shares",
        "docs/guide/language/branching.md#Shop.Shipping",
        "docs/guide/language/capabilities.md#Shop.Offers",
        "docs/guide/language/collections.md#Shop.Access",
        "docs/guide/language/collections.md#Shop.Invoice",
        "docs/guide/language/collections.md#Shop.Prices",
        "docs/guide/complexity.md#Shop.ReturnWindow",
        "docs/guide/configuration.md#Shop.PickupFee",
        "docs/guide/language/coverage.md#Shop.Freight",
        "docs/guide/language/decisions.md#Shop.Payment",
        "docs/guide/language/documentation.md#Shop.Pickup",
        "docs/guide/language/events.md#Shop.Receipts",
        "docs/guide/language/evidence.md#Shop.Admission",
        "docs/guide/language/exploration.md#Shop.Rewards",
        "docs/guide/language/failures.md#Shop.Balance",
        "docs/guide/language/functions.md#Shop.Invoices",
        "docs/guide/language/governance.md#Shop.Badges",
        "docs/guide/language/host.md#Shop.Billing",
        "docs/guide/language/inference.md#Shop.Packing",
        "docs/guide/json.md#Shop.Dispatch",
        "docs/guide/language/machines.md#Shop.Returns",
        "docs/guide/language/modules.md#Shop.Delivery",
        "docs/guide/language/mutation.md#Shop.Parcels",
        "docs/guide/language/options.md#Shop.Profiles",
        "docs/guide/language/rejections.md#Shop.Reservations",
        "docs/guide/language/reuse.md#Shop.Postage",
        "docs/guide/language/rounding.md#Shop.Cash",
        "docs/guide/language/stdlib.md#Shop.Labels",
        "docs/guide/language/tags.md#Shop.Review",
        "docs/guide/language/text.md#Shop.Directory",
        "docs/guide/language/time.md#Shop.Renewals",
        "docs/guide/language/transactions.md#Shop.Settlement",
        "docs/guide/language/transitions.md#Shop.Captures",
        "docs/guide/language/transitions.md#Shop.Orders",
        "docs/guide/language/transitions.md#Shop.Tender",
        "docs/guide/language/traps.md#Shop.Payments",
        "docs/guide/language/types.md#Shop.Catalog",
        "docs/guide/language/updates.md#Shop.Cart",
        "docs/guide/language/verification.md#Shop.Lockers",
        "docs/guide/language/verification.md#Shop.Discounts",
        "docs/language-reference.md#Billing.Anniversary",
        "docs/language-reference.md#Billing.Windows",
        "docs/language-reference.md#Docs.Booking",
        "docs/language-reference.md#Docs.BookingNow",
        "docs/language-reference.md#Docs.Callbacks",
        "docs/language-reference.md#Docs.AliasLanding",
        "docs/language-reference.md#Docs.AliasVerification",
        "docs/language-reference.md#Docs.BareConstruction",
        "docs/language-reference.md#Docs.BareVariant",
        "docs/language-reference.md#Docs.BareVariantOneUnion",
        "docs/language-reference.md#Docs.CaseList",
        "docs/language-reference.md#Docs.ChainedDivision",
        "docs/language-reference.md#Docs.CommandEvents",
        "docs/language-reference.md#Docs.Constants",
        "docs/language-reference.md#Docs.ContextualVerification",
        "docs/language-reference.md#Docs.CopyACase",
        "docs/language-reference.md#Docs.DecimalDivision",
        "docs/language-reference.md#Docs.DecoratedMachine",
        "docs/language-reference.md#Docs.Events",
        "docs/language-reference.md#Docs.ExactSettlement",
        "docs/language-reference.md#Docs.Facts",
        "docs/language-reference.md#Docs.GenericExample",
        "docs/language-reference.md#Docs.GuardedArrows",
        "docs/language-reference.md#Docs.GuardedSplit",
        "docs/language-reference.md#Docs.HandlingForm",
        "docs/language-reference.md#Docs.IfChains",
        "docs/language-reference.md#Docs.Inference",
        "docs/language-reference.md#Docs.LetUseLands",
        "docs/language-reference.md#Docs.LetUses",
        "docs/language-reference.md#Docs.Mail",
        "docs/language-reference.md#Docs.MapEntries",
        "docs/language-reference.md#Docs.MapLiteral",
        "docs/language-reference.md#Docs.OptionGuard",
        "docs/language-reference.md#Docs.OptionOrder",
        "docs/language-reference.md#Docs.OptionPayload",
        "docs/language-reference.md#Docs.PackModulo",
        "docs/language-reference.md#Docs.Propagation",
        "docs/language-reference.md#Docs.ReadModel",
        "docs/language-reference.md#Docs.RejectsRows",
        "docs/language-reference.md#Docs.Rounding",
        "docs/language-reference.md#Docs.ScalarFieldPattern",
        "docs/language-reference.md#Docs.ShippingRows",
        "docs/language-reference.md#Docs.SlotCaseNamed",
        "docs/language-reference.md#Docs.Tender",
        "docs/language-reference.md#Docs.TernaryConditional",
        "docs/language-reference.md#Docs.Traceability",
        "docs/language-reference.md#Docs.TraitJoin",
        "docs/language-reference.md#Docs.TypeCases",
        "docs/language-reference.md#Docs.UnionMachine",
        "docs/language-reference.md#Docs.VerificationLayout",
        "docs/language-reference.md#Docs.Verify.Limit",
        "docs/language-reference.md#Docs.Verify.Max",
        "docs/language-reference.md#Docs.Wrapping",
        "docs/language-reference.md#Examples.DecisionOrder",
        "docs/language-reference.md#Refunds",
        "docs/language-reference.md#Shop.Shipping",
        "docs/guide/modeling.md#Guide.Discounts",
        "docs/guide/tooling/README.md#Fees",
        "docs/guide/tooling/README.md#Postage",
        "docs/guide/tooling/README.md#Request",
        "docs/guide/tooling/README.md#Shop",
        "docs/guide/modeling.md#Guide.SafeDivide",
        "docs/guide/integration/README.md#Guide.Trials",
        "docs/guide/modeling.md#Risk.Policy",
    ];

    [Fact]
    public void EmitGatedBlocks_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.RequiresEmit)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedEmitGatedBlocks.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    /// <summary>
    /// A flagged block's stable identity: its file plus the MODULE NAME it
    /// declares. Not the ordinal block index — inserting an unrelated fenced
    /// block earlier in the same file renumbers every later one and breaks the
    /// pin for no reason, which is exactly what happened when #588 added
    /// §3.14's examples ahead of §4.7.6. The module name survives both that and
    /// ordinary prose edits inside the block, and it tells a reader which
    /// example is meant.
    /// </summary>
    private static string Identity(DocSnippet snippet)
    {
        var (module, _) = TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code));
        return $"{snippet.RelativePath}#{module?.Name ?? "<unparseable>"}";
    }

    /// <summary>
    /// The doc locations that carry a <c>fails &lt;CODE&gt;</c> flag, pinned
    /// exactly, for the same reason as the emit-gated set: the gate is opt-in
    /// per block, so a flag lost to an edit turns a demonstration back into an
    /// unread assertion without failing anything.
    /// </summary>
    private static readonly string[] ExpectedFailureDemonstrations =
    [
        "docs/explanations/TRULIC3017.md#Shop.Rates",
        "docs/explanations/TRULIC3020.md#Shop.Stock",
        "docs/explanations/TRULIC3028.md#Site.ClearedLock",
        "docs/language-reference.md#Docs.BareLet",
        "docs/language-reference.md#Docs.CapabilityScope",
        "docs/language-reference.md#Docs.CompoundDivisor",
        "docs/language-reference.md#Docs.DirectResult",
        "docs/language-reference.md#Docs.ConstantCycle",
        "docs/language-reference.md#Docs.HostMemberPattern",
        "docs/language-reference.md#Docs.LetTwoUses",
        "docs/language-reference.md#Docs.Loaded",
        "docs/language-reference.md#Docs.MapKeys",
        "docs/language-reference.md#Docs.OtherKind",
        "docs/language-reference.md#Docs.NumericCapture",
        "docs/language-reference.md#Docs.PatternOperand",
        "docs/language-reference.md#Docs.SlotCasePositional",
        "docs/language-reference.md#Docs.TagOwner",
        "docs/language-reference.md#Docs.Tally",
        "docs/language-reference.md#Docs.TwoTraits",
        "docs/language-reference.md#Docs.UndemonstratedRefusal",
        "docs/language-reference.md#Docs.UnreadBinder",
        "docs/language-reference.md#Shop.Activity",
    ];

    /// <summary>
    /// The errors a block raises. A landing proof (TRULIC3020) runs after the
    /// analysis, so a block that analyses clean also goes through the build.
    /// The warning about a state that cannot occur (TRULIC3028) counts too.
    /// </summary>
    private static List<Trulic.Compiler.Diagnostics.Diagnostic> RaisedErrors(DocSnippet snippet, bool checkChanges = false)
    {
        var analysis = Errors(DocSnippetChecker.Diagnose(snippet.Code));
        return analysis.Count > 0
            ? analysis
            : Errors(RunSnippet(DocSnippetChecker.Prepare(snippet.Code),
                checkChanges || snippet.DemonstratedFailure == DiagnosticCodes.IndistinguishableMutationVariant, explore: true).Diagnostics);

        static List<Trulic.Compiler.Diagnostics.Diagnostic> Errors(IEnumerable<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics) =>
            diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error || d.Code == DiagnosticCodes.StateCannotOccur).ToList();
    }

    [Fact]
    public void AnExplanation_RaisesItsCodeAlone_AndCorrectsIt()
    {
        var snippets = AllSnippets(GoldenFile.RepoRoot()).ToLookup(s => s.RelativePath, StringComparer.Ordinal);
        Assert.Contains(DiagnosticCodes.UnprovenLanding, DiagnosticExplanations.Codes);

        foreach (var code in DiagnosticExplanations.Codes)
        {
            Assert.NotNull(DiagnosticExplanations.NameOf(code));
            var blocks = snippets[$"docs/explanations/{code}.md"].ToList();

            var failing = Assert.Single(blocks, b => b.DemonstratedFailure is not null);
            Assert.Equal([code], RaisedErrors(failing).Select(d => d.Code));

            // The gates of an `emit` block run its rows and refuse each error.
            var corrections = blocks.Where(b => b != failing).ToList();
            Assert.NotEmpty(corrections);
            Assert.All(corrections, b => Assert.True(b.RequiresEmit, Where(b)));
            Assert.All(corrections, b => Assert.Empty(RaisedErrors(b, checkChanges: code == DiagnosticCodes.IndistinguishableMutationVariant)));
        }
    }

    [Fact]
    public void FailureDemonstratingBlocks_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.DemonstratedFailure is not null)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedFailureDemonstrations.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void EveryDemonstratedFailure_NamesADeclaredDiagnosticCode()
    {
        // A misspelled code would never be raised, so the block's gate could
        // only ever fail — but a code the compiler has RETIRED reads the same
        // way, and the difference matters to whoever has to fix it. Naming it
        // here separates "the flag is wrong" from "the refusal stopped".
        var declared = typeof(DiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains(DiagnosticCodes.MissingRejectionVerification, declared);

        var unknown = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.DemonstratedFailure is not null && !declared.Contains(s.DemonstratedFailure))
            .Select(s => $"{s.RelativePath}#{s.BlockIndex}: {s.DemonstratedFailure}")
            .ToList();

        Assert.True(unknown.Count == 0,
            "Blocks naming a code no DiagnosticCodes field declares: " + string.Join(", ", unknown));
    }

    [Fact]
    public void NoBlock_IsBothIgnoredAndFailureDemonstrating()
    {
        // `ignore` says "nothing compiles this"; `fails` says "compile this and
        // insist it is refused". A block carrying both would resolve in favour
        // of `ignore` and demonstrate nothing — which is the exact shape the
        // `fails` flag exists to replace.
        var conflicting = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.IsIgnored && s.DemonstratedFailure is not null)
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(conflicting.Count == 0,
            "Blocks marked both `ignore` and `fails`: " + string.Join(", ", conflicting));
    }

    [Fact]
    public void NoBlock_IsBothIgnoredAndEmitGated()
    {
        // The two flags contradict: `ignore` says "do not check this", `emit`
        // says "check it harder". A block carrying both is an authoring mistake
        // that would silently resolve in favour of `ignore`.
        var conflicting = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.IsIgnored && s.RequiresEmit)
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(conflicting.Count == 0,
            "Blocks marked both `ignore` and `emit`: " + string.Join(", ", conflicting));
    }

    [Fact]
    public void EveryEmitGatedSnippet_EmitsCompilableCSharp()
    {
        // Analysis proves the SOURCE is true; it says nothing about the
        // C# the compiler generates from it. #586 shipped a documented `match`
        // guard whose emitted pattern Roslyn rejected — analysis was clean, the
        // generated code was not. A block that claims to be a complete,
        // copy-pasteable module is held to the stronger contract.
        var root = GoldenFile.RepoRoot();
        var snippets = AllSnippets(root).Where(s => s.RequiresEmit).ToList();
        var slotFailures = new string?[snippets.Count];

        Parallel.For(0, snippets.Count, index =>
        {
            var snippet = snippets[index];
            var where = $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})";
            var sb = new StringBuilder();

            var fatal = DocSnippetChecker.Check(snippet.Code);
            if (fatal.Count > 0)
            {
                sb.AppendLine($"{where} — failed analysis:");
                foreach (var d in fatal)
                    sb.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
                slotFailures[index] = sb.ToString();
                return;
            }

            // Parse the SAME source the checker just validated. Parsing
            // `snippet.Code` directly would skip the synthetic-header wrap and
            // throw an unhandled ParseException on a headerless flagged block,
            // replacing this method's actionable report with a stack trace.
            var (module, _) = TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code));
            if (module is null)
            {
                sb.AppendLine($"{where} — could not be parsed for emission.");
                slotFailures[index] = sb.ToString();
                return;
            }
            // Host code and the verification manifest form one compilation: the
            // manifest's Run delegates reference the emitted functions and types.
            var emitted = CSharpEmitter.Emit(module)
                .Concat(ManifestEmitter.Emit(module))
                .ToList();
            var compilation = RoslynReferences.CreateCompilation(
                emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));

            var errors = compilation.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count == 0)
                return;

            sb.AppendLine($"{where} — emitted C# does not compile:");
            foreach (var e in errors)
                sb.AppendLine($"    {e.Id}: {e.GetMessage()}");
            slotFailures[index] = sb.ToString();
        });

        var failures = new StringBuilder();
        foreach (var entry in slotFailures)
        {
            if (entry is not null)
                failures.Append(entry);
        }

        Assert.True(failures.Length == 0,
            "Documentation blocks marked ```trulic emit must emit compilable C#. "
            + "Fix the example, or drop the `emit` flag if the block is an "
            + $"illustrative fragment rather than a complete module.\n\n{failures}");
    }

    /// <summary>
    /// The doc locations whose rows are EXECUTED, with the number of rows each
    /// carries. Pinned exactly for the same reason as
    /// <see cref="ExpectedEmitGatedBlocks"/>: the population is derived from
    /// per-block flags, so a block leaving it — a dropped <c>emit</c>, a
    /// <c>no-verify</c> added, a deleted row — must fail here rather than
    /// quietly stop being checked.
    /// <para>
    /// The count is PER BLOCK rather than a corpus total, because a total
    /// cannot see a row moved from one executed block to another: every
    /// remaining row still verifies and the sum is unchanged, while a
    /// documented behaviour has lost its assertion.
    /// </para>
    /// </summary>
    private static readonly (string Identity, int Rows)[] ExpectedVerifyExecutedBlocks =
    [
        ("README.md#Commerce.Orders", 20),
        ("docs/guide/integration/README.md#Shop.Shipping", 8),
        ("docs/design-philosophy.md#Billing.Refusal", 3),
        ("docs/explanations/TRULIC3017.md#Shop.ConfirmedRates", 3),
        ("docs/explanations/TRULIC3020.md#Shop.CappedStock", 5),
        ("docs/explanations/TRULIC3020.md#Shop.RefusedStock", 4),
        ("docs/explanations/TRULIC3028.md#Site.SharedLock", 6),
        ("docs/guide/getting-started/README.md#Commerce.Orders", 4),
        ("docs/guide/language/README.md#Shop.Fees", 2),
        ("docs/guide/language/aliases.md#Shop.Seats", 7),
        ("docs/guide/language/arithmetic.md#Shop.Shares", 4),
        ("docs/guide/language/branching.md#Shop.Shipping", 7),
        ("docs/guide/language/capabilities.md#Shop.Offers", 3),
        ("docs/guide/language/collections.md#Shop.Access", 3),
        ("docs/guide/language/collections.md#Shop.Invoice", 6),
        ("docs/guide/language/collections.md#Shop.Prices", 19),
        ("docs/guide/complexity.md#Shop.ReturnWindow", 6),
        ("docs/guide/configuration.md#Shop.PickupFee", 2),
        ("docs/guide/language/coverage.md#Shop.Freight", 3),
        ("docs/guide/language/decisions.md#Shop.Payment", 2),
        ("docs/guide/language/documentation.md#Shop.Pickup", 6),
        ("docs/guide/language/events.md#Shop.Receipts", 6),
        ("docs/guide/language/evidence.md#Shop.Admission", 2),
        ("docs/guide/language/exploration.md#Shop.Rewards", 5),
        ("docs/guide/language/failures.md#Shop.Balance", 1),
        ("docs/guide/language/functions.md#Shop.Invoices", 5),
        ("docs/guide/language/governance.md#Shop.Badges", 2),
        ("docs/guide/language/host.md#Shop.Billing", 4),
        ("docs/guide/language/inference.md#Shop.Packing", 3),
        ("docs/guide/json.md#Shop.Dispatch", 2),
        ("docs/guide/language/machines.md#Shop.Returns", 8),
        ("docs/guide/language/modules.md#Shop.Delivery", 2),
        ("docs/guide/language/mutation.md#Shop.Parcels", 3),
        ("docs/guide/language/options.md#Shop.Profiles", 6),
        ("docs/guide/language/rejections.md#Shop.Reservations", 10),
        ("docs/guide/language/reuse.md#Shop.Postage", 8),
        ("docs/guide/language/rounding.md#Shop.Cash", 6),
        ("docs/guide/language/stdlib.md#Shop.Labels", 5),
        ("docs/guide/language/tags.md#Shop.Review", 2),
        ("docs/guide/language/text.md#Shop.Directory", 12),
        ("docs/guide/language/time.md#Shop.Renewals", 12),
        ("docs/guide/language/transactions.md#Shop.Settlement", 1),
        ("docs/guide/language/transitions.md#Shop.Captures", 1),
        ("docs/guide/language/transitions.md#Shop.Orders", 6),
        ("docs/guide/language/transitions.md#Shop.Tender", 5),
        ("docs/guide/language/traps.md#Shop.Payments", 1),
        ("docs/guide/language/types.md#Shop.Catalog", 7),
        ("docs/guide/language/updates.md#Shop.Cart", 2),
        ("docs/guide/language/verification.md#Shop.Lockers", 6),
        ("docs/guide/language/verification.md#Shop.Discounts", 16),
        ("docs/language-reference.md#Billing.Anniversary", 4),
        ("docs/language-reference.md#Billing.Windows", 3),
        ("docs/language-reference.md#Docs.Booking", 3),
        ("docs/language-reference.md#Docs.BookingNow", 3),
        ("docs/language-reference.md#Docs.Callbacks", 2),
        ("docs/language-reference.md#Docs.AliasLanding", 4),
        ("docs/language-reference.md#Docs.AliasVerification", 2),
        ("docs/language-reference.md#Docs.BareConstruction", 2),
        ("docs/language-reference.md#Docs.BareVariant", 4),
        ("docs/language-reference.md#Docs.BareVariantOneUnion", 1),
        ("docs/language-reference.md#Docs.CaseList", 3),
        ("docs/language-reference.md#Docs.ChainedDivision", 4),
        ("docs/language-reference.md#Docs.CommandEvents", 1),
        ("docs/language-reference.md#Docs.Constants", 5),
        ("docs/language-reference.md#Docs.ContextualVerification", 3),
        ("docs/language-reference.md#Docs.CopyACase", 2),
        // §4.8.7's two measured division figures: the reference states them as
        // rows a run produces rather than as prose nothing re-takes.
        ("docs/language-reference.md#Docs.DecimalDivision", 2),
        ("docs/language-reference.md#Docs.DecoratedMachine", 5),
        // §7.2 (#1374): an emitted event, and a rejection that discards one.
        ("docs/language-reference.md#Docs.Events", 2),
        ("docs/language-reference.md#Docs.ExactSettlement", 3),
        ("docs/language-reference.md#Docs.Facts", 4),
        ("docs/language-reference.md#Docs.GenericExample", 1),
        // §3.6.1's guarded arrows (#744): two chains, a row per target and
        // the `otherwise` rejection, and the claim about `Fail` (§6.9.6).
        ("docs/language-reference.md#Docs.GuardedArrows", 5),
        ("docs/language-reference.md#Docs.GuardedSplit", 2),
        ("docs/language-reference.md#Docs.HandlingForm", 6),
        ("docs/language-reference.md#Docs.IfChains", 6),
        ("docs/language-reference.md#Docs.Inference", 3),
        ("docs/language-reference.md#Docs.LetUseLands", 1),
        ("docs/language-reference.md#Docs.LetUses", 1),
        ("docs/language-reference.md#Docs.Mail", 2),
        ("docs/language-reference.md#Docs.MapEntries", 3),
        ("docs/language-reference.md#Docs.MapLiteral", 1),
        // §3.10's guard (#1360): a `Some` row reads the payload, a `None` row
        // takes the early return.
        ("docs/language-reference.md#Docs.OptionGuard", 2),
        ("docs/language-reference.md#Docs.OptionOrder", 3),
        ("docs/language-reference.md#Docs.OptionPayload", 1),
        ("docs/language-reference.md#Docs.PackModulo", 3),
        // §7.4 (#1374): a caller emits its callee's events in order.
        ("docs/language-reference.md#Docs.Propagation", 2),
        ("docs/language-reference.md#Docs.ReadModel", 2),
        ("docs/language-reference.md#Docs.RejectsRows", 8),
        ("docs/language-reference.md#Docs.Rounding", 5),
        // §4.7.6's field pattern over a built-in scalar (#1249): a string's
        // `Length` counts code points.
        ("docs/language-reference.md#Docs.ScalarFieldPattern", 3),
        ("docs/language-reference.md#Docs.ShippingRows", 4),
        ("docs/language-reference.md#Docs.SlotCaseNamed", 1),
        ("docs/language-reference.md#Docs.Tender", 3),
        ("docs/language-reference.md#Docs.TernaryConditional", 2),
        ("docs/language-reference.md#Docs.Traceability", 6),
        ("docs/language-reference.md#Docs.TraitJoin", 2),
        // §3.6.1's type cases (#744 with #1241, D8): three command rows and
        // three rows of facts.
        ("docs/language-reference.md#Docs.TypeCases", 6),
        // §3.6.1's union machine (#744): the review path and two refusals.
        ("docs/language-reference.md#Docs.UnionMachine", 4),
        ("docs/language-reference.md#Docs.VerificationLayout", 1),
        ("docs/language-reference.md#Docs.Verify.Limit", 2),
        ("docs/language-reference.md#Docs.Verify.Max", 4),
        ("docs/language-reference.md#Docs.Wrapping", 2),
        ("docs/language-reference.md#Examples.DecisionOrder", 4),
        ("docs/language-reference.md#Refunds", 2),
        ("docs/language-reference.md#Shop.Shipping", 4),
        ("docs/guide/modeling.md#Guide.Discounts", 2),
        ("docs/guide/tooling/README.md#Fees", 4),
        ("docs/guide/tooling/README.md#Postage", 2),
        ("docs/guide/tooling/README.md#Request", 6),
        ("docs/guide/tooling/README.md#Shop", 4),
        ("docs/guide/modeling.md#Guide.SafeDivide", 4),
        ("docs/guide/integration/README.md#Guide.Trials", 6),
        ("docs/guide/modeling.md#Risk.Policy", 2),
    ];

    [Fact]
    public void VerifyExecutedBlocks_AreExactlyTheExpectedSet()
    {
        var actual = ExecutedSnippets(GoldenFile.RepoRoot())
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            ExpectedVerifyExecutedBlocks.Select(b => b.Identity).OrderBy(s => s, StringComparer.Ordinal),
            actual);
    }

    /// <summary>
    /// The doc locations carrying <c>no-verify</c>: none. The flag is the way
    /// an executed block states that its rows cannot run (ADR-0017), and no
    /// block in the corpus has that reason. An empty ENUMERATED set still
    /// gates — exact equality reddens the moment anyone takes the flag — which
    /// is what makes a future entry a stated decision rather than a quiet one.
    /// </summary>
    private static readonly string[] ExpectedVerifyExecutionOptOuts = [];

    [Fact]
    public void VerifyExecutionOptOuts_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.SkipsVerifyExecution)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedVerifyExecutionOptOuts.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void EveryVerifyExecutionOptOut_IsEmitGatedAndCarriesRows()
    {
        // Two conditions, and the flag means nothing without both. Only `emit`
        // blocks are in the executed set, so anywhere else the flag subtracts
        // nothing while reading like a granted exemption — which also refuses
        // `ignore` + `no-verify`, since NoBlock_IsBothIgnoredAndEmitGated
        // refuses the `ignore` + `emit` half. And ADR-0017 admits the flag only
        // for rows that CANNOT run, so a block that carries none has nothing to
        // exempt: deleting the rows and taking the flag would be the silent
        // skip with a flag on it, which is the thing this gate removes.
        var misplaced = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => !OptOutIsWellFormed(s))
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(misplaced.Count == 0,
            "Blocks marked `no-verify` without `emit`, or with no rows to exempt: "
            + string.Join(", ", misplaced));
    }

    [Fact]
    public void EveryExecutedSnippet_VerifyRowsHold()
    {
        // Compilation cannot reach a row's verdict, because a row asserts a
        // value (ADR-0017 — a `verify` row in a doc is executed, not compiled).
        var failures = new StringBuilder();
        var expectedRows = ExpectedVerifyExecutedBlocks.ToDictionary(b => b.Identity, b => b.Rows);
        var visited = new List<string>();

        foreach (var (snippet, run) in ExecutedRuns.Value)
        {
            var where = Where(snippet);

            // Errors are reported whether or not rows ran. The two gates in
            // VerifyRunner return no results at all, so an aborted run reads
            // exactly like a snippet with nothing to check; the phases after
            // execution keep their results, and those rows still owe a verdict.
            var errors = run.Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count > 0)
            {
                failures.AppendLine($"{where} — `trulic compile` reported errors:");
                foreach (var d in errors)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
            }

            var rows = AuthoredRows(run).ToList();
            if (rows.Count == 0)
            {
                failures.AppendLine(errors.Count > 0
                    ? $"{where} — no row ran; an error above aborted the run before execution."
                    : $"{where} — is in the executed set and produced no row. "
                      + "Add rows. `no-verify` is not the remedy: it is for rows that "
                      + "CANNOT run (ADR-0017).");
                continue;
            }

            // Per block, so a row moved between two executed blocks fails here
            // rather than leaving a corpus total unchanged.
            var identity = Identity(snippet);
            visited.Add(identity);
            if (expectedRows.TryGetValue(identity, out var expected) && expected != rows.Count)
                failures.AppendLine(
                    $"{where} — ran {rows.Count} rows, expected {expected}. The block gained or "
                    + "lost rows: update ExpectedVerifyExecutedBlocks, and check it still "
                    + "demonstrates what the prose beside it claims.");
            foreach (var row in rows.Where(r => r.State != VerificationState.Verified))
            {
                failures.AppendLine(
                    $"{where} — row {row.EntryName} is {row.State}"
                    + (row.Reason is { } reason ? $" ({reason})" : string.Empty) + ".");
                if (row.Expected is not null || row.Actual is not null)
                    failures.AppendLine($"    expected {row.Expected}, actual {row.Actual}");
                if (!string.IsNullOrEmpty(row.Message))
                    failures.AppendLine($"    {row.Message}");
            }
        }

        Assert.True(failures.Length == 0,
            "Documentation blocks marked ```trulic emit must have their rows hold. "
            + "The prose beside a failing row is describing behaviour the toolchain no "
            + $"longer has.\n\n{failures}");

        // The loop above passes vacuously on an empty executed set, and skips
        // its count check for any block the table does not name.
        Assert.Equal(
            expectedRows.Keys.OrderBy(k => k, StringComparer.Ordinal),
            visited.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>
    /// The whole-module claims the executed set produces that REFUSE, by
    /// identity. A refusal that stops and a new one that starts in the same
    /// change leave every tally where it was, so a count alone is blind to a
    /// swap — the same reason the sibling pins name blocks rather than counting
    /// them. Only the refusals are named: a <c>Verified</c> claim is pinned by
    /// count, since one turning into another is not a verdict anyone loses.
    /// </summary>
    private static readonly string[] ExpectedRefusedClaims =
    [
        "docs/guide/getting-started/README.md#vc.check.Email",
    ];

    [Fact]
    public void ClaimsBesideTheRows_AreCountedNotHidden()
    {
        // An executed snippet also produces whole-module VCs (ADR-0003), and
        // this gate deliberately holds a document to its own rows: a
        // synthesised claim is not something the document says. Discarding them
        // silently is the other half of that choice, and it is the half that
        // reports green — a refusal is warning-severity, so the error filter
        // drops it a second time.
        var claims = ExecutedRuns.Value
            .SelectMany(r => r.Run.Results.Select(x => (r.Snippet, Result: x)))
            .Where(x => x.Result.Claim != ModuleVcClaim.None)
            .ToList();

        // Failed is a defect the generator found in a documented module and
        // Unverified is one it could not settle. Neither is an accepted limit,
        // so neither is countable: they are asserted absent.
        var unsettled = claims
            .Where(x => x.Result.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(x => $"{x.Snippet.RelativePath}#{x.Result.EntryName} [{x.Result.State}]")
            .ToList();
        Assert.True(unsettled.Count == 0, string.Join(", ", unsettled));

        // Refused is the toolchain declining out loud, which is a verdict a
        // documented module may carry — named here so it cannot be traded for
        // a different one.
        var refused = claims
            .Where(x => x.Result.State == VerificationState.Refused)
            .Select(x => $"{x.Snippet.RelativePath}#{x.Result.EntryName}")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(ExpectedRefusedClaims.OrderBy(x => x, StringComparer.Ordinal), refused);

        Assert.Equal(68, claims.Count(x => x.Result.State == VerificationState.Verified));
        Assert.Equal(69, claims.Count);
    }

    [Fact]
    public void RowsOutsideTheExecutedSet_AreCountedNotHidden()
    {
        // The gate reaches `emit` blocks only (ADR-0017), so most documented
        // rows are outside it — and a gate that does not measure its own reach
        // is the shape #864 names. This is that measurement.
        var all = AllSnippets(GoldenFile.RepoRoot()).ToList();
        var executed = ExecutedSnippets(all).ToHashSet();
        var unexecuted = all.Where(s => s.DeclaresRows && !executed.Contains(s)).ToList();

        // Each category reads its own flag rather than being the residual of
        // the others, so two of them can claim the same block and the total
        // then disagrees with the parts. A block in NO category is impossible:
        // `checkedOnly` is the complement of the other three.
        var ignored = unexecuted.Count(s => s.IsIgnored);
        var demonstratesFailure = unexecuted.Count(s => s.DemonstratedFailure is not null);
        var optedOut = unexecuted.Count(s => s.SkipsVerifyExecution);
        var checkedOnly = unexecuted.Count(s =>
            !s.IsIgnored && s.DemonstratedFailure is null && !s.SkipsVerifyExecution);

        Assert.Equal(24, ignored);
        Assert.Equal(18, demonstratesFailure);
        Assert.Equal(0, optedOut);
        Assert.Equal(8, checkedOnly);
        Assert.Equal(50, unexecuted.Count);
    }

    /// <summary>
    /// Whether a block's opt-out is one ADR-0017 admits: only an <c>emit</c>
    /// block is in the executed set, and only rows that exist can be exempted.
    /// Shared so the corpus sweep and the synthetic fixtures below read the
    /// same rule — the corpus carries no instance, so it cannot exercise it.
    /// </summary>
    private static bool OptOutIsWellFormed(DocSnippet snippet) =>
        !snippet.SkipsVerifyExecution || (snippet.RequiresEmit && snippet.DeclaresRows);

    [Fact]
    public void AnOptedOutBlock_LeavesTheExecutedSet()
    {
        // No block in the corpus carries `no-verify`, so every corpus-wide
        // assertion about it passes with the flag removed from the extractor
        // entirely. A synthetic block is what can fail: it holds `emit` and the
        // rows fixed, and varies only the opt-out.
        const string markdown =
            "```trulic emit\nmodule Docs.Runs\n\npure F(): Boolean\n{\n  return true;\n\n  verify \"holds\" { () == true }\n}\n```\n\n"
            + "```trulic emit no-verify\nmodule Docs.OptedOut\n\npure F(): Boolean\n{\n  return true;\n\n  verify \"holds\" { () == true }\n}\n```\n";

        var snippets = DocSnippetExtractor.Extract("docs/synthetic.md", markdown);
        Assert.Equal(2, snippets.Count);
        Assert.All(snippets, s => Assert.True(s.RequiresEmit));
        Assert.All(snippets, s => Assert.True(s.DeclaresRows));
        Assert.All(snippets, s => Assert.True(OptOutIsWellFormed(s)));

        var executed = ExecutedSnippets(snippets).ToList();
        Assert.Single(executed);
        Assert.False(executed[0].SkipsVerifyExecution);
    }

    [Fact]
    public void ARowlessBlock_CannotBuyTheOptOut()
    {
        // ADR-0017 admits `no-verify` only for rows that CANNOT run, so a block
        // carrying none has nothing to exempt: deleting the rows and taking the
        // flag is the silent skip with a flag on it. The corpus cannot show
        // this either way, since no block carries the flag at all.
        const string markdown =
            "```trulic emit no-verify\nmodule Docs.NoRows\n```\n\n"
            + "```trulic no-verify\nmodule Docs.NotEmitted\n\npure F(): Boolean\n{\n  return true;\n\n  verify \"holds\" { () == true }\n}\n```\n";

        var snippets = DocSnippetExtractor.Extract("docs/synthetic.md", markdown);
        Assert.Equal(2, snippets.Count);
        Assert.All(snippets, s => Assert.True(s.SkipsVerifyExecution));

        // The first has `emit` and no rows; the second has rows and no `emit`.
        Assert.False(snippets[0].DeclaresRows);
        Assert.False(snippets[1].RequiresEmit);
        Assert.All(snippets, s => Assert.False(OptOutIsWellFormed(s)));
    }

    private static string Where(DocSnippet snippet) =>
        $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})";

    /// <summary>
    /// The rows the document's author WROTE — <c>verify</c>, with or without
    /// <c>forall</c> — which is what <see cref="ModuleVcClaim.None"/>
    /// selects. The whole-module VCs a run also produces carry a claim and are
    /// counted by <see cref="ClaimsBesideTheRows_AreCountedNotHidden"/>.
    /// <para>
    /// Nothing here reads an entry NAME. The dispatcher prefixes a forall row
    /// with <c>forall_</c>, and so is a verify row on a function someone spelled
    /// <c>forall_Something</c>; classifying by that prefix would drop a real
    /// row's verdict on a name collision.
    /// </para>
    /// </summary>
    private static IEnumerable<VerificationResult> AuthoredRows(VerifyRun run) =>
        run.Results.Where(r => r.Claim == ModuleVcClaim.None);

    /// <summary>
    /// The executed set, run once and shared: each snippet is a full in-process
    /// pipeline, and the tests above ask different questions of the same run.
    /// </summary>
    private static readonly Lazy<IReadOnlyList<(DocSnippet Snippet, VerifyRun Run)>> ExecutedRuns =
        new(() =>
        {
            var snippets = ExecutedSnippets(GoldenFile.RepoRoot()).ToList();
            var runs = new (DocSnippet Snippet, VerifyRun Run)[snippets.Count];
            Parallel.For(0, snippets.Count, index =>
            {
                var snippet = snippets[index];
                runs[index] = (snippet, RunSnippet(DocSnippetChecker.Prepare(snippet.Code)));
            });
            return runs;
        });

    /// <summary>
    /// One snippet through the shipped <c>trulic compile</c> pipeline. The
    /// runner is path-based, so the snippet is written to a temp file.
    /// <c>cacheRoot</c> stays null so nothing is read from or written to a
    /// proof cache and each run discharges from scratch.
    /// <para>
    /// The file name is fixed rather than taken from the module header: a
    /// module name costs a parse this method would then have to interpret, and
    /// a snippet that will not parse is one whose diagnostics the runner
    /// already reports better than a pre-parse can. The two need not agree
    /// outside folder mode (ADR-0014).
    /// </para>
    /// </summary>
    private static VerifyRun RunSnippet(string prepared, bool checkChanges = false, bool explore = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-doc-snippet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "snippet.trulic");
            File.WriteAllText(path, prepared);
            var run = VerifyRunner.RunFiles([path], cacheRoot: null);
            if (explore)
                run = run with
                {
                    Diagnostics = [.. run.Diagnostics, .. ProjectExploration.RunProject(run, new(), default).SelectMany(check => check.Diagnostics)],
                };
            if (!checkChanges) return run;
            var gate = MutationGateRunner.Run(dir, Trulic.Compiler.Config.TrulicProjectConfig.Empty, run,
                updateBaseline: false, hasErrorDiagnostics: false, hasFailingStates: false);
            Assert.Equal(MutationGateStatus.Completed, gate.Status);
            Assert.True(gate.MeasuredVariants > 0);
            Assert.Null(gate.LossMessage);
            return run with { Diagnostics = [.. run.Diagnostics, .. gate.Diagnostics!.Select(item => item.Diagnostic)] };
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static IEnumerable<DocSnippet> ExecutedSnippets(string root) =>
        ExecutedSnippets(AllSnippets(root));

    private static IEnumerable<DocSnippet> ExecutedSnippets(IEnumerable<DocSnippet> snippets) =>
        snippets.Where(s => s.RequiresEmit && !s.SkipsVerifyExecution);

    internal static IEnumerable<DocSnippet> AllSnippets(string root) =>
        DocMarkdownFiles(root).SelectMany(file =>
            DocSnippetExtractor.Extract(
                Path.GetRelativePath(root, file).Replace('\\', '/'),
                File.ReadAllText(file)));

    // Filesystem path case behavior: Linux paths are case-sensitive, Windows and
    // macOS are case-insensitive. Match the host so the docs/generated exclusion
    // holds regardless of how the enumerated path's case happens to be reported.
    private static readonly StringComparison PathPrefixComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static IEnumerable<string> DocMarkdownFiles(string root)
    {
        // docs/generated/** is machine-emitted from real .trulic sources that
        // already pass the compiler, and is separately pinned by the docs-drift
        // gate. Its per-declaration pages are fragments by construction (a shape
        // without its dependencies), so exclude it — this gate is for the
        // hand-authored reference and guides.
        var generated = Path.Combine(root, "docs", "generated") + Path.DirectorySeparatorChar;
        var docs = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(generated, PathPrefixComparison));
        var skills = Directory.EnumerateFiles(Path.Combine(root, "skills"), "*.md", SearchOption.AllDirectories);
        var readme = Path.Combine(root, "README.md");
        var all = docs.Concat(skills);
        return File.Exists(readme) ? all.Append(readme) : all;
    }
}
