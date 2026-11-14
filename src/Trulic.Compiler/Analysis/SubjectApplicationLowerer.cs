using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Lowers the verify subject keyword <c>it</c> (ADR-0012) to a
/// concrete application of the block's attached function. Every
/// <c>it(args)</c> (an <see cref="ItExpr"/> applied via a
/// <see cref="CallExpr"/>) — and a bare <c>it</c> for a zero-argument subject —
/// becomes <c>Subject(args)</c>, a call whose target is produced by the caller's
/// <c>makeTarget</c> factory. Two callers supply two targets:
/// <list type="bullet">
///   <item>codegen (<c>ManifestEmitter</c>, through
///   <see cref="LowerModuleForEmission"/>) qualifies the call to the emitted
///   functions class so the manifest compiles;</item>
///   <item>the property tier (forall discharge) uses a bare name,
///   which the SMT encoder and the sampler both resolve by inlining the
///   same-module function.</item>
/// </list>
/// Both callers lower a WHOLE MODULE, ahead of the rewrite that types its
/// expressions: a resolver must give one answer for <c>it(args)</c> whatever
/// phase it runs in, and a resolver that meets the un-lowered node declines it
/// and drops the fallback a closed switch still needs (#651).
/// The leading subject application of a row (<c>(args)</c> sugar or explicit
/// <c>it(args)</c>) is destructured by the parser into
/// <see cref="VerifyAssertion.Inputs"/> and never becomes an <see cref="ItExpr"/>;
/// this lowerer only rewrites the remaining occurrences — inside an input
/// expression (nested <c>it</c>) or inside the expectation.
/// </summary>
public static class SubjectApplicationLowerer
{
    /// <summary>
    /// Lowers every function's verify rows so each
    /// <c>it</c> becomes a bare-name call to the enclosing function
    /// (<c>it(b, a)</c> → <c>Name(b, a)</c>). The property tier's SMT encoder and
    /// sampler both resolve a same-module call by inlining that function, so this
    /// makes real algebraic-property claims (commutativity, idempotence)
    /// dischargeable. Applied as a module normalization at the discharge seam,
    /// alongside UFCS rewriting.
    /// </summary>
    public static ModuleDecl LowerModuleForProperties(ModuleDecl module) =>
        LowerModule(module, fn => loc => new IdentifierExpr(fn.Name, loc), includeClaims: true, labelsCapabilities: false);

    /// <summary>
    /// Lowers every function's verify rows for CODE GEN: each <c>it</c> becomes
    /// a call qualified to <paramref name="functionsClass"/>, the class the
    /// module's functions emit into, so the manifest — a static class of its own
    /// — resolves the name.
    /// <para>
    /// <c>ManifestEmitter</c> applies this BEFORE <c>UfcsRewriter.RewriteModule</c>
    /// so the rewrite types the lowered call and reads the EMITTED return shape
    /// off it (a <c>rejects</c> callee's <c>Result&lt;T, E&gt;</c>, an emitting
    /// callee's <c>DomainOutcome&lt;T&gt;</c>). Lowering after the rewrite left
    /// the subject an <see cref="ItExpr"/> application that no case could type,
    /// so a <c>match it(x)</c> over a Boolean subject lost its annotation and
    /// took the appended fallback into a closed switch (CS8510, #651).
    /// </para>
    /// <para>
    /// Claim rows are left alone: the manifest DESCRIBES a forall claim
    /// (ADR-0024) and emits no expression for one.
    /// </para>
    /// <para>
    /// Each capability the call passes is labelled with its name, as a row's
    /// labelled capability input is (<see cref="WithCapabilities"/>), so the
    /// emitter converts it at that capability's type and passes the run's
    /// value for one the application leaves out.
    /// </para>
    /// </summary>
    public static ModuleDecl LowerModuleForEmission(ModuleDecl module, string functionsClass) =>
        LowerModule(
            module,
            fn => loc => new QualifiedIdentifierExpr(new[] { functionsClass, fn.Name }, loc),
            includeClaims: false,
            labelsCapabilities: true);

    private static ModuleDecl LowerModule(
        ModuleDecl module,
        Func<FunctionDecl, Func<SourceLocation, AstNode>> makeTarget,
        bool includeClaims,
        bool labelsCapabilities)
    {
        var declarations = module.Declarations
            .Select(d => d is FunctionDecl fn ? LowerFunction(fn, makeTarget(fn), includeClaims, labelsCapabilities) : d)
            .ToList();
        return module with { Declarations = declarations };
    }

