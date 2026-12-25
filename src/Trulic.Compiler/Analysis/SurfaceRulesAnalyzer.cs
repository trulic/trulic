using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Consolidated surface and structural rules: complexity ceiling, alias cycles,
/// forall binding resolution, table row widths, scalar literal spellings, value-name case,
/// reserved variant names, subject keyword (`it`) placement, and expression-position matches.
/// </summary>
internal static class SurfaceRulesAnalyzer
{
    private const string ReservedVariantsName = "Variants";
    private static readonly string[] OptionCaseNames = ["Some", "None"];

    internal static IEnumerable<Diagnostic> ComplexityCeiling(BoundModule hir, int maximum)
    {
        foreach (var owner in DocOutcomeOwners.Of(hir))
        {
            if (!ComplexityPolicy.ComplexityPolicyFunctions.Exceeds(owner.Cc, maximum)) continue;
            var kind = owner.Kind switch { "function" => "Function", "check" => "Check owner", "transition" => "Transition", _ => "Fact group" };
            yield return new Diagnostic(DiagnosticCodes.ComplexityCeilingExceeded,
                $"{kind} '{owner.Target}' has cyclomatic complexity {owner.Cc}, above the configured maximum of {maximum}.",
                DiagnosticSeverity.Warning, owner.Location);
        }
    }

    internal static IEnumerable<Diagnostic> AliasCycles(BoundModule hir)
    {
        var analysis = hir.Analysis;
        foreach (var alias in hir.DeclarationsOf<BoundTypeAliasDecl>())
        {
            if (SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || alias.WrittenSyntax is not { } aliasSyntax
                || analysis.AliasCycleThrough(aliasSyntax) is not { } cycle)
                continue;
            var path = string.Join(" → ", cycle.Select(hop => hop.Name.Head));
            yield return new Diagnostic(
                DiagnosticCodes.AliasCycle,
                $"Type alias '{alias.Name}' is part of an alias cycle: {path}. An alias " +
                "chain must end at a type that is not an alias. Change the base type of " +
                "one alias in the cycle.",
                DiagnosticSeverity.Error,
                alias.Location);
        }
    }

