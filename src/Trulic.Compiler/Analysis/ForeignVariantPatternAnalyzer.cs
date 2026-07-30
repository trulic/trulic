using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// #597: refuses a <c>match</c> arm — or a <c>table</c> row pattern — that names
/// a variant of a union OTHER than the subject's (<c>Other.Bumped(a)</c> over an
/// <c>Ev</c> subject). Such a pattern can never match, so the branch is dead:
/// the verification tier types the arm's payload bindings from the foreign union
/// and reports a green <c>Verified</c> for an obligation no execution can
/// exercise, while codegen refuses the same program with a raw Roslyn CS8121.
/// One located <see cref="DiagnosticCodes.ForeignUnionVariantPattern"/> replaces
/// both, naming the variant, the union it belongs to, and the subject's union.
/// <para>
/// This is a GATE, not a repair. The tier still PRODUCES the vacuous
/// <c>Verified</c> — <c>ExtendWithArmBindings</c> takes
/// <c>PatternUnionOwner(pattern) ?? subjectOwner</c>, so a qualified pattern
/// types its bindings from the foreign union whether or not the subject pins —
/// and this error simply stops the pipeline before that outcome can be
/// reported. Where the subject does NOT pin (below), the tier's behaviour is
/// unchanged and the vacuous <c>Verified</c> remains, contained only by
/// <c>IncrementalDriver</c>'s early returns on semantic and Roslyn errors,
/// which is why no green row was ever surfaced through the CLI or LSP. Closing
/// the class needs the OWNER to reconcile the pattern's qualifier with the
/// subject's union; that is not this analyzer.
/// </para>
/// <para>
/// SCOPE — the load-bearing restriction inherited from #587/#598: a pattern is
/// judged only against a subject whose union is <b>positively</b> determined
/// from its declared type, resolved by the binder
/// (<see cref="ExpressionTypes.ResolveDeclaredType"/>) over the scope
/// <see cref="BoundSites"/> threads, so a <c>let</c> rebinding, a lambda
/// parameter, or an arm payload binding is honoured rather than shadowed by the
/// root's parameter of the same name. Where the subject does not type — a call
/// result (<c>match Id(evt)</c>), an un-annotated <c>let</c>, an alias-typed
/// union (<c>type EvA: Ev</c>) — the analyzer stays SILENT, and such a module
/// still passes <c>compile check</c> and emits the CS8121 this code exists to
/// replace. It never infers the subject's union from the arm names: that
/// approach produced both a false positive and a false negative on #598 and was
/// removed there; the same reasoning applies verbatim here, with the extra
/// weight that this code is a hard, non-overridable error.
/// </para>
/// <para>
/// Three neighbours are deliberately not this analyzer's business. A pattern
/// naming a variant that exists NOWHERE is #592 — silent here, because "is a
/// variant of X" would be a false claim. A transition arrow whose target is
/// qualified with a foreign union is reported by
/// <c>TransitionAnalyzer.CheckExhaustiveness</c> under TRULIC2006, which
/// already owns arrow-variant validity. A foreign variant in VALUE position
/// (<c>d with { S: Other.Active }</c>, <c>return Other.Draft</c>) is #612: an
/// assignability question over the declared target type, with no dead branch
/// and no obligation discharged — owned by <see cref="TypeChecker"/>
/// (TRULIC2099, <c>TypeChecker.ForeignVariantValues.cs</c>) rather than by
/// this pattern-scoped walk.
/// </para>
/// </summary>
public static class ForeignVariantPatternAnalyzer
{
    /// <summary>Single-module entry point (tests and single-file tooling).</summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    /// <summary>
    /// Walks every code root <see cref="CodeRootEnumerator"/> enumerates —
    /// function bodies and <c>check</c> clauses, shape / entity checks and
    /// transition arrows, refined-alias checks, projection <c>init</c> and
    /// handler bodies — so a foreign-variant pattern is caught wherever codegen
    /// would lower it. <paramref name="allModules"/> is the analysis set, used
    /// to type members declared in imported modules.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var roots = CodeRootEnumerator.Enumerate(module).ToList();
        // A module of pure data declarations lowers no code root, so it never
        // pays for the member-typing index.
        if (roots.Count == 0)
            return diagnostics;

