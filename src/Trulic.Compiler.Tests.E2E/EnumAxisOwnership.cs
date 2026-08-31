using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Marks an enum this assembly declares whose members nothing outside this
/// assembly owns. The values are a reading of the evidence, and the reason says
/// so.
/// </summary>
/// <remarks>
/// <c>Enum.GetValues&lt;T&gt;()</c> over such a type is reflection that derives
/// nothing: both sides of the comparison come from the same author. The
/// attribute does not make the axis owned. It makes the absence of an owner a
/// written claim a reader meets at the declaration, and it makes the NEXT such
/// enum fail until somebody writes one — which is the whole of what a gate can
/// do here. See AGENTS.md § Testing guidelines, "Derive one side of a
/// comparison, not both".
/// </remarks>
[AttributeUsage(AttributeTargets.Enum)]
internal sealed class AxisWithNoOwnerAttribute(string reason) : Attribute
{
    /// <summary>Why nothing outside this assembly answers this question.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Marks an enum this assembly declares whose members are hand-written AND
/// crossed against an owner outside it by the named test.
/// </summary>
/// <remarks>
/// The fixture vocabulary stays an enum, because each member carries program
/// text no owner can supply; what the owner supplies is the MEMBERSHIP, and the
/// named test is where the two meet. <c>OperandTypeGrid.Positions</c> is the
/// same arrangement over a different owner.
/// </remarks>
[AttributeUsage(AttributeTargets.Enum)]
internal sealed class AxisClosedAgainstAttribute(string owner, string test) : Attribute
{
    /// <summary>The owner outside this assembly that answers the membership question.</summary>
    public string Owner { get; } = owner;

    /// <summary>The test method that crosses this enum against that owner.</summary>
    public string Test { get; } = test;
}

/// <summary>What this reading does about one <c>Enum</c> member.</summary>
/// <remarks>
/// <c>ReadsTheMemberSet</c> and the reason are separate fields because they are
/// separate facts: carrying the category inside the sentence would let a
/// rewording reclassify the entry.
/// </remarks>
internal sealed record EnumMemberDisposition(bool ReadsTheMemberSet, string Reason);

/// <summary>
/// One call of an <c>Enum</c> member in this project's compiled source.
/// </summary>
/// <param name="Axis">
/// The enum whose member set the call reads, or <see langword="null"/> when the
/// reading refused the argument shape. <paramref name="Refusal"/> then says why.
/// </param>
internal sealed record EnumAxisSite(
    string File, int Line, string Member, string Argument, string? Axis, string? Refusal);

/// <summary>
/// Every place this project asks an enum for its member set, and which enum
/// each one asks.
/// </summary>
/// <remarks>
/// <b>The population is the project's compiled source, not a list of files.</b>
/// The file set comes from <see cref="CitationIntegrityTests.CompiledFiles"/> —
/// the same derivation the citation gates read, honouring both exclusion routes
/// — narrowed to this project's directory. A file added to the project is in
/// the population on the day it is added.
/// <para>
/// <b>Every call whose receiver is <c>Enum</c> is read, and the member decides
/// what happens next.</b> Selecting <c>GetValues</c> and <c>GetNames</c> by name
/// would be a denylist of the two spellings somebody thought of, and
/// <c>GetValuesAsUnderlyingType</c> reads the same set under a third. So the
/// member is answered against a disposition table and anything absent refuses
/// by name, which is the arrangement <c>WorkflowCrashDumps.RecognizedKeys</c>
/// holds over workflow keys.
/// </para>
/// <para>
/// <b>What the reading cannot see.</b> An enum reached through a
/// <c>Type</c> this reading cannot trace to a <c>typeof</c> is REFUSED rather
/// than skipped, and so is a bare name two assemblies could both declare. Both
/// refusals are values of <see cref="EnumAxisSite.Refusal"/> and both fail the
/// gate, because a site the reading cannot classify is a site whose axis nobody
/// has answered for.
/// </para>
/// </remarks>
internal static class EnumAxisSurface
{
    /// <summary>
    /// What this reading does about each member of <c>Enum</c>. A member absent
    /// from this table refuses the site by name.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, EnumMemberDisposition> RecognizedMembers =
        new Dictionary<string, EnumMemberDisposition>(StringComparer.Ordinal)
        {
            ["GetValues"] = Reads("hands back every member, so the call IS the axis"),
            ["GetNames"] = Reads("hands back every member's name, which is the same set spelled differently"),
            ["GetValuesAsUnderlyingType"] = Reads("the same set, as the underlying numeric type"),
            ["Parse"] = Ignores("turns one text into one member; it never sees the set"),
            ["TryParse"] = Ignores("the same, reporting failure instead of throwing"),
            ["GetName"] = Ignores("names one member the caller already holds"),
            ["IsDefined"] = Ignores("asks about one candidate, and the answer is a Boolean"),
            ["Format"] = Ignores("renders one value"),
            ["TryFormat"] = Ignores("renders one value into a caller's buffer"),
            ["ToObject"] = Ignores("boxes one underlying value as its enum type"),
            ["GetUnderlyingType"] = Ignores("names the numeric type, and no member"),
            ["HasFlag"] = Ignores("tests one value against one mask"),
        };