    /// <summary>A <c>forall</c> binder that names no parameter, states no type, and gets none from its uses.</summary>
    internal static IReadOnlyList<Diagnostic> ForallBindings(BoundModule module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
        {
            var paramNames = new HashSet<string>(fn.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            foreach (var block in fn.Forall)
            {
                foreach (var binding in block.Bindings)
                {
                    if (binding.WrittenType is null && !paramNames.Contains(binding.Name) && binding.Type is null && !binding.UsedAtTwoTypes)
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ForallBindingUnresolved,
                            $"Binding '{binding.Name}' in forall claim '{block.Name}' does not name a parameter of '{fn.Name}', "
                            + $"has no type annotation, and nothing in its rows pins its type. Write `{binding.Name}: …` in the `forall` list",
                            DiagnosticSeverity.Error,
                            binding.Location));
                }
            }
        }
        return diagnostics;
    }

    /// <summary>TRULIC2212: verification between a function's signature and its body. Its fix moves the blocks
    /// into the body (<see cref="VerificationLayout"/>).</summary>
    internal static IEnumerable<Diagnostic> VerificationBeforeBody(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var function in syntax.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            if (function.VerificationBeforeBody is not [var first, ..]
                || first.ChildToken(TokenKind.Verify) is not { } keyword)
                continue;
            var changes = VerificationLayout.Plan(function);
            yield return new Diagnostic(
                DiagnosticCodes.VerificationBeforeBody,
                $"the verification of `{function.Name}` comes before its body; a function's verification belongs last inside its body",
                DiagnosticSeverity.Error,
                keyword.Location)
            {
                Length = keyword.Span.Length,
                Label = "verification before the body",
                Help = "move each `verify` block after the body's statements, before its closing `}`; `trulic compile fix` moves them",
                Fix = changes.Count == 0
                    ? null
                    : new SourceFix(
                        "Move the verification into the body",
                        [.. changes.Select(change => new SourceChange(
                            tree.GetLocation(change.Span.Start), tree.GetLocation(change.Span.End), change.NewText))]),
            };
        }
    }

    internal static IEnumerable<Diagnostic> TableRowWidths(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? TableRowWidths(syntax)
            : [];

    internal static IEnumerable<Diagnostic> TableRowWidths(ModuleSyntax module)
    {
        var seen = new HashSet<SyntaxNode>();
        foreach (var root in SyntaxWalk.WrittenRoots(module))
            foreach (var table in TablesIn(root))
            {
                if (!seen.Add(table.Node)) continue;
                var columns = table.InputVars.Count;
                foreach (var row in table.Rows)
                {
                    var cells = row.Patterns.Count;
                    if (cells != columns)
                        yield return new Diagnostic(
                            DiagnosticCodes.TableRowWidthMismatch,
                            $"Table row has {cells} {(cells == 1 ? "cell" : "cells")}, but the table has {columns} {(columns == 1 ? "column" : "columns")}.",
                            DiagnosticSeverity.Error,
                            row.Location);
                }
            }

        static IEnumerable<TableExpressionSyntax> TablesIn(SyntaxView view)
        {
            if (view is TableExpressionSyntax t) yield return t;
            foreach (var child in SyntaxWalk.Children(view))
                foreach (var nested in TablesIn(child))
                    yield return nested;
        }
    }

    internal static IReadOnlyList<Diagnostic> ScalarLiteralSpellings(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<SourceLocation>();
        var calls = new List<BoundCall>();
        var binaries = new List<BoundBinary>();

        foreach (var decl in hir.TargetDeclarations)
        {
            if (decl is BoundProjectionDecl) continue;
            foreach (var node in HirWalk.DescendantsAndSelf(decl))
            {
                if (node is BoundCall call) calls.Add(call);
                else if (node is BoundBinary binary && ScalarLiteralOperands.IsTargetTypingOperator(binary.Operator))
                    binaries.Add(binary);
            }
        }

        foreach (var call in calls)
        {
            if (HirBinder.Unwrap(call.Callee).WrittenName is not { } name
                || !ScalarLiteralConstructors.Names.Contains(name)
                || call.Arguments.Length != 1
                || analysis.DeclarationClaimsBuiltInName(name)
                || HirBinder.Unwrap(call.Arguments[0]) is not BoundLiteral { Kind: LiteralKind.String } literal)
                continue;
            RefuseLiteral(diagnostics, seen, name, literal, $"the type the `{name}` literal names");
        }

        foreach (var binary in binaries)
        {
            RefuseTexts(binary.Left, binary.Right.Type ?? HirBinder.Unwrap(binary.Right).Type);
            RefuseTexts(binary.Right, binary.Left.Type ?? HirBinder.Unwrap(binary.Left).Type);
        }
        return diagnostics;

        static void RefuseLiteral(List<Diagnostic> diagnostics, HashSet<SourceLocation> seen, string typeName, BoundLiteral literal, string position)
        {
            var refusal = ScalarLiteralTextRules.Check(typeName, literal.Value, position, literal.Location);
            if (refusal is not null && seen.Add(literal.Location))
                diagnostics.Add(refusal);
        }

        void RefuseTexts(BoundExpr value, BoundType? compared)
        {
            if (compared is null || analysis.ResolveBaseType(compared)?.Base is not { } slot)
                return;
            switch (HirBinder.Unwrap(value))
            {
                case BoundLiteral { Kind: LiteralKind.String } literal when ScalarLiteralConstructors.Names.Contains(slot.Name.Head):
                    RefuseLiteral(diagnostics, seen, slot.Name.Head, literal, $"the `{slot.Name.Head}` it is compared with");
                    break;
                case BoundSome some when slot is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }:
                    RefuseTexts(some.Value, payload);
                    break;
                case BoundList list when slot is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] }:
                    foreach (var item in list.Elements)
                        RefuseTexts(item, element);
                    break;
            }
        }
    }

    internal static IReadOnlyList<Diagnostic> ValueNameCases(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? ValueNameCases(syntax)
            : [];

    internal static IReadOnlyList<Diagnostic> ValueNameCases(ModuleSyntax module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var site in SelfBinderAnalyzer.CollectValueNameSites(module))
        {
            var width = site.NameEnd is { } end && end.Line == site.Location.Line
                ? end.Column - site.Location.Column
                : site.Name.Length;
            if (string.Equals(site.Name, Syntax.TrulicIdentifier.RowBlank, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DoubleUnderscoreIdentifier,
                    $"Identifier '{site.Name}' may not start with a double underscore: `{site.Name}` is only the blank that a draft leaves",
                    DiagnosticSeverity.Error,
                    site.Location)
                {
                    Length = width,
                    Label = "double underscore is reserved",
                    Help = "use a single leading underscore (`_name`) or rename the binding",
                });
                continue;
            }
            if (ValueNameCase.IsValueName(site.Name)) continue;
            var msg = ValueNameCase.Suggest(site.Name) is { } suggestion
                ? $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase: "
                  + $"rename it to '{suggestion}'. A PascalCase name is a type or a case, so in a "
                  + $"pattern '{site.Name}' could never bind; `trulic compile fix` renames it and every read of it."
                : $"The {site.Kind} '{site.Name}' is a value, and a value name starts lowercase. "
                  + "A PascalCase name is a type or a case, so in a pattern it could never bind; "
                  + "rename it to a lowercase name that is not a keyword.";
            diagnostics.Add(new Diagnostic(DiagnosticCodes.PascalCaseValueName, msg, DiagnosticSeverity.Error, site.Location) { Length = width });
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> ReservedVariantNames(ParsedModule module, IReadOnlyCollection<string>? governedUnions = null)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return [];
        return ReservedVariantNames(syntax, governedUnions);
    }

    internal static IReadOnlyList<Diagnostic> ReservedVariantNames(
        ModuleSyntax module,
        IReadOnlyCollection<string>? governedUnions = null,
        IReadOnlyCollection<string>? decoratedUnions = null)
    {
        var diagnostics = new List<Diagnostic>();
        var moduleName = module.Name ?? "";
        foreach (var decl in module.Declarations)
        {
            var isGoverned = decl is UnionDeclarationSyntax { Name: { } unionName }
                && governedUnions?.Contains(moduleName + "." + unionName) == true;
            var statusColumn = decl is UnionDeclarationSyntax column
                && column.TypeParams.Count == 0
                && column.TypeCases.Count == 0
                && column.Variants.Count > 0
                && column.Variants.All(v => v.Fields.Count == 0)
                && (column.Transitions is not null || isGoverned);

            (string? kind, string? owner, IEnumerable<(string Name, SourceLocation Location)>? variants) = decl switch
            {
                UnionDeclarationSyntax u => ("union", u.Name, u.Variants.Select(v => (Name: v.Name ?? "", v.Location))),
                ErrorDeclarationSyntax e => ("error", e.Name, e.Variants.Select(v => (Name: v.Name ?? "", v.Location))),
                EnumDeclarationSyntax en => ("enum", en.Name, en.Members.Select(m => (Name: m.Name ?? "", m.Location))),
                _ => (null, null, null),
            };
            if (kind is null || owner is null || variants is null) continue;

            var isDecorated = isGoverned || decoratedUnions?.Contains(owner) == true;
            var commandUnion = decl is UnionDeclarationSyntax { Transitions: { } block } host
                && !isDecorated
                && host.TypeParams.Count == 0
                && block.Entries.Count > 0
                && block.Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Entries.Count;

            foreach (var (variantName, variantLocation) in variants)
            {
                if (commandUnion && string.Equals(variantName, TransitionOwnership.CommandUnion, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variantName}'; its transitions block generates the nested `{TransitionOwnership.CommandUnion}` union (`{owner}.{TransitionOwnership.CommandUnion}`) — rename the variant",
                        DiagnosticSeverity.Error, variantLocation));
                if (statusColumn && TransitionOwnership.StatusColumnMembers.Contains(variantName, StringComparer.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variantName}'; a union whose states are a status column generates '{variantName}' (`Name` and `Parse(string)`) — rename the variant",
                        DiagnosticSeverity.Error, variantLocation));
                if (kind != "enum" && string.Equals(variantName, ReservedVariantsName, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"{kind} '{owner}' declares a variant named '{ReservedVariantsName}'; '{ReservedVariantsName}' is reserved for the compiler-generated backing-record holder — rename the variant",
                        DiagnosticSeverity.Error, variantLocation));
                if (string.Equals(variantName, owner, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.SelfNamedVariant,
                        kind == "enum"
                            ? $"enum '{owner}' declares a member named '{variantName}', the same name as the enum itself — rename the member or the enum"
                            : $"{kind} '{owner}' declares a variant named '{variantName}', the same name as the {kind} itself; the generated backing record and factory member would collide with the enclosing type — rename the variant or the {kind}",
                        DiagnosticSeverity.Error, variantLocation));
            }
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> SubjectKeywords(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var c in fn.Checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.Rejects, false, diagnostics); }
                    FlagIt(fn.Body, false, diagnostics);
                    foreach (var row in fn.Verify.SelectMany(b => b.Rows)) FlagRow(row, true, diagnostics);
                    foreach (var p in fn.Forall) { FlagIt(p.Where, false, diagnostics); foreach (var row in p.Rows) FlagRow(row, true, diagnostics); }
                    break;
                case BoundRecordDecl r: FlagStructure(r.Fields, r.Checks, r.Transitions, r.Examples, diagnostics); break;
                case BoundUnionDecl u: FlagStructure([], [], u.Transitions, [], diagnostics); break;
                case BoundTypeAliasDecl alias:
                    foreach (var c in alias.Checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.Rejects, false, diagnostics); }
                    foreach (var row in alias.Verify.SelectMany(b => b.Rows)) FlagRow(row, false, diagnostics);
                    break;
                case BoundUnknownDecl unknown when SyntaxView.Of(unknown.Syntax) is ExampleBlockSyntax ex:
                    foreach (var a in ex.Assignments) FlagIt(hir.Bind(a.Node), false, diagnostics);
                    break;
            }
        }
        return diagnostics;

        static void FlagStructure(
            ImmutableArray<BoundField> fields, ImmutableArray<BoundCheck> checks,
            BoundTransitions? transitions, ImmutableArray<BoundExample> examples, List<Diagnostic> diagnostics)
        {
            foreach (var f in fields) FlagIt(f.Default, false, diagnostics);
            foreach (var c in checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.Rejects, false, diagnostics); }
            if (transitions is not null)
            {
                foreach (var assignment in transitions.InitRecord ?? []) FlagIt(assignment, false, diagnostics);
                foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)))
                {
                    foreach (var arrow in entry.Arrows)
                        FlagArrow(arrow, diagnostics);
                    if (entry.Clauses is { } clauses)
                        FlagArrow(clauses, diagnostics);
                }
                foreach (var entry in transitions.Entries) FlagIt(entry.OtherwiseRejects, false, diagnostics);
                foreach (var row in transitions.Verify.SelectMany(b => b.Rows)) FlagRow(row, false, diagnostics);
            }
            foreach (var a in examples.SelectMany(ex => ex.Fields)) FlagIt(a, false, diagnostics);
        }

        static void FlagArrow(BoundTransitionArrow arrow, List<Diagnostic> diagnostics)
        {
            FlagIt(arrow.Inherited ? null : arrow.Target, false, diagnostics);
            FlagIt(arrow.Guard, false, diagnostics);
            foreach (var chk in arrow.Checks) { FlagIt(chk.Condition, false, diagnostics); FlagIt(chk.Rejects, false, diagnostics); }
            foreach (var value in arrow.Events) FlagIt(value, false, diagnostics);
            foreach (var upd in arrow.Updates) FlagIt(upd, false, diagnostics);
        }

        static void FlagRow(BoundVerifyRow row, bool allowed, List<Diagnostic> diagnostics)
        {
            if (row.SubjectExplicit && !allowed)
                diagnostics.Add(new Diagnostic(DiagnosticCodes.SubjectKeywordOutsideVerify,
                    "The subject keyword 'it' is only valid inside a verify row of the function it is attached to; it has no meaning here.",
                    DiagnosticSeverity.Error, row.Location));
            if (allowed) return;
            foreach (var input in row.Inputs) FlagIt(input.Value, false, diagnostics);
            var e = row.Expectation;
            FlagIt(e.Equality, false, diagnostics);
            FlagIt(e.Law, false, diagnostics);
            FlagIt(e.Rejects, false, diagnostics);
            if (e.Emits is { } emits) foreach (var v in emits) FlagIt(v, false, diagnostics);
            if (e.PatternItems is { } items)
                foreach (var item in items) { FlagIt(item.Field, false, diagnostics); FlagIt(item.Predicate, false, diagnostics); }
        }

        static void FlagIt(BoundNode? node, bool allowed, List<Diagnostic> diagnostics)
        {
            if (node is null || allowed) return;
            if (node is BoundIt it)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.SubjectKeywordOutsideVerify,
                    "The subject keyword 'it' is only valid inside a verify row of the function it is attached to; it has no meaning here.",
                    DiagnosticSeverity.Error, it.Location));
                return;
            }
            foreach (var child in HirWalk.Children(node)) FlagIt(child, false, diagnostics);
        }
    }

    /// <summary>TRULIC2050: an arm of a value-position <c>match</c> gives a value. A <c>reject</c> is a result where
    /// the decision is the whole value of a function's <c>return</c> or <c>let</c>, so the rejection leaves the
    /// function; a row of a <c>match</c> over several inputs follows the same rule.</summary>
    internal static IReadOnlyList<Diagnostic> ExpressionPositionMatches(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in hir.TargetDeclarations)
        {
            if (decl is BoundProjectionDecl) continue;
            VisitMatch(decl, inStatementPosition: false, new Context(decl is BoundFunctionDecl, LeavesFunction: false), diagnostics);
        }
        return diagnostics;

        static void VisitMatch(BoundNode? node, bool inStatementPosition, Context context, List<Diagnostic> diagnostics)
        {
            var inner = context with { LeavesFunction = false };
            switch (node)
            {
                case null: return;
                case BoundConversion conv:
                    VisitMatch(conv.Operand, inStatementPosition, context, diagnostics);
                    return;
                case BoundLanding landing:
                    VisitMatch(landing.Operand, inStatementPosition, context, diagnostics);
                    return;
                case BoundPresentRead read:
                    VisitMatch(read.Operand, inStatementPosition, context, diagnostics);
                    return;
                case BoundLambda lambda:
                    foreach (var child in HirWalk.Children(lambda))
                        VisitMatch(child, inStatementPosition: false, new Context(InFunction: false, LeavesFunction: false), diagnostics);
                    return;
                case BoundReturn @return:
                    VisitMatch(@return.Value, inStatementPosition: false, context with { LeavesFunction = context.InFunction }, diagnostics);
                    return;
                case BoundLet let:
                    VisitMatch(let.Value, inStatementPosition: false, context with { LeavesFunction = context.InFunction }, diagnostics);
                    return;
                case BoundBlock { Form: BoundBlockForm.Block } block:
                    foreach (var statement in block.Statements) VisitMatch(statement, inStatementPosition: true, inner, diagnostics);
                    return;
                case BoundBlock { Form: BoundBlockForm.ExpressionStatement } exprBlock:
                    VisitMatch(exprBlock.Result, inStatementPosition, inner, diagnostics);
                    return;
                case BoundBlock { Form: BoundBlockForm.Statement } stmtBlock:
                    foreach (var statement in stmtBlock.Statements) VisitMatch(statement, inStatementPosition: false, inner, diagnostics);
                    return;
                case BoundExpressionStatement exprStatement:
                    VisitMatch(exprStatement.Expression, inStatementPosition, inner, diagnostics);
                    return;
                case BoundMatch match:
                    VisitMatch(match.Subject, inStatementPosition: false, inner, diagnostics);
                    foreach (var arm in match.Arms)
                    {
                        VisitMatch(arm.Guard, inStatementPosition: false, inner, diagnostics);
                        if (!inStatementPosition && !(context.LeavesFunction && IsRejection(arm.Body)) && NonExpressionKind(arm.Body) is { } kind)
                            diagnostics.Add(ValueArm(kind, arm.Body.Location));
                        VisitMatch(arm.Body, inStatementPosition, inner, diagnostics);
                    }
                    return;
                case BoundTable table:
                    foreach (var input in table.Inputs) VisitMatch(input, inStatementPosition: false, inner, diagnostics);
                    foreach (var row in table.Rows)
                    {
                        if (!context.LeavesFunction && IsRejection(row.Result))
                            diagnostics.Add(ValueArm("a `reject`", row.Result.Location));
                        VisitMatch(row.Result, inStatementPosition: false, inner, diagnostics);
                    }
                    return;
                default:
                    foreach (var child in HirWalk.Children(node)) VisitMatch(child, inStatementPosition: false, inner, diagnostics);
                    return;
            }
        }

        static bool IsRejection(BoundExpr body) =>
            HirBinder.Unwrap(body) is BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundReject], Result: null };

        static Diagnostic ValueArm(string kind, SourceLocation location) => new(
            DiagnosticCodes.NonExpressionMatchArm,
            $"This match is used as an expression, so every arm must give a value, but this arm's body is {kind}. "
            + "A `reject` gives the result only where the match is the whole value of a function's `return` or `let`; "
            + "other block- and statement-bodied arms are only allowed where the match is used as a statement.",
            DiagnosticSeverity.Error, location)
        { Help = "give the arm a value, return the match from the function, or move the match into statement position" };

        static string? NonExpressionKind(BoundExpr body) => HirBinder.Unwrap(body) switch
        {
            BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner } => NonExpressionKind(inner),
            BoundBlock { Form: BoundBlockForm.Block } => "a block",
            BoundBlock { Form: BoundBlockForm.Statement, Statements: [var only] } => only switch
            {
                BoundReturn => "a `return`",
                BoundReject => "a `reject`",
                BoundIf => "an `if` statement",
                BoundLet => "a `let`",
                BoundEmit => "an `emit`",
                _ => "a statement",
            },
            BoundBlock or BoundErrorExpr or BoundIndexedFieldUpdate => "a statement",
            _ => null,
        };
    }

    private readonly record struct Context(bool InFunction, bool LeavesFunction);

    internal static IEnumerable<Diagnostic> GenericTypeArgumentSpellings(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var diagnostics = new List<Diagnostic>();
        foreach (var record in hir.DeclarationsOf<BoundRecordDecl>())
        {
            var kind = record is BoundEntityDecl ? "entity" : "shape";
            var name = record.Name;
            var typeParams = record.TypeParameters;
            var declared = typeParams.Length == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";
            foreach (var example in record.Examples)
            {
                var fix = typeParams.Length == 0
                    ? $"Write `example {example.Name}: {name} {{ ... }}`, or leave the type out."
                    : $"Write `example {example.Name}: {name}<...> {{ ... }}`, with one type argument for each type parameter.";
                string? msg = example.Type switch
                {
                    null when typeParams.Length > 0 => $"Example `{example.Name}` on the generic {kind} `{declared}` does not spell its type arguments. {fix}",
                    { } t when t.Head != name => $"Example `{example.Name}` names the type `{t.Spelling}`, but it is an example of the {kind} `{declared}`. {fix}",
                    { } t when t.Arity != typeParams.Length =>
                        $"Example `{example.Name}` spells {(t.Arity == 1 ? "1 type argument" : $"{t.Arity} type arguments")} for the {kind} `{declared}`, "
                        + $"which declares {(typeParams.Length == 0 ? "no type parameters" : typeParams.Length == 1 ? "1 type parameter" : $"{typeParams.Length} type parameters")}. {fix}",
                    _ => null,
                };
                if (msg is not null)
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.GenericTypeArgumentsNotSpelled, msg, DiagnosticSeverity.Error, example.Type?.Location ?? example.Location));
            }
        }
        foreach (var root in EmittedRootsOf(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundRecord { Bare: false } aliased
                    && analysis.ConstructType(aliased.Written.WrittenType) is { } named
                    && analysis.DeclarationOf(named)?.Declaration is TypeAliasDeclarationSyntax alias
                    && analysis.ResolvedDeclarationOf(named)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity
                    && analysis.ResolveBaseType(named)?.Base is { } built)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConstructionThroughAlias,
                        $"`{alias.Name}` is an alias of `{alias.BaseType?.Format()}`, and a construction names the shape or "
                        + $"entity it builds. Build the base and convert it: `{alias.Name}({built.Name.Format()} {{ ... }})`.",
                        DiagnosticSeverity.Error, aliased.Location));
                }
            }
        }
        return diagnostics;

        static IEnumerable<BoundNode> EmittedRootsOf(BoundModule module)
        {
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case BoundFunctionDecl fn:
                        if (fn.Body is { } body) yield return body;
                        foreach (var check in fn.Checks) { yield return check.Condition; yield return check.Rejects; }
                        foreach (var root in VerifyRoots(fn.Verify)) yield return root;
                        foreach (var p in fn.Parameters) foreach (var tag in p.Tags) foreach (var arg in tag.Arguments) yield return arg.Value;
                        break;
                    case BoundTypeAliasDecl alias:
                        foreach (var check in alias.Checks) { yield return check.Condition; yield return check.Rejects; }
                        foreach (var root in VerifyRoots(alias.Verify)) yield return root;
                        break;
                    case BoundRecordDecl record:
                        foreach (var f in record.Fields)
                        {
                            if (f.Default is { } def) yield return def;
                            foreach (var tag in f.Tags) foreach (var arg in tag.Arguments) yield return arg.Value;
                        }
                        foreach (var check in record.Checks) { yield return check.Condition; yield return check.Rejects; }
                        if (record.Transitions is { } rt) foreach (var root in TransitionEmittedRoots(rt)) yield return root;
                        foreach (var ex in record.Examples) foreach (var f in ex.Fields) yield return f.Value;
                        break;
                    case BoundUnionDecl union:
                        if (union.Transitions is { } ut) foreach (var root in TransitionEmittedRoots(ut)) yield return root;
                        break;
                }
            }
        }

        static IEnumerable<BoundNode> TransitionEmittedRoots(BoundTransitions transitions)
        {
            if (transitions.InitRecord is { } init) foreach (var a in init) yield return a;
            foreach (var entry in transitions.Entries)
            {
                foreach (var p in entry.Parameters) foreach (var tag in p.Tags) foreach (var arg in tag.Arguments) yield return arg.Value;
                foreach (var arrow in entry.Arrows) foreach (var root in ArrowRoots(arrow)) yield return root;
                if (entry.Clauses is { } clauses) foreach (var root in ArrowRoots(clauses)) yield return root;
                if (entry.OtherwiseRejects is { } otherwise) yield return otherwise;
            }
            foreach (var fact in transitions.Handles.SelectMany(g => g.Facts))
            {
                foreach (var arrow in fact.Arrows) foreach (var root in ArrowRoots(arrow)) yield return root;
                if (fact.Clauses is { } clauses) foreach (var root in ArrowRoots(clauses)) yield return root;
            }
            foreach (var root in VerifyRoots(transitions.Verify)) yield return root;
        }

        static IEnumerable<BoundNode> ArrowRoots(BoundTransitionArrow arrow)
        {
            if (arrow.Guard is { } guard) yield return guard;
            if (!arrow.Inherited && arrow.Target is { } target) yield return target;
            foreach (var chk in arrow.Checks) { yield return chk.Condition; yield return chk.Rejects; }
            foreach (var value in arrow.Events) yield return value;
            foreach (var upd in arrow.Updates) yield return upd;
        }

        static IEnumerable<BoundNode> VerifyRoots(ImmutableArray<BoundVerify> blocks)
        {
            foreach (var block in blocks)
            {
                foreach (var row in block.Rows)
                {
                    foreach (var input in row.Inputs) yield return input.Value;
                    var e = row.Expectation;
                    if (e.Equality is { } eq) yield return eq;
                    if (e.Law is { } law) yield return law;
                    if (e.Rejects is { } rej) yield return rej;
                    if (e.Emits is { } emits) foreach (var em in emits) yield return em;
                    if (e.PatternItems is { } items)
                        foreach (var item in items)
                        {
                            if (item.Field is { } field) yield return field;
                            if (item.Predicate is { } pred) yield return pred;
                        }
                }
            }
        }
    }

    internal static bool InstantiationsDisagree(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(slot)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union
        && ArgumentsDisagree(value, slot);

    private static bool ArgumentsDisagree(BoundType value, BoundType slot)
    {
        if (Equals(value.Identity, slot.Identity))
        {
            if (value.TypeArguments.Count != slot.TypeArguments.Count) return false;
            for (var i = 0; i < value.TypeArguments.Count; i++)
                if (ArgumentsDisagree(value.TypeArguments[i], slot.TypeArguments[i])) return true;
            return false;
        }
        if (value.Identity is BoundTypeIdentity.TypeParameter || slot.Identity is BoundTypeIdentity.TypeParameter) return false;
        if (value.Identity is BoundTypeIdentity.BuiltIn { Name: var vn } && slot.Identity is BoundTypeIdentity.BuiltIn { Name: var sn })
            return !string.Equals(HostTypeMapping.MapType(vn), HostTypeMapping.MapType(sn), StringComparison.Ordinal);
        return true;
    }

    internal static IEnumerable<Diagnostic> RecursiveValueLayouts(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var alias in hir.DeclarationsOf<BoundTypeAliasDecl>())
        {
            if (!seen.Add(alias.Name)
                || SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || (alias.WrittenSyntax is { } aliasSyntax && analysis.AliasCycleThrough(aliasSyntax) is not null))
                continue;
            var head = analysis.BindTypeNamed(alias.Name, alias.Location);
            if (head is null) continue;
            var path = new List<string>();
            if (!WalkInline(head, head.Identity, analysis, path, new HashSet<BoundTypeIdentity>())) continue;
            yield return new Diagnostic(
                DiagnosticCodes.RecursiveValueLayout,
                $"Type alias '{alias.Name}' has a recursive value layout: {string.Join(" → ", path)}. " +
                "A value type cannot contain itself through inline storage. Add a List or Map boundary, or change the recursive type.",
                DiagnosticSeverity.Error, alias.Location);
        }

        foreach (var record in hir.DeclarationsOf<BoundRecordDecl>())
        {
            if (!seen.Add(record.Name)) continue;
            var path = new List<string>();
            if (Held(record.Name, record.Location, [.. record.Fields.Select(field => field.Type.Bind(analysis))], path))
                yield return new Diagnostic(
                    DiagnosticCodes.RecursiveValueLayout,
                    $"No value of '{record.Name}' can exist, because each one holds another: {string.Join(" → ", path)}. " +
                    "Put the field that holds it in an Option, a List or a Map.",
                    DiagnosticSeverity.Error, record.Location);
        }

        // An Option, a container and a union each have a value that holds no other one, so they end the walk.
        bool Held(string name, SourceLocation location, IReadOnlyList<BoundType?> fields, List<string> path)
        {
            if (analysis.BindTypeNamed(name, location)?.Identity is not { } head) return false;
            var visited = new HashSet<BoundTypeIdentity> { head };
            path.Add(name);
            return Reaches(fields);

            bool Reaches(IReadOnlyList<BoundType?> held)
            {
                foreach (var field in held)
                {
                    if (field is null || analysis.ResolveBaseType(field)?.Base is not { } type) continue;
                    path.Add(type.Name.Head);
                    if (type.Identity == head) return true;
                    if (visited.Add(type.Identity)
                        && analysis.DeclarationOf(type) is { Declaration: RecordDeclarationSyntax inner } declaration
                        && Reaches([.. inner.Fields.Select(f => f.Type is { } written
                            ? analysis.BindTypeIn(WrittenType.Of(written), declaration.Module.Name) : null)]))
                        return true;
                    path.RemoveAt(path.Count - 1);
                }
                return false;
            }
        }

        static bool WalkInline(BoundType type, BoundTypeIdentity head, ModuleAnalysis analysis, List<string> path, HashSet<BoundTypeIdentity> open)
        {
            if (path.Count > 0 && type.Identity == head) { path.Add(type.Name.Format()); return true; }
            var start = path.Count;
            path.Add(type.Name.Format());
            if (type.Identity is BoundTypeIdentity.Declared
                && analysis.DeclarationOf(type) is { } decl
                && analysis.AliasBaseOf(decl) is { } next)
            {
                if (!open.Add(type.Identity)) { path.RemoveRange(start, path.Count - start); return false; }
                var found = WalkInline(next, head, analysis, path, open);
                open.Remove(type.Identity);
                if (found) return true;
            }
            else if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" or "Result" })
            {
                foreach (var arg in type.TypeArguments)
                    if (WalkInline(arg, head, analysis, path, open)) return true;
            }
            path.RemoveRange(start, path.Count - start);
            return false;
        }
    }

    internal static bool HoldsItselfInline(BoundTypeAliasDecl alias, ModuleAnalysis analysis)
    {
        if (analysis.BindTypeNamed(alias.Name, alias.Location) is not { } head
            || alias.Base.Bind(analysis) is not { } start)
            return false;
        return Reaches(start, held: false, new HashSet<BoundTypeIdentity> { head.Identity });

        bool Reaches(BoundType type, bool held, HashSet<BoundTypeIdentity> open)
        {
            if (type.Identity == head.Identity) return held;
            if (type.Identity is BoundTypeIdentity.Declared
                && analysis.DeclarationOf(type) is { } decl
                && analysis.AliasBaseOf(decl) is { } bound)
            {
                if (!open.Add(type.Identity)) return false;
                try { return Reaches(bound, held: true, open); }
                finally { open.Remove(type.Identity); }
            }
            if (type.Identity is BoundTypeIdentity.BuiltIn builtIn)
            {
                var holds = held || builtIn.Name is "Option" or "Result";
                return type.TypeArguments.Any(arg => Reaches(arg, holds, open));
            }
            return false;
        }
    }

    private readonly record struct GrowthMember(string Module, string Owner, string Label, BoundTypeRef Type);
    private sealed record GrowthEdge(
        BoundTypeIdentity.TypeParameter From, BoundTypeIdentity.TypeParameter To,
        BoundType Instance, BoundType Argument, GrowthMember Site);

    internal static IEnumerable<Diagnostic> RecursiveGenericGrowth(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var declarations = new List<(string Module, BoundDecl Declaration)>();
        var seenDecls = new HashSet<(string Module, string Name)>();
        var written = new HashSet<BoundTypeIdentity.TypeParameter>();
        var edges = new List<GrowthEdge>();

        void AddDecl(string moduleName, BoundDecl d, string name)
        {
            if (seenDecls.Add((moduleName, name))) declarations.Add((moduleName, d));
        }
        static (string Name, ImmutableArray<string> Params)? SigOf(BoundDecl d) => d switch
        {
            BoundRecordDecl r => (r.Name, r.TypeParameters),
            BoundUnionDecl u => (u.Name, u.TypeParameters),
            _ => null,
        };
        static IEnumerable<GrowthMember> MembersOf(string moduleName, BoundDecl d) => d switch
        {
            BoundRecordDecl r => r.Fields.Select(f => new GrowthMember(moduleName, r.Name, $"Field '{f.Name}'", f.Type)),
            BoundUnionDecl u => u.Variants.SelectMany(v => v.Fields.Select(f => new GrowthMember(moduleName, u.Name, $"Field '{f.Name}' of case '{v.Name}'", f.Type)))
                .Concat(u.TypeCases.Select(tc => new GrowthMember(moduleName, u.Name, $"Case '{tc.Spelling}'", tc))),
            _ => [],
        };
        static IEnumerable<BoundTypeIdentity.TypeParameter> ParamsIn(BoundType t) =>
            t.Identity is BoundTypeIdentity.TypeParameter p ? [p] : t.TypeArguments.SelectMany(ParamsIn);

        void WalkType(BoundType type, GrowthMember site)
        {
            switch (type.Identity)
            {
                case BoundTypeIdentity.TypeParameter p: written.Add(p); return;
                case BoundTypeIdentity.BuiltIn { Name: "Option" or "List" or "Map" }:
                    foreach (var el in type.TypeArguments) WalkType(el, site);
                    return;
            }
            if (analysis.DeclarationOf(type) is not { } declared) return;
            var ownerHir = string.Equals(declared.Module.Name, hir.Name, StringComparison.Ordinal)
                ? hir
                : hir.Declaring(declared.Module);
            var targetName = declared.Declaration switch
            {
                RecordDeclarationSyntax r => r.Name,
                UnionDeclarationSyntax u => u.Name,
                _ => null,
            };
            if (targetName is null) return;
            BoundDecl? boundDecl = null;
            foreach (var candidate in ownerHir.Declarations)
            {
                if (candidate is (BoundRecordDecl or BoundUnionDecl)
                    && string.Equals(candidate.Name, targetName, StringComparison.Ordinal))
                {
                    boundDecl = candidate;
                    break;
                }
            }
            if (boundDecl is null
                || SigOf(boundDecl) is not { Params.Length: > 0 } sig
                || sig.Params.Length != type.TypeArguments.Count) return;
            AddDecl(declared.Module.Name, boundDecl, sig.Name);
            for (var i = 0; i < sig.Params.Length; i++)
            {
                var arg = type.TypeArguments[i];
                var filled = new BoundTypeIdentity.TypeParameter(declared.Module.Name, sig.Name, sig.Params[i]);
                foreach (var p in ParamsIn(arg).Distinct())
                    edges.Add(new GrowthEdge(p, filled, type, arg, site));
                if (written.Contains(filled)) WalkType(arg, site);
            }
        }

        foreach (var d in hir.Declarations)
            if (SigOf(d) is { Params.Length: > 0 } sig) AddDecl(hir.Name, d, sig.Name);
        int prevWritten;
        do
        {
            prevWritten = written.Count;
            edges.Clear();
            for (var i = 0; i < declarations.Count; i++)
                foreach (var m in MembersOf(declarations[i].Module, declarations[i].Declaration))
                    if ((m.Type.Type ?? m.Type.BindIn(analysis, m.Module)) is { } type) WalkType(type, m);
        } while (written.Count != prevWritten);

        var graph = new Dictionary<BoundTypeIdentity.TypeParameter, List<BoundTypeIdentity.TypeParameter>>();
        foreach (var e in edges)
        {
            if (!graph.TryGetValue(e.From, out var list)) graph[e.From] = list = [];
            list.Add(e.To);
            if (!graph.ContainsKey(e.To)) graph[e.To] = [];
        }
        var comp = new Dictionary<BoundTypeIdentity.TypeParameter, int>();
        var sccs = ImportGraphAnalyzer.TarjanSccs(graph);
        for (var i = 0; i < sccs.Count; i++)
            foreach (var n in sccs[i]) comp[n] = i;

        var reported = new HashSet<GrowthMember>();
        foreach (var edge in edges)
        {
            if (edge.Argument.Identity is BoundTypeIdentity.TypeParameter
                || !string.Equals(edge.Site.Module, hir.Name, StringComparison.Ordinal)
                || !reported.Add(edge.Site)
                || comp[edge.From] != comp[edge.To]) continue;
            yield return new Diagnostic(
                DiagnosticCodes.RecursiveGenericGrowth,
                $"{edge.Site.Label} of '{edge.Site.Owner}' passes '{edge.Argument.Name.Format()}' for '{edge.To.Name}' " +
                $"in '{edge.Instance.Name.Format()}', and the recursion comes back to it, so the type argument grows " +
                "at every level and the boundary writer cannot be generated. Pass a type parameter unchanged or a fixed type.",
                DiagnosticSeverity.Error, edge.Site.Type.Location);
        }
    }

    internal static IEnumerable<Diagnostic> EventValues(
        BoundModule hir, HashSet<string> eventUnions, bool eventUnionsKnown, HashSet<string>? contracts)
    {
        var analysis = hir.Analysis;
        var functions = hir.TargetDeclarationsOf<BoundFunctionDecl>().Where(fn => fn.Body is not null)
            .SelectMany(fn => HirWalk.EvaluatedDescendantsAndSelf(fn.Body!).OfType<BoundEmit>().Select(e => e.Event));
        var events = hir.TargetDeclarations.SelectMany(declaration => declaration switch
            {
                BoundRecordDecl r => r.Transitions,
                BoundUnionDecl u => u.Transitions,
                _ => null,
            } is { } block ? block.Entries.Concat(block.Handles.SelectMany(g => g.Facts)) : [])
            .SelectMany(entry => entry.Arrows.SelectMany(a => a.Events).Concat(entry.Clauses?.Events ?? []));
        foreach (var emitted in functions.Concat(events))
        {
            var value = HirBinder.Unwrap(emitted);
            if (value.Type is not { } type) continue;
            if (EmittedUnion(type, analysis) is { } declared)
            {
                if (contracts is not null && !contracts.Contains(IntentInferrer.QualifiedName(declared)))
                    yield return new Diagnostic(DiagnosticCodes.NotAnEvent,
                        $"The project that declares '{IntentInferrer.QualifiedName(declared)}' must emit it or take it in a keyed fact group before another project can emit it.",
                        DiagnosticSeverity.Error, value.Location);
                continue;
            }
            var msg = ErrorOf(type, analysis) is { } err
                ? $"`emit` takes an event, and {Spelled(value)} is a case of the error `{err}`: an error is rejected, never emitted"
                : $"`emit` takes an event, and {Spelled(value)} is a value of `{HirInferredTypes.Spell(type)}`: "
                  + (WriteThroughUnion(type, analysis, hir.Name, _ => true) ?? "an event is a case of a union");
            yield return new Diagnostic(DiagnosticCodes.NotAnEvent, msg, DiagnosticSeverity.Error, value.Location);
        }

        foreach (var rawValue in hir.TargetDeclarations.SelectMany(d => d.VerificationRows())
                     .SelectMany(row => row.Expectation.Emits ?? ImmutableArray<BoundExpr>.Empty))
        {
            var value = HirBinder.Unwrap(rawValue);
            if (value.Type is not { } type) continue;
            var spelled = $"{Spelled(value)} in an `emits` list";
            string? msg;
            if (ErrorOf(type, analysis) is { } err)
                msg = $"{spelled} is a case of the error `{err}`, not an event: an error is rejected, never emitted";
            else if (EmittedUnion(type, analysis) is not { } union)
                msg = $"{spelled} is a value of `{HirInferredTypes.Spell(type)}`, not an event: "
                    + (WriteThroughUnion(type, analysis, hir.Name, h => eventUnions.Contains(IntentInferrer.QualifiedName(h)))
                       ?? "an event is a case of a union that a function, command or fact arrow emits");
            else if (!eventUnions.Contains(IntentInferrer.QualifiedName(union)))
                msg = eventUnionsKnown
                    ? $"{spelled} names a case of `{union.Name}`, which no function, command or fact arrow emits, so no event can match it"
                      + (WriteThroughUnion(type, analysis, hir.Name, h => eventUnions.Contains(IntentInferrer.QualifiedName(h))) is { } hint ? $": {hint}" : "")
                    : null;
            else if (value is BoundCall { Target: BoundDeclarationSymbol fnDecl }
                     && analysis.FunctionOf(new Symbol.Declaration(fnDecl.Module, fnDecl.Name)) is not null)
                msg = null;
            else
                msg = EventCaseNameOf(value) is { } cn && union.PayloadOf(cn) is not null
                    ? null : $"{spelled} names no case: write the event as a case through its union";
            if (msg is not null)
                yield return new Diagnostic(DiagnosticCodes.NotAnEvent, msg, DiagnosticSeverity.Error, value.Location);
        }

        static VariantDomain? EmittedUnion(BoundType type, ModuleAnalysis analysis) =>
            analysis.ResolveBaseType(type)?.Base is { } union
            && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
                is { IsError: false, IsAliasRejection: false, DeclaringModule: not null } domain
            && analysis.ResolvedDeclarationOf(union)?.Kind == TypeDeclarationKind.Union
                ? domain
                : null;

        static string? ErrorOf(BoundType type, ModuleAnalysis analysis) =>
            analysis.ResolveBaseType(type)?.Base is { } resolved
            && analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is { IsError: true } error ? error.Name : null;

        static string? WriteThroughUnion(BoundType type, ModuleAnalysis analysis, string moduleName, Func<VariantDomain, bool> holds)
        {
            if (analysis.DomainsOfModule(moduleName) is not { } visible) return null;
            var scope = analysis.VariantInjectionScope();
            var caseName = UnionCases.NameOf(type.Name);
            var holders = visible.Domains
                .Where(c => c.DeclaringModule is { } declaring && !visible.IsForeignPrivate(c) && !c.IsError && holds(c)
                    && c.TypeCaseOf(caseName) is not null
                    && analysis.CaseTypeOf(BoundType.Made(c.Name, new BoundTypeIdentity.Declared(declaring, c.Name), [], new SourceLocation(0, 0)), caseName, scope) is { } held
                    && ModuleAnalysis.SameType(held, type))
                .Select(c => string.Equals(c.DeclaringModule, moduleName, StringComparison.Ordinal)
                    ? $"`{c.Name}.{caseName}(…)`" : $"`{c.DeclaringModule}.{c.Name}.{caseName}(…)`")
                .ToList();
            return holders.Count == 0 ? null : $"write the case through its union, as {string.Join(" or ", holders)}";
        }

        static string Spelled(BoundExpr value) => value switch
        {
            BoundConditional => "a `? :` conditional",
            BoundMatch => "a `match`",
            BoundTable => "a `match`",
            _ => $"`{value.Spelling}`",
        };
    }

    private static string? EventCaseNameOf(BoundExpr value) => value switch
    {
        BoundRecord record => record.Written.Head.Split('.')[^1],
        BoundCall call => (BoundModule.SymbolOf(HirBinder.Unwrap(call.Callee)) as BoundVariantSymbol ?? call.Target as BoundVariantSymbol)?.Name,
        BoundReference { WrittenName: { } name } => name,
        BoundReference { WrittenPath: { Count: > 0 } wp } => wp[wp.Count - 1],
        BoundPath { Parts.Length: > 0 } path => path.Parts[path.Parts.Length - 1],
        _ => null,
    };

    /// <summary>The fix that writes <paramref name="text"/> in place of a binder's name.</summary>
    internal static SourceFix WriteOver(BoundBinderPattern binder, string text) =>
        new($"Write `{text}`", [new SourceChange(binder.Location,
            new SourceLocation(binder.Location.Line, binder.Location.Column + binder.Name.Length), text)]);

    /// <summary>The cases a pattern can name at a position of type <paramref name="slot"/>: each with the owner it
    /// belongs to, the name a pattern writes, and the name it is spelled by.</summary>
    internal static IEnumerable<(CaseOwner Owner, string Name, string Spelled)> CasesOf(
        BoundType slot, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        if (OptionOrdering.IsOption(slot, analysis))
        {
            foreach (var name in OptionCaseNames)
                yield return (CaseOwner.TypeCase, name, name);
            yield break;
        }
        if (analysis.VariantDomainOf(slot, scope) is not { } domain) yield break;
        foreach (var variant in domain.EffectiveVariants)
        {
            var spelled = variant.TypeCase is { } type ? type.Head.Split('.')[^1] : variant.Name;
            var owner = domain.IsEnum ? CaseOwner.Member : domain.IsError ? CaseOwner.Kind
                : variant.TypeCase is not null ? CaseOwner.TypeCase : CaseOwner.Variant;
            yield return (owner, variant.Name, spelled);
        }
    }

    internal static IEnumerable<Diagnostic> VerifyExpectations(BoundModule hir)
    {
        var patternLists = AllVerifyBlocks(hir)
            .SelectMany(b => b.Rows)
            .SelectMany(r => (r.Expectation.PatternItems is { } items ? [items] : Enumerable.Empty<ImmutableArray<BoundExpectationItem>>())
                .Concat(r.Expectation.ExpectedPayloads.Select(payload => payload.Items)))
            .ToList();

        foreach (var items in patternLists)
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (ColonlessPath(items[i]) is not { } fieldPath) continue;
                var joins = i > 0 && FieldOf(items[i - 1]) is { } before
                    && before.SequenceEqual(PathParts(fieldPath), StringComparer.Ordinal)
                    && TakesAJoin(items[i - 1], before);
                var path = fieldPath.WrittenPath is { } parts ? string.Join(".", parts) : fieldPath.WrittenName ?? "<field>";
                var fixedForm = joins && items[i - 1].Predicate is { } prev
                    ? $"join it to the item before it, which compares '{path}' too: '{path}: {ConditionText(prev)} && {ComparisonText(items[i].Predicate!)}'"
                    : $"bind it with a colon: '{path}: {ComparisonText(items[i].Predicate!)}'";
                yield return new Diagnostic(
                    DiagnosticCodes.ColonlessFieldComparison,
                    $"Field expectation '{path}' uses a colon-less comparison; {fixedForm}. The colon is the single field binder; only a whole-subject predicate stays bare (ADR-0012).",
                    DiagnosticSeverity.Error, items[i].Location);
            }
        }

        foreach (var item in patternLists.SelectMany(items => items))
        {
            var syntax = FieldExpectationOf(item);
            var (path, start, spanAt) = item switch
            {
                { Field: { } field } => ((IReadOnlyList<string>?)field.Path, field.Location, (Func<int, NameSpan?>?)field.WrittenPartSpan),
                { BoundPath: { } chain } => ((IReadOnlyList<string>?)chain, item.Location, BoundPathSpanAt(syntax)),
                _ => ((IReadOnlyList<string>?)null, item.Location, (Func<int, NameSpan?>?)null),
            };
            if (path is not null)
            {
                foreach (var d in OldSpellingsIn(path, start, 0, spanAt)) yield return d;
                continue;
            }
            if (!IsColonBound(item, syntax) || item.Predicate is null) continue;
            var reported = new HashSet<string>(StringComparer.Ordinal);
            var reportedAt = new HashSet<SourceLocation>();
            foreach (var (entry, at, parent, spanSource) in NestedEntries(item.Predicate))
            {
                if (spanSource is null)
                {
                    if (reported.Add(string.Join(".", entry)))
                        foreach (var d in OldSpellingsIn(entry, at, parent, null)) yield return d;
                    continue;
                }
                foreach (var d in OldSpellingsIn(entry, at, 0, spanSource.WrittenPartSpan))
                    if (reportedAt.Add(d.Location)) yield return d;
            }
        }

        static FieldExpectationSyntax? FieldExpectationOf(BoundExpectationItem item) =>
            !item.Synthesized ? SyntaxView.Of(item.Syntax) as FieldExpectationSyntax : null;
        static bool IsColonBound(BoundExpectationItem item, FieldExpectationSyntax? syntax) =>
            syntax?.ColonBound ?? (item.Field is not null || item.BoundPath is not null);
        static Func<int, NameSpan?>? BoundPathSpanAt(FieldExpectationSyntax? syntax)
        {
            if (syntax?.Node.ChildNode(SyntaxKind.FieldPath) is not { } fieldPath)
                return null;
            var spans = fieldPath.ChildTokens()
                .Where(t => t.Kind != TokenKind.Dot)
                .Select(t => new NameSpan(t.Location, t.EndLocation))
                .ToList();
            return i => (uint)i < (uint)spans.Count ? spans[i] : null;
        }
        static IEnumerable<BoundVerify> AllVerifyBlocks(BoundModule m) =>
            m.Declarations.SelectMany<BoundDecl, BoundVerify>(d => d switch
            {
                BoundFunctionDecl fn => fn.Verify,
                BoundTypeAliasDecl a => a.Verify,
                BoundRecordDecl { Transitions: { } t } => t.Verify,
                BoundUnionDecl { Transitions: { } t } => t.Verify,
                _ => ImmutableArray<BoundVerify>.Empty,
            });
        static BoundExpr? ColonlessPath(BoundExpectationItem item) =>
            !IsColonBound(item, FieldExpectationOf(item))
            && item.Predicate is { } predicate
            && HirBinder.Unwrap(predicate) is BoundBinary { Operator: "<" or ">" or "<=" or ">=" or "==" or "!=" } cmp
            && HirBinder.Unwrap(cmp.Left) is var left
            && left is not BoundFieldReference { Name: "value" }
            && (left.WrittenPath is not null || left.WrittenName is { } name && name != "_")
                ? left
                : null;
        static IReadOnlyList<string> PathParts(BoundExpr p) =>
            p.WrittenPath ?? (p.WrittenName is { } name ? new[] { name } : Array.Empty<string>());
        static IReadOnlyList<string>? FieldOf(BoundExpectationItem item) =>
            item.BoundPath is { } bp ? bp : (ColonlessPath(item) is { } p ? PathParts(p) : null);
        static bool TakesAJoin(BoundExpectationItem item, IReadOnlyList<string> path)
        {
            if (!IsColonBound(item, FieldExpectationOf(item))) return true;
            return item.Predicate is { } pred && Comps(pred);
            bool Comps(BoundExpr p) => HirBinder.Unwrap(p) is BoundBinary { Operator: "&&" } c
                ? Comps(c.Left) && Comps(c.Right)
                : IsFieldComparison(p, path);
        }
        static bool IsFieldComparisonOperator(string op) => op is "<" or "<=" or ">" or ">=" or "==" or "!=";
        static bool IsChainOperator(string op) => op is "&&" or "||";
        static bool IsFieldComparison(BoundExpr p, IReadOnlyList<string> path) =>
            HirBinder.Unwrap(p) is BoundBinary b
            && IsFieldComparisonOperator(b.Operator)
            && HirBinder.Unwrap(b.Left) is var left
            && (left.WrittenPath is { } parts
                ? parts.SequenceEqual(path, StringComparer.Ordinal)
                : left.WrittenName is { } name && path.Count == 1 && string.Equals(name, path[0], StringComparison.Ordinal));
        static string ComparisonText(BoundExpr p) =>
            HirBinder.Unwrap(p) is BoundBinary cmp ? $"{cmp.Operator} {HirBinder.Unwrap(cmp.Right).Spelling}" : "…";
        static string ConditionText(BoundExpr p) =>
            HirBinder.Unwrap(p) is BoundBinary c && IsChainOperator(c.Operator)
                ? $"{ConditionText(c.Left)} {c.Operator} {ConditionText(c.Right)}"
                : ComparisonText(p);
        static IEnumerable<Diagnostic> OldSpellingsIn(IReadOnlyList<string> path, SourceLocation start, int written, Func<int, NameSpan?>? spanAt)
        {
            for (var i = written; i < path.Count; i++)
            {
                if (MemberSpellings.CurrentOf(path[i]) is null) continue;
                yield return MemberSpellings.OldSpelling(path[i],
                    spanAt?.Invoke(i) is { } span ? span.Start
                        : new SourceLocation(start.Line, start.Column + path.Skip(written).Take(i - written).Sum(s => s.Length + 1)));
            }
        }
        static IEnumerable<(IReadOnlyList<string> Path, SourceLocation At, int Parent, BoundExpr? SpanSource)> NestedEntries(BoundExpr pred) =>
            HirBinder.Unwrap(pred) switch
            {
                BoundBinary c when IsChainOperator(c.Operator) =>
                    NestedEntries(c.Left).Concat(NestedEntries(c.Right)),
                BoundBinary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } cmp
                    when HirBinder.Unwrap(cmp.Left) is var left
                    && left.WrittenPath is { } parts
                    && left.End is null
                    && left.Location == cmp.Location =>
                    [(parts, left.Location, parts.Count - 1, left.WrittenPartSpan(0) is not null ? left : null)],
                _ => [],
            };
    }

    /// <param name="hidden">The values a page hides; the help of TRULIC6006 quotes the row with each of them replaced.</param>
    internal static IEnumerable<Diagnostic> VerifyRowLabels(BoundModule module, Docs.DocHiddenSource? hidden = null)
    {
        foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
        {
            foreach (var row in fn.Verify.SelectMany(b => b.Rows).Concat(fn.Forall.SelectMany(b => b.Rows)))
            {
                foreach (var d in AnalyzeVerifyRow(fn, row, () => hidden?.Of(module.Syntax))) yield return d;
                foreach (var call in HirWalk.EvaluatedDescendantsAndSelf(row).OfType<BoundCall>())
                    if (HirBinder.Unwrap(call.Callee) is BoundIt)
                        foreach (var d in CapabilityArguments(call, fn.Capabilities, [.. fn.Parameters.Select(p => p.Name)],
                            hasState: false, fn.Name, "it"))
                            yield return d;
            }
        }
        foreach (var t in module.Declarations.Select(d => d switch
            { BoundRecordDecl record => record.Transitions, BoundUnionDecl union => union.Transitions, _ => null })
            .OfType<BoundTransitions>())
        {
            foreach (var row in t.Verify.SelectMany(b => b.Rows).Concat(t.Forall.SelectMany(b => b.Rows)))
                if (row.ObservationIn(module) is { } query)
                {
                    foreach (var d in AnalyzeVerifyRow(query, row, () => hidden?.Of(module.Syntax))) yield return d;
                }
                else if (row.CalledTransition is not null && row.Inputs.Length > 0
                    && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall headCall)
                {
                    var index = t.IndexLabelledBy(row) is >= 0 and var labelled ? labelled : t.IndexCalledBy(row, fallback: false);
                    if (index < 0) continue;
                    var parameters = t.Decorating ? t.Lent[index].Parameters.Select(p => p.Name)
                        : t.Entries[index].Parameters.Select(p => p.Name);
                    foreach (var d in CapabilityArguments(headCall, t.CapabilitiesInForce, [.. parameters],
                        hasState: t.Decorating || !t.Entries[index].IsCreation, row.CalledTransition, row.CalledTransition))
                        yield return d;
                }
        }

        static IEnumerable<Diagnostic> CapabilityArguments(
            BoundCall call, ImmutableArray<string> capabilities, ImmutableArray<string> parameters, bool hasState,
            string owner, string callee)
        {
            var leading = parameters.Length + (hasState ? 1 : 0);
            var filled = new HashSet<string>(StringComparer.Ordinal);
            var labelled = false;
            var position = 0;
            foreach (var arg in call.Arguments)
            {
                if (HirBinder.Unwrap(arg) is BoundFieldInit { Path: [var label] } named)
                {
                    var isCapability = capabilities.Contains(label, StringComparer.Ordinal);
                    if (!isCapability && parameters.Contains(label, StringComparer.Ordinal))
                    {
                        position++;
                        yield return ParameterLabel(named, label);
                        continue;
                    }
                    labelled = true;
                    if (!isCapability)
                    {
                        if (capabilities.FirstOrDefault(c => string.Equals(c, label, StringComparison.OrdinalIgnoreCase)) is { } cap)
                            yield return CapabilityCaseMismatch(label, cap, named.Location);
                        else
                            yield return new Diagnostic(DiagnosticCodes.UnknownRowLabel,
                                $"'{label}' is not a capability of '{owner}'", DiagnosticSeverity.Error, named.Location)
                            { Length = LabelWidth(named, label), Label = "unknown capability label" };
                    }
                    else if (!filled.Add(label))
                        yield return DuplicateRow(label, named.Location, LabelWidth(named, label));
                    continue;
                }
                if (labelled)
                    yield return PositionalAfterLabel(arg);
                var offset = position++ - leading;
                if (offset >= 0 && offset < capabilities.Length)
                {
                    var name = capabilities[offset];
                    if (!filled.Add(name)) yield return DuplicateRow(name, arg.Location, InputWidth(arg));
                    else if (!labelled && Capabilities.Resolve(name) is not null) yield return MissingLabel(arg, name);
                }
            }

            Diagnostic ParameterLabel(BoundFieldInit named, string label)
            {
                // A `then` row takes the state from the row before it.
                var writesState = hasState && call.Arguments[0].Syntax.Kind != SyntaxKind.HistoryState;
                var form = $"{callee}({string.Join(", ", writesState ? parameters.Prepend("state") : parameters)})";
                return new Diagnostic(DiagnosticCodes.UnknownRowLabel,
                    $"'{label}' is a parameter of '{owner}', and `{callee}(…)` takes parameters by position",
                    DiagnosticSeverity.Error, named.Location)
                {
                    Length = LabelWidth(named, label), Label = "parameter label",
                    Help = $"write the values in the order `{form}`, without labels; only a capability takes a label here",
                };
            }
        }

        static Diagnostic PositionalAfterLabel(BoundNode input) =>
            new(DiagnosticCodes.PositionalRowInputAfterLabel,
                "A positional verify-row input cannot follow a labelled input", DiagnosticSeverity.Error, input.Location)
            { Label = "label this input", Help = "move positional inputs before labels, or label this input" };

        static Diagnostic MissingLabel(BoundNode input, string name)
        {
            var start = input.Syntax.FirstToken()!.Location;
            return new Diagnostic(DiagnosticCodes.MissingCapabilityLabel,
                $"Supply the capability '{name}' by name", DiagnosticSeverity.Error, start)
            {
                Expected = [name], Label = $"write `{name}:` before this value",
                Fix = new SourceFix($"Name the capability `{name}`", [new SourceChange(start, start, name + ": ")]),
            };
        }

        static IEnumerable<Diagnostic> AnalyzeVerifyRow(BoundFunctionDecl fn, BoundVerifyRow bound, Func<HashSet<SyntaxNode>?> hidden)
        {
            if (bound.IsLaw)
                yield break;
            var filledParams = new HashSet<int>();
            var filledCaps = new HashSet<string>(StringComparer.Ordinal);
            var labelled = false;
            var positional = 0;
            var positionalParams = new List<(int Parameter, BoundRowInput Input)>();

            foreach (var input in bound.Inputs)
            {
                if (HirBinder.Unwrap(input.Value) is BoundFieldInit { Path: [var label] } named)
                {
                    labelled = true;
                    var pIdx = -1;
                    for (var k = 0; k < fn.Parameters.Length; k++)
                        if (string.Equals(fn.Parameters[k].Name, label, StringComparison.Ordinal)) { pIdx = k; break; }
                    if (pIdx >= 0)
                    {
                        if (!filledParams.Add(pIdx)) yield return DuplicateRow(label, named.Location, LabelWidth(named, label));
                        continue;
                    }
                    if (fn.Capabilities.Contains(label, StringComparer.Ordinal))
                    {
                        if (!filledCaps.Add(label)) yield return DuplicateRow(label, named.Location, LabelWidth(named, label));
                        continue;
                    }
                    if (fn.Capabilities.FirstOrDefault(c => string.Equals(c, label, StringComparison.OrdinalIgnoreCase)) is { } cap)
                    {
                        yield return CapabilityCaseMismatch(label, cap, named.Location);
                        continue;
                    }
                    yield return new Diagnostic(DiagnosticCodes.UnknownRowLabel,
                        $"'{label}' is not a parameter or capability of function '{fn.Name}'", DiagnosticSeverity.Error, named.Location)
                    { Length = LabelWidth(named, label), Label = "unknown row label" };
                    continue;
                }
                if (labelled)
                    yield return PositionalAfterLabel(input);

                var slot = PositionalSlot(fn, positional);
                if (slot is null)
                    yield return new Diagnostic(DiagnosticCodes.ExtraPositionalRowInput,
                        $"Function '{fn.Name}' has no positional verify-row slot for this input", DiagnosticSeverity.Error, input.Location)
                    { Label = "extra positional row input", Help = "remove this extra input" };
                else if (slot.Value.Kind == RowSlotKind.Parameter)
                {
                    if (!filledParams.Add(positional)) yield return DuplicateRow(fn.Parameters[positional].Name, input.Location, InputWidth(input));
                    positionalParams.Add((positional, input));
                }
                else if (slot.Value.Kind == RowSlotKind.Capability && !filledCaps.Add(slot.Value.Name))
                    yield return DuplicateRow(slot.Value.Name, input.Location, InputWidth(input));
                else if (!labelled && input.Slot is { Kind: BoundRowSlotKind.Capability, Declared: not null } capability)
                    yield return MissingLabel(input, capability.Name);
                positional++;
            }

            for (var i = 0; i < fn.Parameters.Length; i++)
                if (!filledParams.Contains(i))
                    yield return new Diagnostic(DiagnosticCodes.MissingRowParameter,
                        $"Verify row does not supply parameter '{fn.Parameters[i].Name}' of function '{fn.Name}'", DiagnosticSeverity.Error, bound.Location)
                    { Label = $"missing `{fn.Parameters[i].Name}`", Help = $"add `{fn.Parameters[i].Name}: value`" };

            for (var i = 0; i < positionalParams.Count; i++)
            {
                var left = positionalParams[i];
                if (IsEcho(fn.Parameters[left.Parameter], left.Input)) continue;
                var leftFmt = fn.Parameters[left.Parameter].Type.Spelling;
                for (var j = i + 1; j < positionalParams.Count; j++)
                {
                    var right = positionalParams[j];
                    if (IsEcho(fn.Parameters[right.Parameter], right.Input)) continue;
                    if (!string.Equals(leftFmt, fn.Parameters[right.Parameter].Type.Spelling, StringComparison.Ordinal)) continue;
                    var fp = fn.Parameters[left.Parameter];
                    var sp = fn.Parameters[right.Parameter];
                    var edits = VerifyRowLabelFixPlan.Suffix(bound, left.Input.Location);
                    var redacted = hidden();
                    var rendered = "(" + string.Join(", ", bound.Inputs.Select(item =>
                    {
                        var value = HirBinder.Unwrap(item.Value);
                        var text = redacted is { Count: > 0 } ? Docs.DocBoundSpelling.Format(value, redacted) : value.Spelling;
                        var edit = edits.FirstOrDefault(candidate => ReferenceEquals(candidate.Input, item.Syntax));
                        return edit is null ? text : $"{edit.Label}: {text}";
                    })) + ")";
                    yield return new Diagnostic(DiagnosticCodes.SameTypedRowInputsShouldBeLabelled,
                        $"Parameters '{fp.Name}' and '{sp.Name}' have declared type '{leftFmt}' and are passed positionally; name them",
                        DiagnosticSeverity.Warning, left.Input.Location)
                    { Label = "name this input and the suffix", Help = "write " + rendered, Found = fp.Name };
                    yield break;
                }
            }
        }

        static (string Name, RowSlotKind Kind)? PositionalSlot(BoundFunctionDecl fn, int position)
        {
            if (position < fn.Parameters.Length)
                return (fn.Parameters[position].Name, RowSlotKind.Parameter);
            var offset = position - fn.Parameters.Length;
            return offset >= 0 && offset < fn.Capabilities.Length
                ? (fn.Capabilities[offset], RowSlotKind.Capability)
                : null;
        }
        static bool IsEcho(BoundParameter p, BoundRowInput input) =>
            HirBinder.Unwrap(input.Value).WrittenName is { } name && string.Equals(name, p.Name, StringComparison.Ordinal);
        static Diagnostic DuplicateRow(string name, SourceLocation loc, int len) =>
            new(DiagnosticCodes.DuplicateRowInput, $"Verify row supplies '{name}' more than once", DiagnosticSeverity.Error, loc) { Length = len, Label = "duplicate row input" };
        static int LabelWidth(BoundFieldInit n, string l) => n.WrittenPartSpan(0) is { } s && s.End.Line == s.Start.Line ? s.End.Column - s.Start.Column : l.Length;
        static int InputWidth(BoundNode input) => input.End is { } e && e.Line == input.Location.Line ? e.Column - input.Location.Column : 1;
        static Diagnostic CapabilityCaseMismatch(string label, string cap, SourceLocation loc) => new(
            DiagnosticCodes.CapabilityLabelCaseMismatch, $"Capability label '{label}' does not match the declared spelling '{cap}'", DiagnosticSeverity.Error, loc)
        {
            Length = label.Length, Label = $"write `{cap}`", Help = $"replace `{label}` with `{cap}`", Expected = [cap], Found = label,
            Fix = new SourceFix($"Use capability label `{cap}`", [new SourceChange(loc, new SourceLocation(loc.Line, loc.Column + label.Length), cap)]),
        };
    }
}