    private static FunctionDecl LowerFunction(
        FunctionDecl fn, Func<SourceLocation, AstNode> mk, bool includeClaims, bool labelsCapabilities)
    {
        var claimBlocks = includeClaims && fn.ForallBlocks.Count > 0;
        if (fn.VerifyBlocks.Count == 0 && !claimBlocks)
            return fn;

        var subject = new Subject(fn, mk, labelsCapabilities);
        var verifyBlocks = fn.VerifyBlocks
            .Select(b => b with { Assertions = b.Assertions.Select(a => Lower(a, subject)).ToList() })
            .ToList();

        if (!includeClaims)
            return fn with { VerifyBlocks = verifyBlocks };

        return fn with
        {
            VerifyBlocks = verifyBlocks,
            ForallBlocks = fn.ForallBlocks
                .Select(p => p with { Assertions = p.Assertions.Select(a => Lower(a, subject)).ToList() }).ToList(),
        };
    }

    /// <summary>The function under test, the call target its applications
    /// lower to, and whether their capabilities are labelled.</summary>
    private sealed record Subject(FunctionDecl UnderTest, Func<SourceLocation, AstNode> Make, bool LabelsCapabilities = false);

    /// <summary>
    /// Rewrites every application of <paramref name="underTest"/> in an
    /// assertion's inputs and expectation (<see cref="AppliedFunction"/>) to a
    /// concrete call to the subject built by <paramref name="makeTarget"/>.
    /// Both module entry points above lower a whole module through this, and it
    /// is the per-row seam <c>SubjectApplicationLowererTests</c> drives.
    /// </summary>
    internal static VerifyAssertion Lower(
        VerifyAssertion assertion, FunctionDecl underTest, Func<SourceLocation, AstNode> makeTarget) =>
        Lower(assertion, new Subject(underTest, makeTarget));

