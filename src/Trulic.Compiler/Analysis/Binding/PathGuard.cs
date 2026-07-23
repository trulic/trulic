using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// A lexically-enclosing path predicate carried to a bound site (see
/// <see cref="BoundSites"/>) so a consumer reasoning about the site (e.g. a
/// decision-table VC discharge) can narrow to the reachable path. Three forms,
/// each asserted (negated when <see cref="Negated"/>) only over a binding it
/// actually constrains:
/// <list type="bullet">
///   <item><b>Boolean condition</b> (<see cref="SubjectVar"/> and
///   <see cref="RowPatterns"/> null): an <c>if</c>/<c>else</c> condition, a
///   match-arm <c>when</c> guard, or a code root's entry precondition —
///   <see cref="Node"/> is the condition.</item>
///   <item><b>Subject pattern</b> (<see cref="SubjectVar"/> set): a match-arm
///   PATTERN (or a first-match exclusion of an earlier arm's pattern) on the
///   bare-identifier match subject — <see cref="Node"/> is the pattern,
///   predicated on the binding named <see cref="SubjectVar"/> (same-variable
///   only). When <see cref="CompanionGuard"/> is set the predicate is the
///   COMPOSITE "<see cref="Node"/> ∧ <see cref="CompanionGuard"/>" — a guarded
///   prior arm's first-match exclusion, which removes only the slice where both
///   the arm pattern AND its <c>when</c> guard held, so it is strictly weaker
///   than an unguarded arm's <c>¬pattern</c>.</item>
///   <item><b>Row patterns</b> (<see cref="RowPatterns"/> set): a first-match
///   exclusion of an EARLIER OUTER-TABLE ROW carried into a site nested in a
///   later row's result — the composite "<c>⋀ (var ~ pattern)</c>" over that
///   row's bare-identifier columns, carried negated. Sound for a consumer only
///   when every listed variable is a binding it constrains (else the negated
///   conjunction would over-exclude and must be dropped).</item>
/// </list>
/// </summary>
internal readonly record struct PathGuard(
    AstNode Node,
    bool Negated,
    string? SubjectVar = null,
    AstNode? CompanionGuard = null,
    IReadOnlyList<(string Var, AstNode Pattern)>? RowPatterns = null);
