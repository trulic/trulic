using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>A resolvable call written in a body: the call node (its identity
/// distinguishes sites that share a callee name), the optional qualifier
/// written before the name (an import alias or module path), and the short
/// callee name.</summary>
internal readonly record struct RejectionCallSite(CallExpr Call, string? Qualifier, string Name);

/// <summary>
/// The single owner of "which operations in this body can reject". Both the
/// rejection call graph (<see cref="TypeChecker"/>, which turns the answer into
/// <see cref="Diagnostics.DiagnosticCodes.UnhandledRejection"/> /
/// <see cref="Diagnostics.DiagnosticCodes.ProjectionRejectionWithoutContract"/>)
/// and the coverage obligations (<see cref="ContractValidator"/>, which uses it
/// to know where a short-circuiting fold stops) read it from here, so the two
/// can never disagree about what "reject-capable" means.
/// </summary>
internal static class RejectionSites
{
    /// <summary>Every <c>reject</c> statement under a node, via the shared
    /// <see cref="AstWalk.Children"/> surface so a reject nested in any
    /// expression or statement form is reached.</summary>
    public static IEnumerable<RejectStatement> FindRejectStatements(AstNode node)
    {
        if (node is RejectStatement reject)
            yield return reject;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in FindRejectStatements(child))
                yield return nested;
    }

    /// <summary>
    /// Yields every <see cref="CallExpr"/> that is the direct subject of a
    /// <c>match</c> — these are explicitly handled. Yields the call node itself
    /// (not its name), so the caller keys handled state on site identity, and
    /// regardless of whether the subject was written bare (<c>Parse(x)</c>) or
    /// qualified (<c>E1.Parse(x)</c>). The traversal recurses through the shared
    /// <see cref="AstWalk.Children"/> surface, so a match nested in any
    /// expression form is reached.
    /// </summary>
    public static IEnumerable<CallExpr> FindMatchSubjectCallSites(AstNode node)
    {
        if (node is MatchExpr { Subject: CallExpr subjectCall })
            yield return subjectCall;
        foreach (var child in AstWalk.Children(node))
            foreach (var site in FindMatchSubjectCallSites(child))
                yield return site;
    }

    /// <summary>
    /// Yields every resolvable call site in an expression tree: calls whose
    /// target is a bare identifier (<c>Fn(x)</c>) or a qualified identifier
    /// (<c>E1.Fn(x)</c> — an import alias or module path). Qualified targets
    /// were previously invisible, so an alias-qualified rejecter escaped the
    /// call-graph obligations entirely (#468(b)). UFCS member calls are lowered
    /// to bare static calls before this runs, so member-access targets carry no
    /// resolvable rejection callee.
    /// <para>
    /// The walk recurses through the shared <see cref="AstWalk.Children"/>
    /// surface — including the call's own children (target and arguments) — so
    /// a rejecter reached through any expression form (if-expression branch,
    /// list element, unary/index/table position, …) is seen, closing the
    /// hand-enumerated-node-kinds hole in the #468 follow-up.
    /// </para>
    /// </summary>
    public static IEnumerable<RejectionCallSite> FindCallSites(AstNode node)
    {
        if (node is CallExpr call)
        {
            switch (call.Target)
            {
                case IdentifierExpr id:
                    yield return new RejectionCallSite(call, null, id.Name);
                    break;
                case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                    yield return new RejectionCallSite(
                        call,
                        string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)),
                        qid.Parts[qid.Parts.Count - 1]);
                    break;
            }
        }

        foreach (var child in AstWalk.Children(node))
            foreach (var site in FindCallSites(child))
                yield return site;
    }

    /// <summary>A set keyed on call-site identity rather than the structural
    /// equality every AST record has — one handled <c>match Parse(x)</c> must
    /// not suppress a different, unhandled <c>Parse(x)</c> (#468(a)).</summary>
    public static HashSet<CallExpr> NewCallSiteSet() =>
        new(ReferenceComparer<CallExpr>.Instance);

    /// <summary>
    /// Whether a body can reject: it contains a <c>reject</c> statement, or it
    /// calls a rejecting function whose result is not the subject of a
    /// <c>match</c>. This is exactly the determination that drives
    /// <see cref="Diagnostics.DiagnosticCodes.ProjectionRejectionWithoutContract"/>,
    /// so a body that type-checks under a contract is reject-capable iff this
    /// returns <c>true</c>.
    /// </summary>
    public static bool IsRejectCapable(
        AstNode root, Func<string?, string, FunctionDecl?> resolveCallee)
    {
        foreach (var _ in FindRejectStatements(root))
            return true;

        var handled = NewCallSiteSet();
        foreach (var subject in FindMatchSubjectCallSites(root))
            handled.Add(subject);

        foreach (var site in FindCallSites(root))
        {
            if (handled.Contains(site.Call))
                continue;
            var callee = resolveCallee(site.Qualifier, site.Name);
            if (callee is not null && ExternContracts.GetEffectiveRejects(callee) is not null)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Resolve a written call target to its declaring function. Bare names
    /// prefer a module-local function, then any imported one. A qualified
    /// target (<c>E1.Risky</c>) resolves through the alias-qualified name the
    /// symbol table registers on import (<c>"{alias}.{name}"</c>), falling back
    /// to the qualifier's last segment for a direct module-path call
    /// (<c>Lib.Validation.Risky</c>). Returns <c>null</c> when nothing resolves
    /// — a variant constructor or an out-of-scope name.
    /// </summary>
    public static FunctionDecl? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> moduleFunctions) =>
        ResolveCallee(qualifier, name, symbols, moduleFunctions, out _);

    /// <summary>
    /// As <see cref="ResolveCallee(string?, string, SymbolTable, IReadOnlyDictionary{string, FunctionDecl})"/>,
    /// additionally reporting the module that DECLARED the resolved function
    /// (<c>null</c> when nothing resolves). The declaring module is what a
    /// caller needs to read the callee's signature in the vocabulary it was
    /// written in — a parameter's type name means whatever THAT module's
    /// import closure says it means, not whatever the calling module can see
    /// (PR #624 review, round 10). Kept here so the declaring module and the
    /// declaration itself always come from one resolution order.
    /// </summary>
    public static FunctionDecl? ResolveCallee(
        string? qualifier,
        string name,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> moduleFunctions,
        out string? declaringModule)
    {
        declaringModule = null;
        if (qualifier is null)
        {
            if (moduleFunctions.TryGetValue(name, out var local))
            {
                declaringModule = symbols.ModuleName;
                return local;
            }
            var entry = symbols.ResolveFunction(name);
            if (entry?.Declaration is not FunctionDecl imported)
                return null;
            declaringModule = entry.ModuleName;
            return imported;
        }

        var qualified = symbols.ResolveFunction(qualifier + "." + name);
        if (qualified?.Declaration is FunctionDecl direct)
        {
            declaringModule = qualified.ModuleName;
            return direct;
        }

        var lastSegment = LastSegment(qualifier);
        if (!string.Equals(lastSegment, qualifier, StringComparison.Ordinal))
        {
            var viaLast = symbols.ResolveFunction(lastSegment + "." + name);
            if (viaLast?.Declaration is FunctionDecl viaLastSegment)
            {
                declaringModule = viaLast.ModuleName;
                return viaLastSegment;
            }
        }

        return null;
    }

    /// <summary>Index a module's own functions by short name, first declaration
    /// winning — the map <see cref="ResolveCallee"/> prefers over imports.</summary>
    public static Dictionary<string, FunctionDecl> IndexModuleFunctions(ModuleDecl module)
    {
        var byName = new Dictionary<string, FunctionDecl>(StringComparer.Ordinal);
        foreach (var f in module.Declarations.OfType<FunctionDecl>())
            if (!byName.ContainsKey(f.Name))
                byName[f.Name] = f;
        return byName;
    }

    private static string LastSegment(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx < 0 ? qualified : qualified.Substring(idx + 1);
    }

    /// <summary>Reference-identity comparer so a value-equality record (every
    /// AST node) can key a set on node identity rather than structural
    /// equality.</summary>
    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new();
        public bool Equals(T? a, T? b) => ReferenceEquals(a, b);
        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