    private static VerifyAssertion Lower(VerifyAssertion assertion, Subject mk)
    {
        var inputs = assertion.Inputs.Select(i => Rewrite(i, mk)).ToList();
        var expected = LowerExpectation(assertion.Expected, mk);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    /// <summary>True when any <c>it</c> occurs outside the leading subject
    /// application. The observable behind "no <c>it</c> survives lowering":
    /// <c>SubjectApplicationLowererTests</c> asserts it of every fixture before
    /// and after <see cref="Lower"/>, so a node kind the rewrite below forgets
    /// fails there instead of reaching an emitter.</summary>
    internal static bool ContainsIt(VerifyAssertion assertion) =>
        assertion.Inputs.Any(ContainsIt) || ExpectationContainsIt(assertion.Expected);

    private static VerifyExpectation LowerExpectation(VerifyExpectation e, Subject mk)
    {
        return e with
        {
            EqualityValue = e.EqualityValue is null ? null : Rewrite(e.EqualityValue, mk),
            RejectsValue = e.RejectsValue is null ? null : Rewrite(e.RejectsValue, mk),
            EmitsValues = e.EmitsValues?.Select(v => Rewrite(v, mk)).ToList(),
            PatternItems = e.PatternItems?.Select(p => LowerPatternItem(p, mk)).ToList(),
        };
    }

    private static VerifyPatternItem LowerPatternItem(VerifyPatternItem item, Subject mk) =>
        item with
        {
            Field = item.Field is null ? null : (FieldAssignment)Rewrite(item.Field, mk),
            Predicate = item.Predicate is null ? null : Rewrite(item.Predicate, mk),
        };

    /// <summary>
    /// The function <paramref name="node"/> applies with the subject keyword, or
    /// null: <c>it(args)</c>, or a bare <c>it</c> when <paramref name="underTest"/>
    /// takes no arguments (language reference §4.2). Every reader that asks
    /// whether a subject keyword is a call asks here: the Typer, this lowerer,
    /// the rules that judge a row's calls, and the arity rule
    /// (<see cref="CallArityAnalyzer"/>), which refuses a bare <c>it</c> this
    /// declines.
    /// </summary>
    internal static FunctionDecl? AppliedFunction(AstNode node, FunctionDecl? underTest) =>
        underTest is not null
        && (node is CallExpr { Target: ItExpr } || (node is ItExpr && underTest.Params.Count == 0))
            ? underTest
            : null;

    /// <summary>
    /// The arguments of an application of <paramref name="underTest"/> with
    /// each capability labelled by its name: a written argument pairs with the
    /// slot a row input at its position fills
    /// (<see cref="Binding.Typer.PositionalRowSlot(FunctionDecl, int)"/>), and
    /// a <c>contextual</c> function's capability left out is labelled with
    /// <c>None</c>, which the emitter passes as the value the run supplies
    /// (<c>ManifestEmitter.CapabilityContextAccess</c>), the default a row's
    /// leading inputs take for it. A row cannot label an argument, and no
    /// capability's type holds <c>None</c>, so neither is the author's.
    /// </summary>
    private static List<AstNode> WithCapabilities(List<AstNode> written, FunctionDecl underTest, SourceLocation at)
    {
        var arguments = new List<AstNode>(written.Count);
        for (var i = 0; i < written.Count; i++)
            arguments.Add(Binding.Typer.PositionalRowSlot(underTest, i) is (_, var name, Binding.RowSlotKind.Capability)
                ? new FieldAssignment([name], written[i], written[i].Location)
                : written[i]);
        foreach (var name in LeftOut(underTest, written.Count))
            arguments.Add(new FieldAssignment([name], new NoneExpr(at), at));
        return arguments;
    }

    /// <summary>
    /// The capabilities the subject applications in <paramref name="assertion"/>,
    /// past its leading inputs, leave to the value the run supplies. The trust
    /// report counts them beside the capabilities the leading inputs leave out.
    /// </summary>
    internal static IEnumerable<string> CapabilitiesLeftOut(VerifyAssertion assertion, FunctionDecl underTest) =>
        Binding.ExpressionRootEnumerator.RootsOf(assertion)
            .SelectMany(root => WrittenCounts(root.Node, underTest))
            .SelectMany(written => LeftOut(underTest, written));

    /// <summary>How many arguments each subject application under
    /// <paramref name="node"/> writes. The <c>it</c> an application calls is
    /// not a second, bare one.</summary>
    private static IEnumerable<int> WrittenCounts(AstNode node, FunctionDecl underTest)
    {
        if (AppliedFunction(node, underTest) is not null)
            yield return node is CallExpr applied ? applied.Arguments.Count : 0;
        var children = node is CallExpr { Target: ItExpr } application ? application.Arguments : AstWalk.EvaluatedChildren(node);
        foreach (var child in children)
            foreach (var written in WrittenCounts(child, underTest))
                yield return written;
    }

    /// <summary>The capabilities of a <c>contextual</c> function past the
    /// first <paramref name="written"/> positions of a row's inputs.</summary>
    private static IEnumerable<string> LeftOut(FunctionDecl underTest, int written)
    {
        if (underTest.Kind != FunctionKind.Contextual)
            yield break;
        for (var i = written; Binding.Typer.PositionalRowSlot(underTest, i) is (_, var name, var kind); i++)
            if (kind == Binding.RowSlotKind.Capability)
                yield return name;
    }

    private static bool ExpectationContainsIt(VerifyExpectation e) =>
        (e.EqualityValue is not null && ContainsIt(e.EqualityValue))
        || (e.RejectsValue is not null && ContainsIt(e.RejectsValue))
        || (e.EmitsValues is not null && e.EmitsValues.Any(ContainsIt))
        || (e.PatternItems is not null && e.PatternItems.Any(p =>
            (p.Field is not null && ContainsIt(p.Field)) || (p.Predicate is not null && ContainsIt(p.Predicate))));

    // The subject keyword occurs anywhere `it` sits under a node. Reuse the
    // shared AstWalk.Children traversal so a new AST node kind can never be
    // silently omitted from the search (the omission class behind #534).
    private static bool ContainsIt(AstNode node) =>
        node is ItExpr || AstWalk.Children(node).Any(ContainsIt);

    /// <summary>
    /// Structurally rewrites <paramref name="node"/>, replacing each
    /// application of the subject with a concrete subject call. Recurses through
    /// every expression form a verify row can carry.
    /// </summary>
    private static AstNode Rewrite(AstNode node, Subject mk)
    {
        switch (node)
        {
            case CallExpr { Target: ItExpr } or ItExpr when AppliedFunction(node, mk.UnderTest) is not null:
            {
                var written = node is CallExpr applied
                    ? applied.Arguments.Select(a => Rewrite(a, mk)).ToList()
                    : new List<AstNode>();
                return new CallExpr(
                    mk.Make(node.Location),
                    mk.LabelsCapabilities ? WithCapabilities(written, mk.UnderTest, node.Location) : written,
                    node.Location);
            }

            case CallExpr call:
                return call with
                {
                    Target = Rewrite(call.Target, mk),
                    Arguments = call.Arguments.Select(a => Rewrite(a, mk)).ToList(),
                };

            case BinaryExpr bin:
                return bin with { Left = Rewrite(bin.Left, mk), Right = Rewrite(bin.Right, mk) };

            case UnaryExpr un:
                return un with { Operand = Rewrite(un.Operand, mk) };

            case MemberAccessExpr ma:
                return ma with { Object = Rewrite(ma.Object, mk) };

            case IndexExpr idx:
                return idx with { Collection = Rewrite(idx.Collection, mk), Index = Rewrite(idx.Index, mk) };

            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => Rewrite(e, mk)).ToList() };

            case IfExpr ife:
                return ife with
                {
                    Condition = Rewrite(ife.Condition, mk),
                    ThenBranch = Rewrite(ife.ThenBranch, mk),
                    ElseBranch = Rewrite(ife.ElseBranch, mk),
                };

            case SomeExpr some:
                return some with { Value = Rewrite(some.Value, mk) };

            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = Rewrite(rounded.Operand, mk),
                    Increment = rounded.Increment is null ? null : Rewrite(rounded.Increment, mk),
                };

