using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Consolidated surface and structural rules: complexity ceiling, alias cycles,
/// forall binding resolution, table row widths, scalar literal spellings, value-name case,
/// reserved variant names, subject keyword (`it`) placement, and expression-position matches.
/// </summary>
internal static class SurfaceRulesAnalyzer
{
    private const string ReservedVariantsName = "Variants";

    internal static IEnumerable<Diagnostic> ComplexityCeiling(ModuleDecl module, int maximum, ModuleAnalysis analysis)
    {
        foreach (var owner in DocOutcomeOwners.Of(module, analysis))
        {
            if (!ComplexityPolicy.ComplexityPolicyFunctions.Exceeds(owner.Cc, maximum)) continue;
            var kind = owner.Kind switch { "function" => "Function", "check" => "Check owner", "transition" => "Transition", _ => "Fact group" };
            yield return new Diagnostic(DiagnosticCodes.ComplexityCeilingExceeded,
                $"{kind} '{owner.Target}' has cyclomatic complexity {owner.Cc}, above the configured maximum of {maximum}.",
                DiagnosticSeverity.Warning, owner.Location);
        }
    }

    internal static IEnumerable<Diagnostic> AliasCycles(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            if (SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || analysis.AliasCycleThrough(alias) is not { } cycle)
                continue;
            var path = string.Join(" → ", cycle.Select(hop => hop.Type.Name));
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
                    if (binding.Written.Type is null && !paramNames.Contains(binding.Name) && binding.Type is null && !binding.UsedAtTwoTypes)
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

    internal static IEnumerable<Diagnostic> TableRowWidths(ModuleDecl module)
    {
        var seen = new HashSet<TableExpr>(RejectionSites.ReferenceComparer<TableExpr>.Instance);
        foreach (var root in ExpressionRootEnumerator.WrittenNodes(module))
            foreach (var table in TablesIn(root))
            {
                if (!seen.Add(table)) continue;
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

        static IEnumerable<TableExpr> TablesIn(AstNode node)
        {
            if (node is TableExpr t) yield return t;
            foreach (var child in AstWalk.Children(node))
                foreach (var nested in TablesIn(child))
                    yield return nested;
        }
    }

    internal static IReadOnlyList<Diagnostic> ScalarLiteralSpellings(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<SourceLocation>();
        foreach (var spelling in ScalarLiteralConstructors.Collect(module, analysis))
            RefuseLiteral(diagnostics, seen, spelling.TypeName, spelling.Literal, $"the type the `{spelling.TypeName}` literal names");
        foreach (var operand in ScalarLiteralOperands.Collect(module, analysis))
            RefuseLiteral(diagnostics, seen, operand.TypeName, operand.Literal, $"the `{operand.TypeName}` it is compared with");
        return diagnostics;

        static void RefuseLiteral(List<Diagnostic> diagnostics, HashSet<SourceLocation> seen, string typeName, LiteralExpr literal, string position)
        {
            var refusal = ScalarLiteralTextRules.Check(typeName, literal.RawValue, position, literal.Location);
            if (refusal is not null && seen.Add(literal.Location))
                diagnostics.Add(refusal);
        }
    }

    internal static IReadOnlyList<Diagnostic> ValueNameCases(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var site in ValueNameCase.Sites(module))
        {
            var width = site.NameEnd is { } end && end.Line == site.Location.Line
                ? end.Column - site.Location.Column
                : site.Name.Length;
            if (string.Equals(site.Name, Syntax.TrulicIdentifier.RowBlank, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DoubleUnderscoreIdentifier,
                    $"Identifier '{site.Name}' may not start with a double underscore: `{site.Name}` is only the blank of a suggested row's expected value",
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

    internal static IReadOnlyList<Diagnostic> ReservedVariantNames(ModuleDecl module, IReadOnlyCollection<string>? governedUnions = null)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            var statusColumn = decl is UnionDecl column
                && TransitionOwnership.IsStatusColumn(column, governedUnions?.Contains(module.Name + "." + column.Name) == true);
            var (kind, owner, variants) = decl switch
            {
                UnionDecl u => ("union", u.Name, u.Variants),
                ErrorDecl e => ("error", e.Name, e.Variants),
                EnumDecl en => ("enum", en.Name, en.Variants),
                _ => (null, null, null),
            };
            if (kind is null || owner is null || variants is null) continue;

            var commandUnion = decl is UnionDecl { Transitions: { } block } host
                && TransitionOwnership.GeneratesCommands(block, host.TypeParams);

            foreach (var variant in variants)
            {
                if (commandUnion && string.Equals(variant.Name, TransitionOwnership.CommandUnion, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variant.Name}'; its transitions block generates the nested `{TransitionOwnership.CommandUnion}` union (`{owner}.{TransitionOwnership.CommandUnion}`) — rename the variant",
                        DiagnosticSeverity.Error, variant.Location));
                if (statusColumn && TransitionOwnership.StatusColumnMembers.Contains(variant.Name, StringComparer.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variant.Name}'; a union whose states are a status column generates '{variant.Name}' (`Name` and `Parse(string)`) — rename the variant",
                        DiagnosticSeverity.Error, variant.Location));
                if (kind != "enum" && string.Equals(variant.Name, ReservedVariantsName, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.ReservedVariantsHolderName,
                        $"{kind} '{owner}' declares a variant named '{ReservedVariantsName}'; '{ReservedVariantsName}' is reserved for the compiler-generated backing-record holder — rename the variant",
                        DiagnosticSeverity.Error, variant.Location));
                if (string.Equals(variant.Name, owner, StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.SelfNamedVariant,
                        kind == "enum"
                            ? $"enum '{owner}' declares a member named '{variant.Name}', the same name as the enum itself — rename the member or the enum"
                            : $"{kind} '{owner}' declares a variant named '{variant.Name}', the same name as the {kind} itself; the generated backing record and factory member would collide with the enclosing type — rename the variant or the {kind}",
                        DiagnosticSeverity.Error, variant.Location));
            }
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> SubjectKeywords(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var c in fn.Checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.RejectsExpr, false, diagnostics); }
                    FlagIt(fn.Body, false, diagnostics);
                    foreach (var a in fn.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, true, diagnostics);
                    foreach (var p in fn.ForallBlocks) { FlagIt(p.Where, false, diagnostics); foreach (var a in p.Assertions) FlagAssertion(a, true, diagnostics); }
                    break;
                case ShapeDecl s: FlagStructure(s.Fields, s.Checks, s.Transitions, s.Examples, diagnostics); break;
                case EntityDecl e: FlagStructure(e.Fields, e.Checks, e.Transitions, e.Examples, diagnostics); break;
                case UnionDecl u: FlagStructure([], [], u.Transitions, [], diagnostics); break;
                case TypeAliasDecl alias:
                    foreach (var c in alias.Checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.RejectsExpr, false, diagnostics); }
                    foreach (var a in alias.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, false, diagnostics);
                    break;
                case ExampleBlock ex:
                    foreach (var a in ex.Assignments) FlagIt(a, false, diagnostics);
                    break;
            }
        }
        return diagnostics;

        static void FlagStructure(
            IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
            TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples, List<Diagnostic> diagnostics)
        {
            foreach (var f in fields) FlagIt(f.Default, false, diagnostics);
            foreach (var c in checks) { FlagIt(c.Condition, false, diagnostics); FlagIt(c.RejectsExpr, false, diagnostics); }
            if (transitions is not null)
            {
                foreach (var assignment in transitions.InitRecord ?? []) FlagIt(assignment, false, diagnostics);
                foreach (var arrow in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)).SelectMany(e => e.Arrows))
                {
                    FlagIt(arrow.Inherited ? null : arrow.TargetVariant, false, diagnostics);
                    FlagIt(arrow.Guard, false, diagnostics);
                    foreach (var chk in arrow.Checks) { FlagIt(chk.Condition, false, diagnostics); FlagIt(chk.RejectsExpr, false, diagnostics); }
                    foreach (var upd in arrow.WithUpdates) FlagIt(upd, false, diagnostics);
                }
                foreach (var entry in transitions.Entries) FlagIt(entry.OtherwiseRejects, false, diagnostics);
                foreach (var a in transitions.VerifyBlocks.SelectMany(b => b.Assertions)) FlagAssertion(a, false, diagnostics);
            }
            foreach (var a in examples.SelectMany(ex => ex.Assignments)) FlagIt(a, false, diagnostics);
        }

        static void FlagAssertion(VerifyAssertion assertion, bool allowed, List<Diagnostic> diagnostics)
        {
            if (assertion.SubjectExplicit && !allowed)
                diagnostics.Add(new Diagnostic(DiagnosticCodes.SubjectKeywordOutsideVerify,
                    "The subject keyword 'it' is only valid inside a verify row of the function it is attached to; it has no meaning here.",
                    DiagnosticSeverity.Error, assertion.Location));
            foreach (var input in assertion.Inputs) FlagIt(input, allowed, diagnostics);
            var e = assertion.Expected;
            FlagIt(e.EqualityValue, allowed, diagnostics);
            FlagIt(e.RejectsValue, allowed, diagnostics);
            if (e.EmitsValues is not null) foreach (var v in e.EmitsValues) FlagIt(v, allowed, diagnostics);
            if (e.PatternItems is not null)
                foreach (var item in e.PatternItems) { FlagIt(item.Field, allowed, diagnostics); FlagIt(item.Predicate, allowed, diagnostics); }
        }

        static void FlagIt(AstNode? node, bool allowed, List<Diagnostic> diagnostics)
        {
            if (node is null) return;
            if (node is ItExpr it && !allowed)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.SubjectKeywordOutsideVerify,
                    "The subject keyword 'it' is only valid inside a verify row of the function it is attached to; it has no meaning here.",
                    DiagnosticSeverity.Error, it.Location));
                return;
            }
            foreach (var child in AstWalk.Children(node)) FlagIt(child, allowed, diagnostics);
        }
    }

    internal static IReadOnlyList<Diagnostic> ExpressionPositionMatches(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            VisitMatch(root.Node, inStatementPosition: false, diagnostics);
        return diagnostics;

        static void VisitMatch(AstNode? node, bool inStatementPosition, List<Diagnostic> diagnostics)
        {
            switch (node)
            {
                case null: return;
                case Block block:
                    foreach (var statement in block.Statements) VisitMatch(statement, inStatementPosition: true, diagnostics);
                    VisitMatch(block.TrailingExpr, inStatementPosition: true, diagnostics);
                    return;
                case ExprStatement exprStatement:
                    VisitMatch(exprStatement.Expression, inStatementPosition, diagnostics);
                    return;
                case MatchExpr match:
                    VisitMatch(match.Subject, inStatementPosition: false, diagnostics);
                    foreach (var arm in match.Arms)
                    {
                        VisitMatch(arm.Guard, inStatementPosition: false, diagnostics);
                        if (!inStatementPosition && !(BodyFlow.CanEmit(arm.Body) || arm.Body is ItExpr or ExprStatement { Expression: ItExpr }))
                        {
                            var kind = arm.Body switch
                            {
                                Block => "a block",
                                ReturnStatement => "a `return`",
                                RejectStatement => "a `reject`",
                                IfStatement => "an `if` statement",
                                LetStatement => "a `let`",
                                EmitStatement => "an `emit`",
                                _ => "a statement",
                            };
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.NonExpressionMatchArm,
                                $"This match is used as an expression, so every arm must have an expression body, "
                                + $"but this arm's body is {kind}. Block- and statement-bodied arms are only allowed "
                                + "where the match is used as a statement.",
                                DiagnosticSeverity.Error, arm.Body.Location)
                            { Help = "give the arm an expression body, or move the match into statement position" });
                        }
                        VisitMatch(arm.Body, inStatementPosition, diagnostics);
                    }
                    return;
                default:
                    foreach (var child in AstWalk.Children(node)) VisitMatch(child, inStatementPosition: false, diagnostics);
                    return;
            }
        }
    }

    internal static IEnumerable<Diagnostic> GenericTypeArgumentSpellings(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            var (kind, name, typeParams, examples) = decl switch
            {
                ShapeDecl s => ("shape", s.Name, s.TypeParams, s.Examples),
                EntityDecl e => ("entity", e.Name, e.TypeParams, e.Examples),
                _ => (null, null, null, null),
            };
            if (kind is null || name is null || typeParams is null || examples is null) continue;
            var declared = typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";
            foreach (var example in examples)
            {
                var fix = typeParams.Count == 0
                    ? $"Write `example {example.Name}: {name} {{ ... }}`, or leave the type out."
                    : $"Write `example {example.Name}: {name}<...> {{ ... }}`, with one type argument for each type parameter.";
                string? msg = example.Type switch
                {
                    null when typeParams.Count > 0 => $"Example `{example.Name}` on the generic {kind} `{declared}` does not spell its type arguments. {fix}",
                    { } t when t.Name != name => $"Example `{example.Name}` names the type `{t.Format()}`, but it is an example of the {kind} `{declared}`. {fix}",
                    { } t when t.TypeArgs.Count != typeParams.Count =>
                        $"Example `{example.Name}` spells {(t.TypeArgs.Count == 1 ? "1 type argument" : $"{t.TypeArgs.Count} type arguments")} for the {kind} `{declared}`, "
                        + $"which declares {(typeParams.Count == 0 ? "no type parameters" : typeParams.Count == 1 ? "1 type parameter" : $"{typeParams.Count} type parameters")}. {fix}",
                    _ => null,
                };
                if (msg is not null)
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.GenericTypeArgumentsNotSpelled, msg, DiagnosticSeverity.Error, example.Type?.Location ?? example.Location));
            }
        }
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            CheckAliasedConstructions(root.Node, analysis, diagnostics);
        return diagnostics;

        static void CheckAliasedConstructions(AstNode node, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
        {
            if (node is ConstructExpr aliased
                && analysis.ConstructType(aliased.Type) is { } named
                && analysis.DeclarationOf(named)?.Declaration is TypeAliasDecl alias
                && analysis.ResolvedDeclarationOf(named)?.Declaration is ShapeDecl or EntityDecl
                && analysis.ResolveBaseType(named)?.Base is { } built)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ConstructionThroughAlias,
                    $"`{alias.Name}` is an alias of `{alias.BaseType.Format()}`, and a construction names the shape or "
                    + $"entity it builds. Build the base and convert it: `{alias.Name}({built.Type.Format()} {{ ... }})`.",
                    DiagnosticSeverity.Error, aliased.Location));
            }
            foreach (var child in AstWalk.EvaluatedChildren(node))
                CheckAliasedConstructions(child, analysis, diagnostics);
        }
    }

    internal static bool InstantiationsDisagree(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(slot)?.Declaration is ShapeDecl or EntityDecl or UnionDecl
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

    internal static IEnumerable<Diagnostic> RecursiveValueLayouts(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            if (SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || !analysis.AliasesByName.TryGetValue(alias.Name, out var boundAlias)
                || !ReferenceEquals(boundAlias, alias)
                || analysis.AliasCycleThrough(alias) is not null)
                continue;
            var head = analysis.BindType(TypeRef.Simple(alias.Name, alias.Location));
            if (head is null) continue;
            var path = new List<string>();
            if (!WalkInline(head, head.Identity, analysis, path, new HashSet<BoundTypeIdentity>())) continue;
            yield return new Diagnostic(
                DiagnosticCodes.RecursiveValueLayout,
                $"Type alias '{alias.Name}' has a recursive value layout: {string.Join(" → ", path)}. " +
                "A value type cannot contain itself through inline storage. Add a List or Map boundary, or change the recursive type.",
                DiagnosticSeverity.Error, alias.Location);
        }

        static bool WalkInline(BoundType type, BoundTypeIdentity head, ModuleAnalysis analysis, List<string> path, HashSet<BoundTypeIdentity> open)
        {
            if (path.Count > 0 && type.Identity == head) { path.Add(type.Type.Format()); return true; }
            var start = path.Count;
            path.Add(type.Type.Format());
            if (type.Identity is BoundTypeIdentity.Declared && analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl a })
            {
                if (!open.Add(type.Identity)) { path.RemoveRange(start, path.Count - start); return false; }
                var found = analysis.BindType(a.BaseType) is { } next && WalkInline(next, head, analysis, path, open);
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

    internal static bool HoldsItselfInline(TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        if (analysis.BindType(TypeRef.Simple(alias.Name, alias.Location)) is not { } head
            || analysis.BindType(alias.BaseType) is not { } start)
            return false;
        return Reaches(start, held: false, new HashSet<BoundTypeIdentity> { head.Identity });

        bool Reaches(BoundType type, bool held, HashSet<BoundTypeIdentity> open)
        {
            if (type.Identity == head.Identity) return held;
            if (type.Identity is BoundTypeIdentity.Declared && analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl next })
            {
                if (!open.Add(type.Identity)) return false;
                try { return analysis.BindType(next.BaseType) is { } bound && Reaches(bound, held: true, open); }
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

    private readonly record struct GrowthMember(string Module, string Owner, string Label, TypeRef Type);
    private sealed record GrowthEdge(
        BoundTypeIdentity.TypeParameter From, BoundTypeIdentity.TypeParameter To,
        BoundType Instance, BoundType Argument, GrowthMember Site);

    internal static IEnumerable<Diagnostic> RecursiveGenericGrowth(ModuleDecl module, ModuleAnalysis analysis)
    {
        var declarations = new List<(ModuleDecl Module, AstNode Declaration)>();
        var seenDecls = new HashSet<(string Module, string Name)>();
        var written = new HashSet<BoundTypeIdentity.TypeParameter>();
        var edges = new List<GrowthEdge>();

        void AddDecl(ModuleDecl m, AstNode d, string name)
        {
            if (seenDecls.Add((m.Name, name))) declarations.Add((m, d));
        }
        static (string Name, IReadOnlyList<string> Params)? SigOf(AstNode d) => d switch
        {
            ShapeDecl s => (s.Name, s.TypeParams),
            EntityDecl e => (e.Name, e.TypeParams),
            UnionDecl u => (u.Name, u.TypeParams),
            _ => null,
        };
        static IEnumerable<GrowthMember> MembersOf(ModuleDecl m, AstNode d) => d switch
        {
            ShapeDecl s => s.Fields.Select(f => new GrowthMember(m.Name, s.Name, $"Field '{f.Name}'", f.Type)),
            EntityDecl e => e.Fields.Select(f => new GrowthMember(m.Name, e.Name, $"Field '{f.Name}'", f.Type)),
            UnionDecl u => u.Variants.SelectMany(v => v.Fields.Select(f => new GrowthMember(m.Name, u.Name, $"Field '{f.Name}' of case '{v.Name}'", f.Type)))
                .Concat(u.TypeCases.Select(tc => new GrowthMember(m.Name, u.Name, $"Case '{tc.Format()}'", tc))),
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
            if (analysis.DeclarationOf(type) is not { } declared
                || SigOf(declared.Declaration) is not { Params.Count: > 0 } sig
                || sig.Params.Count != type.TypeArguments.Count) return;
            AddDecl(declared.Module, declared.Declaration, sig.Name);
            for (var i = 0; i < sig.Params.Count; i++)
            {
                var arg = type.TypeArguments[i];
                var filled = new BoundTypeIdentity.TypeParameter(declared.Module.Name, sig.Name, sig.Params[i]);
                foreach (var p in ParamsIn(arg).Distinct())
                    edges.Add(new GrowthEdge(p, filled, type, arg, site));
                if (written.Contains(filled)) WalkType(arg, site);
            }
        }

        foreach (var d in module.Declarations)
            if (SigOf(d) is { Params.Count: > 0 } sig) AddDecl(module, d, sig.Name);
        int prevWritten;
        do
        {
            prevWritten = written.Count;
            edges.Clear();
            for (var i = 0; i < declarations.Count; i++)
                foreach (var m in MembersOf(declarations[i].Module, declarations[i].Declaration))
                    if (analysis.BindTypeIn(m.Type, m.Module) is { } type) WalkType(type, m);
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
                || !string.Equals(edge.Site.Module, module.Name, StringComparison.Ordinal)
                || !reported.Add(edge.Site)
                || comp[edge.From] != comp[edge.To]) continue;
            yield return new Diagnostic(
                DiagnosticCodes.RecursiveGenericGrowth,
                $"{edge.Site.Label} of '{edge.Site.Owner}' passes '{edge.Argument.Type.Format()}' for '{edge.To.Name}' " +
                $"in '{edge.Instance.Type.Format()}', and the recursion comes back to it, so the type argument grows " +
                "at every level and the boundary writer cannot be generated. Pass a type parameter unchanged or a fixed type.",
                DiagnosticSeverity.Error, edge.Site.Type.Location);
        }
    }

    internal static IEnumerable<Diagnostic> EventValues(
        ModuleDecl module, ModuleAnalysis analysis, HashSet<string> eventUnions, bool eventUnionsKnown)
    {
        foreach (var emit in IntentInferrer.EmitStatementsOf(module))
        {
            var value = emit.Event;
            if (analysis.Typed.TypeOf(value) is not { } type || IntentInferrer.EmittedUnion(value, analysis) is not null)
                continue;
            var msg = ErrorOf(type, analysis) is { } err
                ? $"`emit` takes an event, and {Spelled(value)} is a case of the error `{err}`: an error is rejected, never emitted"
                : $"`emit` takes an event, and {Spelled(value)} is a value of `{InferredTypes.Spell(type)}`: "
                  + (WriteThroughUnion(type, analysis, module, _ => true) ?? "an event is a case of a union");
            yield return new Diagnostic(DiagnosticCodes.NotAnEvent, msg, DiagnosticSeverity.Error, value.Location);
        }

        foreach (var value in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(fn => fn.VerifyBlocks.SelectMany(b => b.Assertions).Concat(fn.ForallBlocks.SelectMany(b => b.Assertions)))
                     .SelectMany(a => a.Expected.EmitsValues ?? []))
        {
            if (analysis.Typed.TypeOf(value) is not { } type) continue;
            var spelled = $"{Spelled(value)} in an `emits` list";
            string? msg;
            if (ErrorOf(type, analysis) is { } err)
                msg = $"{spelled} is a case of the error `{err}`, not an event: an error is rejected, never emitted";
            else if (IntentInferrer.EmittedUnion(value, analysis) is not { } union)
                msg = $"{spelled} is a value of `{InferredTypes.Spell(type)}`, not an event: "
                    + (WriteThroughUnion(type, analysis, module, h => eventUnions.Contains(IntentInferrer.QualifiedName(h)))
                       ?? "an event is a case of a union that a function emits");
            else if (!eventUnions.Contains(IntentInferrer.QualifiedName(union)))
                msg = eventUnionsKnown
                    ? $"{spelled} names a case of `{union.Name}`, which no function emits, so no event can match it"
                      + (WriteThroughUnion(type, analysis, module, h => eventUnions.Contains(IntentInferrer.QualifiedName(h))) is { } hint ? $": {hint}" : "")
                    : null;
            else if (value is CallExpr { Target: var called } && analysis.CallCallee(called) is not null)
                msg = null;
            else
                msg = EventCaseNameOf(value, analysis.Typed) is { } cn && union.PayloadOf(cn) is not null
                    ? null : $"{spelled} names no case: write the event as a case through its union";
            if (msg is not null)
                yield return new Diagnostic(DiagnosticCodes.NotAnEvent, msg, DiagnosticSeverity.Error, value.Location);
        }

        static string? ErrorOf(BoundType type, ModuleAnalysis analysis) =>
            analysis.ResolveBaseType(type)?.Base is { } resolved
            && analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is { IsError: true } error ? error.Name : null;

        static string? WriteThroughUnion(BoundType type, ModuleAnalysis analysis, ModuleDecl module, Func<VariantDomain, bool> holds)
        {
            if (analysis.DomainsOfModule(module.Name) is not { } visible) return null;
            var scope = analysis.VariantInjectionScope();
            var caseName = UnionCases.NameOf(type.Type);
            var holders = visible.Domains
                .Where(c => c.DeclaringModule is { } declaring && !visible.IsForeignPrivate(c) && !c.IsError && holds(c)
                    && c.TypeCaseOf(caseName) is not null
                    && analysis.CaseTypeOf(new BoundType(TypeRef.Simple(c.Name), new BoundTypeIdentity.Declared(declaring, c.Name), []), caseName, scope) is { } held
                    && ModuleAnalysis.SameType(held, type))
                .Select(c => string.Equals(c.DeclaringModule, module.Name, StringComparison.Ordinal)
                    ? $"`{c.Name}.{caseName}(…)`" : $"`{c.DeclaringModule}.{c.Name}.{caseName}(…)`")
                .ToList();
            return holders.Count == 0 ? null : $"write the case through its union, as {string.Join(" or ", holders)}";
        }

        static string Spelled(AstNode value) => value switch
        {
            IfExpr => "an `if`",
            MatchExpr => "a `match`",
            TableExpr => "a `table`",
            _ => $"`{TrulicExpressionFormatter.Format(value)}`",
        };
    }

    internal static string? EventCaseNameOf(AstNode value, BoundFacts typed) => value switch
    {
        ConstructExpr construct => construct.Type.Name.Split('.')[^1],
        CallExpr { Target: var head } => (typed.SymbolOf(head) as Symbol.Variant)?.Name,
        IdentifierExpr head => head.Name,
        QualifiedIdentifierExpr head => head.Parts[^1],
        _ => null,
    };

    internal static IEnumerable<Diagnostic> BinderSpellsCase(ModuleDecl module, ModuleAnalysis analysis)
    {
        var scope = analysis.VariantInjectionScope();
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            foreach (var node in Descendants(root.Node))
            {
                if (!seen.Add(node)) continue;
                switch (node)
                {
                    case MatchExpr match:
                        var handling = RejectionSites.HandlingOf(match, analysis.HandlingForms);
                        foreach (var arm in match.Arms)
                            foreach (var d in CheckPattern(arm.Pattern, handling, analysis, scope)) yield return d;
                        break;
                    case TableExpr table:
                        foreach (var cell in table.Rows.SelectMany(r => r.Patterns))
                            foreach (var d in CheckPattern(cell, null, analysis, scope)) yield return d;
                        break;
                }
            }

        static IEnumerable<Diagnostic> CheckPattern(AstNode top, RejectionHandling? handling, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
        {
            foreach (var (binder, slot, isTop) in Binders(top, analysis.Typed.PatternSlotOf(top), analysis, isTop: true))
            {
                if (isTop && handling is not null && KindSpelled(binder.Name, handling) is { } kind)
                {
                    var sharing = RejectionSites.OwnersSharing(handling, kind.Name);
                    var msg = sharing.Count == 0
                        ? $"`{binder.Name}` binds the success value; the kind of `{kind.Owner}` is `{kind.Name}`. Write `{kind.Name}` to handle the kind, or rename `{binder.Name}` to keep the binding."
                        : $"`{binder.Name}` binds the success value; {string.Join(" and ", sharing.Select(o => $"`{o.Errors.Format()}`"))} each declare the kind `{kind.Name}`. Write {string.Join(" or ", sharing.Select(o => $"`{o.Errors.Format()}.{kind.Name}`"))} to handle a kind, or rename `{binder.Name}` to keep the binding.";
                    yield return new Diagnostic(DiagnosticCodes.BinderSpellsCase, msg, DiagnosticSeverity.Warning, binder.Location);
                    continue;
                }
                if (slot is not null && CaseSpelled(binder.Name, slot, analysis, scope) is { } found)
                {
                    var noun = MatchPatternPolicyFunctions.CaseNoun(found.Owner);
                    yield return new Diagnostic(DiagnosticCodes.BinderSpellsCase,
                        $"`{binder.Name}` binds the value, so it matches every `{slot.Type.Format()}`; the {noun} is `{found.Name}`. Write `{found.Name}` to match the {noun}, or rename `{binder.Name}` to keep the binding.",
                        DiagnosticSeverity.Warning, binder.Location);
                }
            }
        }

        static IEnumerable<(IdentifierExpr Binder, BoundType? Slot, bool IsTop)> Binders(AstNode pattern, BoundType? slot, ModuleAnalysis analysis, bool isTop)
        {
            switch (pattern)
            {
                case BindingPattern binding when ExpressionTypes.TopBinder(binding) is { } name:
                    yield return (name, slot, isTop); yield break;
                case IdentifierExpr id when ExpressionTypes.IsBinder(id):
                    yield return (id, slot, isTop); yield break;
                case UnaryExpr or BinaryExpr:
                    yield break;
            }
            foreach (var below in PatternPositions.Below(pattern, slot, null, analysis))
                foreach (var nested in Binders(below.Node, below.Slot, analysis, isTop: false))
                    yield return nested;
        }

        static (string Owner, string Name)? KindSpelled(string binder, RejectionHandling handling)
        {
            foreach (var owner in handling.Owners ?? [handling])
                foreach (var kind in owner.Kinds)
                    if (MatchPatternPolicyFunctions.SpellsCase(binder, kind)) return (owner.Errors.Format(), kind);
            return null;
        }

        static (CaseOwner Owner, string Name)? CaseSpelled(string binder, BoundType slot, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
        {
            if (OptionOrdering.IsOption(slot, analysis))
            {
                foreach (var name in (string[])["Some", "None"])
                    if (MatchPatternPolicyFunctions.SpellsCase(binder, name)) return (CaseOwner.TypeCase, name);
                return null;
            }
            if (analysis.VariantDomainOf(slot, scope) is not { } domain) return null;
            foreach (var variant in domain.EffectiveVariants)
            {
                var spelled = UnionCases.TypeOf(variant) is { } type ? type.Name.Split('.')[^1] : variant.Name;
                if (!MatchPatternPolicyFunctions.SpellsCase(binder, spelled)) continue;
                var owner = domain.IsEnum ? CaseOwner.Member : domain.IsError ? CaseOwner.Kind
                    : UnionCases.TypeOf(variant) is not null ? CaseOwner.TypeCase : CaseOwner.Variant;
                return (owner, variant.Name);
            }
            return null;
        }

        static IEnumerable<AstNode> Descendants(AstNode root)
        {
            yield return root;
            foreach (var child in AstWalk.Children(root))
                foreach (var d in Descendants(child)) yield return d;
        }
    }

    internal static IEnumerable<Diagnostic> VerifyExpectations(ModuleDecl module)
    {
        var patternLists = AllVerifyBlocks(module)
            .SelectMany(b => b.Assertions)
            .Where(a => a.Expected.PatternItems is not null)
            .Select(a => a.Expected.PatternItems!)
            .ToList();

        foreach (var items in patternLists)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (ColonlessPath(items[i]) is not { } fieldPath) continue;
                var joins = i > 0 && FieldOf(items[i - 1]) is { } before
                    && before.SequenceEqual(PathParts(fieldPath), StringComparer.Ordinal)
                    && TakesAJoin(items[i - 1], before);
                var path = fieldPath switch { IdentifierExpr id => id.Name, QualifiedIdentifierExpr q => string.Join(".", q.Parts), _ => "<field>" };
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
            var (path, start, spans) = item switch
            {
                { Field: { } field } => (field.Path, field.Location, field.PartSpans),
                { BoundPath: { } chain } => (chain, item.Location, item.BoundPathSpans),
                _ => ((IReadOnlyList<string>?)null, item.Location, (IReadOnlyList<NameSpan>?)null),
            };
            if (path is not null)
            {
                foreach (var d in OldSpellingsIn(path, start, 0, spans)) yield return d;
                continue;
            }
            if (!item.ColonBound || item.Predicate is null) continue;
            var reported = new HashSet<string>(StringComparer.Ordinal);
            var reportedAt = new HashSet<SourceLocation>();
            foreach (var (entry, at, parent, entrySpans) in NestedEntries(item.Predicate))
            {
                if (entrySpans is null)
                {
                    if (reported.Add(string.Join(".", entry)))
                        foreach (var d in OldSpellingsIn(entry, at, parent, null)) yield return d;
                    continue;
                }
                foreach (var d in OldSpellingsIn(entry, at, 0, entrySpans))
                    if (reportedAt.Add(d.Location)) yield return d;
            }
        }

        static IEnumerable<VerifyBlock> AllVerifyBlocks(ModuleDecl m) =>
            m.Declarations.SelectMany<AstNode, VerifyBlock>(d => d switch
            {
                FunctionDecl fn => fn.VerifyBlocks,
                TypeAliasDecl a => a.VerifyBlocks,
                ShapeDecl { Transitions: { } t } => t.VerifyBlocks,
                EntityDecl { Transitions: { } t } => t.VerifyBlocks,
                UnionDecl { Transitions: { } t } => t.VerifyBlocks,
                _ => [],
            });
        static AstNode? ColonlessPath(VerifyPatternItem item) =>
            !item.ColonBound && item.Predicate is BinaryExpr { Operator: "<" or ">" or "<=" or ">=" or "==" or "!=" } cmp
            && (cmp.Left is QualifiedIdentifierExpr || cmp.Left is IdentifierExpr { Name: not "_" }) ? cmp.Left : null;
        static IReadOnlyList<string> PathParts(AstNode p) => p switch { IdentifierExpr id => [id.Name], QualifiedIdentifierExpr q => q.Parts, _ => [] };
        static IReadOnlyList<string>? FieldOf(VerifyPatternItem item) => item.BoundPath ?? (ColonlessPath(item) is { } p ? PathParts(p) : null);
        static bool TakesAJoin(VerifyPatternItem item, IReadOnlyList<string> path)
        {
            if (!item.ColonBound) return true;
            return item.Predicate is { } pred && Comps(pred);
            bool Comps(AstNode p) => p is BinaryExpr { Operator: "&&" } c ? Comps(c.Left) && Comps(c.Right) : ComparisonPatterns.AsFieldComparison(p, path) is not null;
        }
        static string ComparisonText(AstNode p) => p is BinaryExpr cmp ? $"{cmp.Operator} {TrulicExpressionFormatter.Format(cmp.Right)}" : "…";
        static string ConditionText(AstNode p) => p is BinaryExpr c && ComparisonPatterns.IsChainOperator(c.Operator)
            ? $"{ConditionText(c.Left)} {c.Operator} {ConditionText(c.Right)}" : ComparisonText(p);
        static IEnumerable<Diagnostic> OldSpellingsIn(IReadOnlyList<string> path, SourceLocation start, int written, IReadOnlyList<NameSpan>? spans)
        {
            for (var i = written; i < path.Count; i++)
            {
                if (MemberSpellings.CurrentOf(path[i]) is null) continue;
                yield return MemberSpellings.OldSpelling(path[i],
                    spans is { } segs && i < segs.Count ? segs[i].Start
                        : new SourceLocation(start.Line, start.Column + path.Skip(written).Take(i - written).Sum(s => s.Length + 1)));
            }
        }
        static IEnumerable<(IReadOnlyList<string> Path, SourceLocation At, int Parent, IReadOnlyList<NameSpan>? Spans)> NestedEntries(AstNode pred) => pred switch
        {
            BinaryExpr c when ComparisonPatterns.IsChainOperator(c.Operator) => NestedEntries(c.Left).Concat(NestedEntries(c.Right)),
            BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=", Left: QualifiedIdentifierExpr { End: null } path } cmp
                when path.Location == cmp.Location => [(path.Parts, path.Location, path.Parts.Count - 1, path.PartSpans)],
            _ => [],
        };
    }

    internal static IEnumerable<Diagnostic> VerifyRowLabels(BoundModule module)
    {
        foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
        {
            foreach (var row in fn.Verify.SelectMany(b => b.Rows).Concat(fn.Forall.SelectMany(b => b.Rows)))
                foreach (var d in AnalyzeVerifyRow(fn.Written, row)) yield return d;
        }
        foreach (var t in module.Declarations.Select(d => d switch
            { BoundRecordDecl record => record.Transitions, BoundUnionDecl union => union.Transitions, _ => null })
            .OfType<BoundTransitions>())
        {
            foreach (var row in t.Verify.SelectMany(b => b.Rows).Concat(t.Forall.SelectMany(b => b.Rows)))
                foreach (var named in row.Written.TransitionHead()?.Arguments.OfType<FieldAssignment>() ?? [])
                    if (named.Path is [var label] && !t.CapabilitiesInForce.Contains(label, StringComparer.Ordinal)
                        && t.CapabilitiesInForce.FirstOrDefault(c => string.Equals(c, label, StringComparison.OrdinalIgnoreCase)) is { } cap)
                        yield return CapabilityCaseMismatch(label, cap, named.Location);
        }

        static IEnumerable<Diagnostic> AnalyzeVerifyRow(FunctionDecl fn, BoundVerifyRow bound)
        {
            var row = bound.Written;
            var filledParams = new HashSet<int>();
            var filledCaps = new HashSet<string>(StringComparer.Ordinal);
            var labelled = false;
            var positional = 0;
            var positionalParams = new List<(int Parameter, AstNode Input)>();

            foreach (var input in row.Inputs)
            {
                if (input is FieldAssignment { Path: [var label] } named)
                {
                    labelled = true;
                    var pIdx = -1;
                    for (var k = 0; k < fn.Params.Count; k++)
                        if (string.Equals(fn.Params[k].Name, label, StringComparison.Ordinal)) { pIdx = k; break; }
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
                    yield return new Diagnostic(DiagnosticCodes.PositionalRowInputAfterLabel,
                        "A positional verify-row input cannot follow a labelled input", DiagnosticSeverity.Error, input.Location)
                    { Label = "label this input", Help = "move positional inputs before labels, or label this input" };

                if (HirTyping.PositionalRowSlot(fn, positional) is not { } slot)
                    yield return new Diagnostic(DiagnosticCodes.ExtraPositionalRowInput,
                        $"Function '{fn.Name}' has no positional verify-row slot for this input", DiagnosticSeverity.Error, input.Location)
                    { Label = "extra positional row input", Help = "remove this extra input" };
                else if (slot.Kind == RowSlotKind.Parameter)
                {
                    if (!filledParams.Add(positional)) yield return DuplicateRow(fn.Params[positional].Name, input.Location, InputWidth(input));
                    positionalParams.Add((positional, input));
                }
                else if (slot.Kind == RowSlotKind.Capability && !filledCaps.Add(slot.Name))
                    yield return DuplicateRow(slot.Name, input.Location, InputWidth(input));
                positional++;
            }

            for (var i = 0; i < fn.Params.Count; i++)
                if (!filledParams.Contains(i))
                    yield return new Diagnostic(DiagnosticCodes.MissingRowParameter,
                        $"Verify row does not supply parameter '{fn.Params[i].Name}' of function '{fn.Name}'", DiagnosticSeverity.Error, row.Location)
                    { Label = $"missing `{fn.Params[i].Name}`", Help = $"add `{fn.Params[i].Name}: value`" };

            for (var i = 0; i < positionalParams.Count; i++)
            {
                var left = positionalParams[i];
                if (IsEcho(fn.Params[left.Parameter], left.Input)) continue;
                var leftFmt = fn.Params[left.Parameter].Type.Format();
                for (var j = i + 1; j < positionalParams.Count; j++)
                {
                    var right = positionalParams[j];
                    if (IsEcho(fn.Params[right.Parameter], right.Input)) continue;
                    if (!string.Equals(leftFmt, fn.Params[right.Parameter].Type.Format(), StringComparison.Ordinal)) continue;
                    var fp = fn.Params[left.Parameter];
                    var sp = fn.Params[right.Parameter];
                    yield return new Diagnostic(DiagnosticCodes.SameTypedRowInputsShouldBeLabelled,
                        $"Parameters '{fp.Name}' and '{sp.Name}' have declared type '{leftFmt}' and are passed positionally; name them",
                        DiagnosticSeverity.Warning, left.Input.Location)
                    { Label = "name this input and the suffix", Help = "write " + VerifyRowLabelFixPlan.Render(row, left.Input, input => bound.SlotOf(input)?.Name), Found = fp.Name };
                    yield break;
                }
            }
        }

        static bool IsEcho(ParamDecl p, AstNode input) => input is IdentifierExpr id && string.Equals(id.Name, p.Name, StringComparison.Ordinal);
        static Diagnostic DuplicateRow(string name, SourceLocation loc, int len) =>
            new(DiagnosticCodes.DuplicateRowInput, $"Verify row supplies '{name}' more than once", DiagnosticSeverity.Error, loc) { Length = len, Label = "duplicate row input" };
        static int LabelWidth(FieldAssignment n, string l) => n.PartSpans is [{ } s] && s.End.Line == s.Start.Line ? s.End.Column - s.Start.Column : l.Length;
        static int InputWidth(AstNode input) => input.End is { } e && e.Line == input.Location.Line ? e.Column - input.Location.Column : 1;
        static Diagnostic CapabilityCaseMismatch(string label, string cap, SourceLocation loc) => new(
            DiagnosticCodes.CapabilityLabelCaseMismatch, $"Capability label '{label}' does not match the declared spelling '{cap}'", DiagnosticSeverity.Error, loc)
        { Length = label.Length, Label = $"write `{cap}`", Help = $"replace `{label}` with `{cap}`", Expected = [cap], Found = label };
    }
}