        var analysis = ModuleAnalysis.Build(module, allModules);
        foreach (var root in roots)
            foreach (var site in BoundSites.Collect(root, analysis, IsPatternSite))
                CheckSite(site, analysis, symbols, diagnostics);
        return diagnostics;
    }

    private static bool IsPatternSite(AstNode node) => node is MatchExpr or TableExpr;

    private static void CheckSite(
        BoundSite site, ModuleAnalysis analysis, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        switch (site.Node)
        {
            case MatchExpr match:
            {
                var union = SubjectUnionOf(match.Subject, site.Scope, analysis, symbols);
                if (union is null) return;
                foreach (var arm in match.Arms)
                    CheckPattern(arm.Pattern, union, match.Subject, symbols, Site.MatchArm, diagnostics);
                return;
            }

            case TableExpr table:
            {
                // Each input var is its own subject: column i's patterns answer
                // to column i's union, never to a neighbour's.
                var columns = table.InputVars
                    .Select(v => (Subject: v, Union: SubjectUnionOf(v, site.Scope, analysis, symbols)))
                    .ToList();
                foreach (var row in table.Rows)
                {
                    var width = Math.Min(row.Patterns.Count, columns.Count);
                    for (var col = 0; col < width; col++)
                        if (columns[col].Union is { } union)
                            CheckPattern(
                                row.Patterns[col], union, columns[col].Subject, symbols,
                                Site.TableRow, diagnostics);
                }
                return;
            }
        }
    }

    /// <summary>The construct the pattern sits in — vocabulary for the message.</summary>
    private enum Site
    {
        MatchArm,
        TableRow,
    }

    /// <summary>
    /// The union a subject expression denotes, or null when it does not
    /// positively type to one. Typing is the binder's
    /// (<see cref="ExpressionTypes.ResolveDeclaredType"/>); turning the type
    /// NAME into a variant domain is <c>VariantDomains.DomainOf</c>'s (#613),
    /// so the effective error variants (extern faults, the injected
    /// <c>InvalidState</c>) are the same set the exhaustiveness tier sees.
    /// A refined alias over a union resolves to the ALIAS name, which is not a
    /// union entry — so it declines. NOTE the deliberate asymmetry with the
    /// VALUE rule (TRULIC2099), which resolves alias chains as of #612's
    /// round-6 review: there the legal same-union spelling compiles, so a
    /// refusal replaces a real host error, whereas an alias-typed match
    /// SUBJECT does not lower at all (#620, matrix
    /// <c>pattern/alias-of-union/bare-nullary</c> → CS0103), so firing here
    /// would stack a diagnostic on an already-broken construct instead of
    /// replacing one. This decline should follow the value rule once #620
    /// lands. It matches the alias decline in
    /// <c>TransitionAnalyzer.ResolveSubjectDomain</c>.
    /// <para>
    /// <c>includeErrorTypes</c> matches the exhaustiveness tier's own strategy-1
    /// lookup so a built-in error subject (<c>ExternFault</c>) is admitted. It
    /// happens to be unobservable today — <c>ExternFault</c> is also in the
    /// built-in TYPE set — so a mutant flipping it survives; it is kept because
    /// a future built-in error name that is not also a type would otherwise be
    /// skipped silently.
    /// </para>
    /// </summary>
    private static VariantDomain? SubjectUnionOf(
        AstNode subject,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        SymbolTable symbols)
    {
        var declared = ExpressionTypes.ResolveDeclaredType(subject, scope, analysis);
        return declared is null
            ? null
            : VariantDomains.DomainOf(
                symbols.ResolveType(declared, includeErrorTypes: true), symbols);
    }

    private static void CheckPattern(
        AstNode pattern,
        VariantDomain subjectUnion,
        AstNode subjectExpr,
        SymbolTable symbols,
        Site site,
        List<Diagnostic> diagnostics)
    {
        // Wildcards, literals, and comparison patterns name no variant. The
        // early return is a clarity guard rather than a behavioural one: without
        // it the owner lookup below simply finds nothing for a null name, so a
        // mutant removing it is equivalent.
        var variant = MatchArmSubsumption.VariantName(pattern);
        if (variant is null)
            return;

        var owners = ForeignOwners(pattern, variant, subjectUnion, symbols);
        if (owners.Count == 0)
            return;

        var ownerText = string.Join(" or ", owners.Select(o => $"'{o}'"));
        var (subjectNoun, siteNoun) = site == Site.MatchArm
            ? ("match subject", "arm")
            : ("table input", "row");
        // The subject's union may carry a SAME-NAMED variant (the #597 repro:
        // both unions declare `Bumped`), in which case re-qualifying is the fix;
        // otherwise the name is simply not part of the domain being matched.
        var fix = subjectUnion.Declares(variant)
            ? $"qualify it with '{subjectUnion.Name}'"
            : $"name a variant of '{subjectUnion.Name}'";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantPattern,
            $"Pattern '{variant}' is a variant of {ownerText}, not of '{subjectUnion.Name}' — the declared " +
            $"union of {subjectNoun} '{TransitionAnalyzer.DescribeSubject(subjectExpr)}'. " +
            $"The {siteNoun} can never match; {fix} or remove it.",
            DiagnosticSeverity.Error,
            pattern.Location));
    }

    /// <summary>
    /// The union(s) a pattern's variant really belongs to when that is NOT the
    /// subject's union, or empty when there is nothing to report. Empty covers
    /// every honest-refusal case: a correctly-qualified pattern, a qualifier
    /// that is not a union, a variant the named union does not declare either
    /// (#592), and a bare name no visible union declares.
    /// </summary>
    private static List<string> ForeignOwners(
        AstNode pattern,
        string variant,
        VariantDomain subjectUnion,
        SymbolTable symbols)
    {
        // The owner comes from the SAME extractor the verification tier's
        // `ExtendWithArmBindings` uses to type the arm's payload bindings, so
        // this refuses exactly the patterns that tier would otherwise type from
        // the wrong union — the defect #597 reports.
        var qualifier = ExpressionTypes.PatternUnionOwner(pattern);
        if (qualifier is not null)
        {
            var owner = VariantDomains.DomainOf(
                symbols.ResolveType(qualifier, includeErrorTypes: true), symbols);
            if (owner is null || SameUnion(owner.Name, subjectUnion.Name))
                return [];
            return owner.Declares(variant) ? [owner.Name] : [];
        }

        if (subjectUnion.Declares(variant))
            return [];

        // A bare pattern the subject's union does not declare. Report only when
        // some visible union POSITIVELY declares it — otherwise the name is a
        // typo (#592), a shape, or a binding, and this analyzer has nothing
        // true to say. Reached only on the error path, so the scan never sits
        // on the compile hot path.
        //
        // Every candidate goes through the SAME `VariantDomains.DomainOf` the qualified
        // path above uses, so both spellings of one arm answer to one variant
        // set. Reading `ErrorDecl.Variants` raw here instead would miss the
        // injected `InvalidState` and extern faults, and a bare arm naming one
        // would find no owner and pass silently — the raw-vs-effective split
        // that #598's review found on the alias path, in a second place.
        //
        // No need to exclude the subject's own union: it is here precisely
        // because that union does NOT declare the variant, and both sides now
        // read the same effective set.
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in symbols.AllTypes)
        {
            var owner = VariantDomains.DomainOf(entry, symbols);
            if (owner is not null && owner.Declares(variant))
                found.Add(owner.Name);
        }
        return found.ToList();
    }

    private static bool SameUnion(string a, string b) =>
        string.Equals(a, b, StringComparison.Ordinal);

}