            case LambdaExpr lambda:
                return lambda with { Body = Rewrite(lambda.Body, mk) };

            case WithExpr with:
                return with with
                {
                    Base = Rewrite(with.Base, mk),
                    Assignments = with.Assignments.Select(a => Rewrite(a, mk)).ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments.Select(a => (FieldAssignment)Rewrite(a, mk)).ToList(),
                };

            case FieldAssignment fa:
                return fa with { Value = Rewrite(fa.Value, mk) };

            case IndexedFieldAssignment ifa:
                // A deep-path `with` update (`Items[i].Qty: it(1)`) carries `it`
                // in an index expression or the assigned value.
                return ifa with
                {
                    Segments = ifa.Segments
                        .Select(s => s.Index is null ? s : s with { Index = Rewrite(s.Index, mk) }).ToList(),
                    Value = Rewrite(ifa.Value, mk),
                };

            case MatchExpr match:
                return match with
                {
                    Subject = Rewrite(match.Subject, mk),
                    Arms = match.Arms.Select(arm => arm with
                    {
                        Guard = arm.Guard is null ? null : Rewrite(arm.Guard, mk),
                        Body = Rewrite(arm.Body, mk),
                    }).ToList(),
                };

            case TableExpr table:
                return table with
                {
                    InputVars = table.InputVars.Select(v => Rewrite(v, mk)).ToList(),
                    Rows = table.Rows.Select(row => row with { Result = Rewrite(row.Result, mk) }).ToList(),
                };

            // Statement forms a match-arm body / block can wrap an expression in
            // (an arm body parses to an ExprStatement or ReturnStatement). Kept
            // in lockstep with the AstWalk.Children set ContainsIt walks so an
            // `it` can never be detected but left un-rewritten.
            case Block block:
                return block with
                {
                    Statements = block.Statements.Select(s => Rewrite(s, mk)).ToList(),
                    TrailingExpr = block.TrailingExpr is null ? null : Rewrite(block.TrailingExpr, mk),
                };

            case ExprStatement exprStmt:
                return exprStmt with { Expression = Rewrite(exprStmt.Expression, mk) };

            case ReturnStatement ret:
                return ret with { Value = Rewrite(ret.Value, mk) };

            case LetStatement let:
                return let with { Value = Rewrite(let.Value, mk) };

            case IfStatement ifs:
                return ifs with
                {
                    Condition = Rewrite(ifs.Condition, mk),
                    ThenBlock = (Block)Rewrite(ifs.ThenBlock, mk),
                    ElseBlock = ifs.ElseBlock is null ? null : (Block)Rewrite(ifs.ElseBlock, mk),
                };

            case EmitStatement emit:
                return emit with { Event = Rewrite(emit.Event, mk) };

            case RejectStatement rej:
                return rej with { Error = Rewrite(rej.Error, mk) };

            // Leaves with no `it` to rewrite.
            default:
                return node;
        }
    }
}