    private static EnumMemberDisposition Reads(string reason) => new(true, reason);

    private static EnumMemberDisposition Ignores(string reason) => new(false, reason);

    /// <summary>
    /// The namespace prefix of the assembly this gate reads. A type argument
    /// spelled with a different qualifier names something this assembly does not
    /// declare, and the qualifier settles it without a name lookup.
    /// </summary>
    public const string OwnNamespace = "Trulic.Compiler.Tests.E2E";

    /// <summary>The <c>.cs</c> files this project compiles.</summary>
    public static IReadOnlyList<string> ProjectFiles()
    {
        var root = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E") + Path.DirectorySeparatorChar;

        return CitationIntegrityTests.CompiledFiles()
            .Where(path => path.StartsWith(root, StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Every enum this assembly declares, by simple name.</summary>
    public static ILookup<string, Type> DeclaredEnums() =>
        typeof(EnumAxisSurface).Assembly.GetTypes()
            .Where(type => type.IsEnum)
            .ToLookup(type => type.Name, StringComparer.Ordinal);

    /// <summary>Every call of an <c>Enum</c> member this project's source makes.</summary>
    public static IReadOnlyList<EnumAxisSite> Sites()
    {
        var sites = new List<EnumAxisSite>();

        foreach (var path in ProjectFiles())
        {
            var text = File.ReadAllText(path);
            var tree = CSharpSyntaxTree.ParseText(text);
            var relative = Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/');

            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax access) continue;
                if (access.Expression.ToString() is not ("Enum" or "System.Enum")) continue;

                var line = tree.GetLineSpan(call.Span).StartLinePosition.Line + 1;
                var member = access.Name.Identifier.ValueText;
                var argument = Squash(call.ToString());

                if (!RecognizedMembers.TryGetValue(member, out var disposition))
                {
                    sites.Add(new EnumAxisSite(relative, line, member, argument, null,
                        "`Enum." + member + "` is absent from EnumAxisSurface.RecognizedMembers"));
                    continue;
                }

                if (!disposition.ReadsTheMemberSet) continue;

                var (axis, refusal) = AxisOf(access.Name, call);
                sites.Add(new EnumAxisSite(relative, line, member, argument, axis, refusal));
            }
        }

        return sites;
    }

    /// <summary>
    /// Which enum a member-set call reads. Three argument shapes are read and
    /// everything else refuses.
    /// </summary>
    /// <remarks>
    /// A QUALIFIED type argument is settled by its qualifier, because a name
    /// spelled with another namespace is not this assembly's whatever else
    /// declares it. A BARE name is resolved against this assembly's own enums,
    /// and a name two assemblies could both spell is refused rather than
    /// guessed — <c>Outcome</c> and <c>Verdict</c> are each declared twice in
    /// this repository today, so the ambiguity is measured rather than
    /// hypothetical. A <c>Type</c> VALUE is traced to the single <c>typeof</c>
    /// its local is built from, which is the compile-time fact naming the
    /// assembly the type is looked up in.
    /// </remarks>
    private static (string? Axis, string? Refusal) AxisOf(SimpleNameSyntax name, InvocationExpressionSyntax call)
    {
        if (name is GenericNameSyntax generic)
        {
            if (generic.TypeArgumentList.Arguments.Count != 1)
                return (null, "the call passes " + generic.TypeArgumentList.Arguments.Count
                    + " type arguments, and this reading knows the one-argument shape only");

            return FromTypeSyntax(generic.TypeArgumentList.Arguments[0]);
        }

        if (call.ArgumentList.Arguments.Count != 1)
            return (null, "the call passes " + call.ArgumentList.Arguments.Count
                + " arguments and names no type argument, so nothing here says which enum it reads");

        var argument = call.ArgumentList.Arguments[0].Expression;

        if (argument is TypeOfExpressionSyntax typeOf)
            return FromTypeSyntax(typeOf.Type);

        return FromTypeValue(argument, call);
    }

    private static (string? Axis, string? Refusal) FromTypeSyntax(TypeSyntax type)
    {
        var spelled = type.ToString();

        if (spelled.Contains('.', StringComparison.Ordinal))
        {
            return spelled.StartsWith(OwnNamespace + ".", StringComparison.Ordinal)
                ? (spelled[(spelled.LastIndexOf('.') + 1)..], null)
                : (null, null);
        }

        var candidates = DeclaredEnums()[spelled].ToList();

        if (candidates.Count == 0) return (null, null);
        if (candidates.Count > 1)
            return (null, "the bare name `" + spelled + "` matches "
                + candidates.Count + " enums this assembly declares");

        return (spelled, null);
    }

    /// <summary>
    /// The type a <c>Type</c>-valued argument stands for, traced to the one
    /// <c>typeof</c> the local that supplies it is built from.
    /// </summary>
    private static (string? Axis, string? Refusal) FromTypeValue(
        ExpressionSyntax argument, InvocationExpressionSyntax call)
    {
        if (argument is not IdentifierNameSyntax identifier)
            return (null, "the argument `" + Squash(argument.ToString())
                + "` is not a local this reading can trace to a `typeof`");

        var body = call.Ancestors().FirstOrDefault(node =>
            node is MethodDeclarationSyntax or LocalFunctionStatementSyntax or PropertyDeclarationSyntax);

        var initializer = body?.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(declarator => declarator.Identifier.ValueText == identifier.Identifier.ValueText)
            .Select(declarator => declarator.Initializer?.Value)
            .FirstOrDefault(value => value is not null);

        if (initializer is null)
            return (null, "`" + identifier.Identifier.ValueText
                + "` has no initializer in the enclosing member, so nothing here says which type it holds");

        var roots = initializer.DescendantNodesAndSelf().OfType<TypeOfExpressionSyntax>().ToList();

        if (roots.Count != 1)
            return (null, "`" + identifier.Identifier.ValueText + "` is built from "
                + roots.Count + " `typeof` expressions, and this reading follows exactly one");

        var spelled = roots[0].Type.ToString();
        var simple = spelled.Contains('.', StringComparison.Ordinal)
            ? spelled[(spelled.LastIndexOf('.') + 1)..]
            : spelled;

        var declaredHere = typeof(EnumAxisSurface).Assembly.GetTypes()
            .Any(type => string.Equals(type.Name, simple, StringComparison.Ordinal));

        return declaredHere
            ? (null, "`" + identifier.Identifier.ValueText + "` is looked up in the assembly of `"
                + simple + "`, which this assembly declares, so the axis could be its own")
            : (null, null);
    }

    private static string Squash(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
