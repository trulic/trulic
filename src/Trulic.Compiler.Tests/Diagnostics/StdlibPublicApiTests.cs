using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Diagnostics;

/// <summary>
/// PublicAPI-baseline discipline for the <c>stdlib/</c> corpus (#277). The
/// source-level analogue of <c>Trulic.Runtime</c>'s <c>PublicAPI.Shipped.txt</c>
/// ABI lock: every shipped stdlib module's public surface — exported types,
/// function signatures, union/error variants, shape and trait fields — is
/// rendered to a stable text snapshot at <c>stdlib/&lt;Module&gt;.public.txt</c>.
/// <para>
/// Any change to that surface (a rename, a new export, a changed signature)
/// produces a reviewable diff on the snapshot, separate from the source diff,
/// and fails the build until accepted with <c>UPDATE_GOLDENS=1</c>. A new stdlib
/// module ships with no snapshot, which fails this test until its baseline is
/// committed — the surface cannot ship unlocked.
/// </para>
/// </summary>
public class StdlibPublicApiTests
{
    private static string StdlibDir => Path.Combine(GoldenFile.RepoRoot(), "stdlib");

    public static TheoryData<string> StdlibModules()
    {
        var data = new TheoryData<string>();
        // Recurse and key on the relative path so a future nested layout
        // (e.g. stdlib/Money/Money.trulic) is discovered and its snapshot sits
        // beside it, rather than colliding on the bare file name.
        foreach (var path in Directory.GetFiles(StdlibDir, "*.trulic", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
            data.Add(Path.GetRelativePath(StdlibDir, path));
        return data;
    }

    [Theory]
    [MemberData(nameof(StdlibModules))]
    public void StdlibModule_PublicSurface_MatchesSnapshot(string fileName)
    {
        var sourcePath = Path.Combine(StdlibDir, fileName);
        var module = TrulicParser.Parse(File.ReadAllText(sourcePath));

        var surface = RenderPublicSurface(module);

        var snapshotPath = Path.Combine(
            StdlibDir, Path.ChangeExtension(fileName, ".public.txt"));

        GoldenFile.AssertMatches(
            snapshotPath, surface,
            $"Public surface drift for stdlib module '{module.Name}'. " +
            "If this change is intentional, re-run with UPDATE_GOLDENS=1 and " +
            "review the snapshot diff as a deliberate API change.");
    }

    [Fact]
    public void TypeAlias_RejectionKinds_AppearInSurface()
    {
        // Rejection kinds named inline in a check clause are part of the alias's
        // surface and must show up in the snapshot (no stdlib alias uses this
        // today, so this guards the renderer for when one lands).
        var module = TrulicParser.Parse("""
            module Standard.Sample

            type Email: String
              check value.contains("@") rejects InvalidEmail("bad format")
            """);

        var surface = RenderPublicSurface(module);

        Assert.Contains(
            "type Email: String rejects InvalidEmail", surface, StringComparison.Ordinal);
    }

    /// <summary>
    /// Renders a module's public surface as deterministic, order-independent
    /// text. Top-level declarations are sorted (module order is not contract);
    /// fields, parameters, and variants keep their declared order (positional
    /// construction <em>is</em> contract). Behaviour — check/verify/proof
    /// blocks, bodies, examples, transitions — is deliberately excluded: it is
    /// not surface.
    /// </summary>
    internal static string RenderPublicSurface(ParsedModule module)
    {
        var sb = new StringBuilder();
        sb.Append(module.IsExtern ? "extern module " : "module ").Append(module.Name).Append('\n');

        var blocks = new List<(string SortKey, string Text)>();
        foreach (var decl in module.Declarations)
        {
            var rendered = RenderDecl(decl);
            if (rendered is { } block)
                blocks.Add(block);
        }

        foreach (var (_, text) in blocks.OrderBy(b => b.SortKey, StringComparer.Ordinal))
            sb.Append('\n').Append(text).Append('\n');

        return sb.ToString();
    }

    // Kind ordering keeps related declarations grouped in the snapshot.
    private static (string SortKey, string Text)? RenderDecl(DeclarationSyntax decl) => decl switch
    {
        // A bare (internal) extern and a private declaration are not part of
        // the public surface.
        _ when VisibilityRules.Of(decl) is { } visibility && visibility != Visibility.Public => null,

        TypeAliasDeclarationSyntax t => Block("1", t.Name!, RenderTypeAlias(t)),

        ShapeDeclarationSyntax s => Block("2", s.Name!, RenderFielded("shape", s.Name!, s.TypeParams, s.Fields)),

        EntityDeclarationSyntax e => Block("3", e.Name!, RenderFielded("entity", e.Name!, e.TypeParams, e.Fields)),

        UnionDeclarationSyntax u => Block("4", u.Name!, RenderVariants(
            "union", u.Name!, u.TypeParams, u.Variants)),

        ErrorDeclarationSyntax er => Block("5", er.Name!, RenderVariants(
            "error", er.Name!, Array.Empty<string>(), er.Variants)),

        TraitDeclarationSyntax tr => Block("6", tr.Name!, RenderFielded(
            "trait", tr.Name!, Array.Empty<string>(), tr.Fields)),

        TagDeclarationSyntax tag => Block("7", tag.Name!,
            $"tag {tag.Name}" + (tag.Propagates ? " propagates" : "") + (tag.Redacts ? " redacts" : "")),

        FunctionDeclarationSyntax fn => Block("8", fn.Name!, RenderFunction(fn)),

        ProjectionDeclarationSyntax p => Block("9", p.Name!, $"projection {p.Name}: {p.EventUnion!.Format()}"),

        _ => null,
    };

    private static (string, string) Block(string kind, string name, string text) =>
        ($"{kind}:{name}", text);

    // A type alias's rejection kinds are part of its surface: the kinds its
    // `check ... rejects X(...)` clauses name. Rendered as a sorted set — the kinds
    // are a set, their order is not contract.
    private static string RenderTypeAlias(TypeAliasDeclarationSyntax t)
    {
        var sig = $"type {t.Name}: {t.BaseType!.Format()}";

        var rejections = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var c in t.Checks)
        {
            if (ExtractRejectionKind(c.RejectsExpr) is { } kind)
                rejections.Add(kind);
        }

        return rejections.Count > 0
            ? $"{sig} rejects {string.Join(", ", rejections)}"
            : sig;
    }

    // Mirrors ContractValidator.ExtractVariantName: resolve the rejection kind
    // name from a `rejects` expression regardless of how it's written.
    private static string? ExtractRejectionKind(SyntaxView? node) => node switch
    {
        QualifiedNameExpressionSyntax q => q.Parts[^1],
        NameExpressionSyntax id => id.Name,
        CallExpressionSyntax call => ExtractRejectionKind(call.Target),
        ConstructExpressionSyntax construct => construct.Type?.Name,
        _ => null,
    };

    private static string RenderFielded(
        string keyword, string name, IReadOnlyList<string> typeParams, IReadOnlyList<FieldDeclarationSyntax> fields)
    {
        var sb = new StringBuilder();
        sb.Append(keyword).Append(' ').Append(name).Append(RenderTypeParams(typeParams));
        foreach (var f in fields)
            sb.Append('\n').Append("  ").Append(f.Name).Append(": ").Append(f.Type!.Format());
        return sb.ToString();
    }

    private static string RenderVariants(
        string keyword, string name, IReadOnlyList<string> typeParams, IReadOnlyList<UnionVariantSyntax> variants)
    {
        var sb = new StringBuilder();
        sb.Append(keyword).Append(' ').Append(name).Append(RenderTypeParams(typeParams));
        foreach (var v in variants)
        {
            sb.Append('\n').Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
            {
                var fields = string.Join(", ", v.Fields.Select(f => $"{f.Name}: {f.Type!.Format()}"));
                sb.Append('(').Append(fields).Append(')');
            }
        }
        return sb.ToString();
    }

    private static string RenderFunction(FunctionDeclarationSyntax fn)
    {
        var prefix = fn.FunctionKind switch
        {
            FunctionKind.Pure => "pure",
            FunctionKind.Contextual => "contextual",
            FunctionKind.Extern => fn.Visibility == Visibility.Public ? "public extern" : "extern",
            _ => fn.FunctionKind.ToString().ToLowerInvariant(),
        };
        var ps = string.Join(", ", fn.Params.Select(p => $"{p.Name}: {p.Type!.Format()}"));
        var sig = $"{prefix} {fn.Name}({ps}): {fn.ReturnType!.Format()}";
        return fn.Rejects is { } r ? $"{sig} rejects {r.Format()}" : sig;
    }

    private static string RenderTypeParams(IReadOnlyList<string> typeParams) =>
        typeParams.Count > 0 ? $"<{string.Join(", ", typeParams)}>" : "";
}
