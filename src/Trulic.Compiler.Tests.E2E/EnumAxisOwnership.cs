using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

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

/// <summary>What this reading does about one member of <c>Enum</c> or <c>Type</c>.</summary>
/// <remarks>
/// <c>ReadsTheMemberSet</c> and the reason are separate fields because they are
/// separate facts: carrying the category inside the sentence would let a
/// rewording reclassify the entry.
/// </remarks>
internal sealed record EnumMemberDisposition(bool ReadsTheMemberSet, string Reason);

/// <summary>Where the enum a site reads is declared, or why the reading cannot say.</summary>
internal enum AxisOwnership
{
    /// <summary>The enum is one this assembly declares, so the site needs an answer.</summary>
    DeclaredHere,

    /// <summary>The enum belongs to another assembly, which is the owner.</summary>
    Outside,

    /// <summary>
    /// The type is chosen while the program runs, so no enum is named in the
    /// code and there is no single axis to answer for. Stated rather than
    /// refused; <see cref="EnumAxisSurface"/>'s remarks say what that costs.
    /// </summary>
    RuntimeChosen,

    /// <summary>The reading could not classify the call, and says why.</summary>
    Refused,
}

/// <summary>One call that reads an enum's member set, and which enum it reads.</summary>
/// <param name="NamedAtTheSite">
/// Whether the call itself names the enum — its own generic token, or a
/// <c>typeof</c> written at it — rather than the enum merely being one the
/// method loads a token for somewhere.
/// </param>
/// <remarks>
/// <b>Asking for an answer and retiring one are conservative in opposite
/// directions, and one population cannot serve both.</b> That is why this flag
/// exists, and it is the reason not to merge the two readings back together.
/// <para>
/// Asking may over-approximate: an enum a method names is one somebody should
/// answer for even where this site is not what reads it, and an answer asked for
/// twice is a loud failure a person resolves. Retiring may not: an attribute is
/// removed when nothing reads its axis, so a token loaded for an unrelated
/// reason would hold a dead answer open with nothing to say so. The demand
/// therefore reads every site and the retirement reads only the sites that name
/// their own axis.
/// </para>
/// <para>
/// A record naming no axis names none AT the site either, so the flag is false
/// there by construction rather than by what a caller passes. Every consumer
/// happens to test the ownership first, which would make any value inert today —
/// and a fact that is right by accident of its readers is the shape these gates
/// exist to refuse.
/// </para>
/// </remarks>
internal sealed record EnumAxisSite(
    string Where, string Member, string Call, AxisOwnership Ownership, string? Axis, string? Refusal,
    bool NamedAtTheSite)
{
    /// <summary>
    /// Whether the call itself names the enum, which is never true where it
    /// names none.
    /// </summary>
    public bool NamedAtTheSite { get; } = Axis is not null && NamedAtTheSite;
}

/// <summary>
/// Every place this project asks an enum for its member set, and which enum
/// each one asks.
/// </summary>
/// <remarks>
/// <b>The population is the assembly's own IL.</b> Every method body every type
/// declares is walked, and every <c>call</c> and <c>callvirt</c> whose resolved
/// target is a static member of <c>System.Enum</c> or a member of
/// <c>System.Type</c> naming an enum is a site. That is the artifact the tests
/// run against, so the population is not something a reading assembles: there is
/// no file set to go short, no preprocessor symbol to be missing, no source to
/// fail to bind, and a call the compiler emitted is in it whether or not
/// anything reconstructing the compilation would have seen the text.
/// <para>
/// <b>Why not the sources.</b> A reading assembled from them has to decide which
/// files, which preprocessor symbols and which declarations are the compiler's
/// own, and the only evidence available for those decisions is that the residual
/// over THIS assembly comes out empty — which is the population the gate
/// governs, so the comparison has one tree on both sides. Such a boundary is
/// right for today's tree, unfalsifiable by it, and wrong for the first shape
/// the tree does not contain. The IL has no such boundary to draw. See
/// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> § "Cannot generate the
/// input", whose answer where the input space has an owner is a mechanism that
/// refuses what it has not proven it reads — over the SET OF THINGS READ and not
/// only the values they carry.
/// </para>
/// <para>
/// <b>Two questions, two tables, both refusing by name and both closed against
/// the BCL.</b> Which members of <c>System.Enum</c> hand back a member set
/// (<see cref="RecognizedEnumMembers"/>), and which members of
/// <c>System.Type</c> do (<see cref="RecognizedTypeMembers"/>). Each has its
/// MEMBERSHIP crossed against the type the BCL declares, both ways, and its
/// DISPOSITIONS crossed against what each member returns — so a spelling .NET
/// adds fails here rather than passing through, and an entry that misdescribes
/// what a member does fails too.
/// </para>
/// <para>
/// <b>What the reading cannot see, stated where the boundary is.</b> An enum
/// whose type is computed while the program runs is
/// <see cref="AxisOwnership.RuntimeChosen"/>: no enum is named in the code and
/// there is no single axis to answer for. Every such site in this project today
/// sweeps a derived population, which is the opposite of an axis somebody wrote
/// down. A single axis laundered through a runtime lookup would be credited by
/// this reading, and nothing here closes that: it is the residue, and it is
/// named rather than left for a reader to find.
/// </para>
/// </remarks>
internal static class EnumAxisSurface
{
    /// <summary>
    /// What this reading does about each static member of <c>System.Enum</c>. A
    /// member absent from this table refuses the site by name.
    /// </summary>
    /// <remarks>
    /// Static members only. An INSTANCE member of <c>Enum</c> is reached through
    /// one value and answers about that value —
    /// <c>EveryInstanceMemberOfEnum_ReadsOneValue</c> holds that rather than
    /// leaving it as a sentence, so a future instance member that hands back a
    /// set fails instead of being outside the reading.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, EnumMemberDisposition> RecognizedEnumMembers =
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
        };

    /// <summary>
    /// What this reading does about each member of <c>System.Type</c> whose name
    /// names an enum. That naming is the BCL's own marker for the members that
    /// concern one, and it bounds the reading: a member of <c>Type</c> without
    /// it reads fields or names and is not an enum route.
    /// </summary>
    /// <remarks>
    /// Accessors included. A property is called through its getter, so a reading
    /// of IL meets <c>get_IsEnum</c> and not <c>IsEnum</c> — and excusing the
    /// special-name members instead would be an exclusion accepted because
    /// nothing in this tree needs it. Answering the getter costs one row and
    /// leaves the population with no exclusion at all.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, EnumMemberDisposition> RecognizedTypeMembers =
        new Dictionary<string, EnumMemberDisposition>(StringComparer.Ordinal)
        {
            ["GetEnumNames"] = Reads("hands back every member's name of the enum the receiver is"),
            ["GetEnumValues"] = Reads("the same set, as values"),
            ["GetEnumValuesAsUnderlyingType"] = Reads("the same set, as the underlying numeric type"),
            ["GetEnumName"] = Ignores("names one member the caller already holds"),
            ["GetEnumUnderlyingType"] = Ignores("names the numeric type, and no member"),
            ["IsEnumDefined"] = Ignores("asks about one candidate, and the answer is a Boolean"),
            ["get_IsEnum"] = Ignores("asks whether the receiver is an enum, and the answer is a Boolean"),
        };

    /// <summary>The token by which <c>System.Type</c> marks a member as concerning an enum.</summary>
    public const string EnumMarker = "Enum";

    private static EnumMemberDisposition Reads(string reason) => new(true, reason);

    private static EnumMemberDisposition Ignores(string reason) => new(false, reason);

    private static IReadOnlyList<EnumAxisSite>? _sites;
    private static CSharpCompilation? _referenceClosure;

    /// <summary>Every enum this assembly declares, by simple name.</summary>
    public static ILookup<string, Type> DeclaredEnums() =>
        typeof(EnumAxisSurface).Assembly.GetTypes()
            .Where(type => type.IsEnum)
            .ToLookup(type => type.Name, StringComparer.Ordinal);

    /// <summary>Every call in this project that reads an enum's member set.</summary>
    public static IReadOnlyList<EnumAxisSite> Sites() =>
        _sites ??= SitesIn(typeof(EnumAxisSurface).Assembly, Locations.ForRunningAssembly());

    /// <summary>
    /// One pass over sources given as text, so the reading is testable.
    /// </summary>
    /// <remarks>
    /// The same arrangement <c>DraftProofJob.Of</c> keeps over workflows: what
    /// the reading answers about a shape is a claim about the reading, and it
    /// stays a one-shot plant until the reading can be asked about a shape this
    /// project does not contain. The sources are compiled and LOADED, so what is
    /// read is IL exactly as it is for the running assembly — a snippet whose
    /// answer differs would mean the seam is not the reading.
    /// </remarks>
    public static IReadOnlyList<EnumAxisSite> Of(params (string File, string Source)[] sources) =>
        Reading(sources).Sites;

    /// <summary>
    /// The same pass, with the assembly it read handed back beside the sites.
    /// </summary>
    /// <remarks>
    /// <b>What lets a fixture come from outside the tree the gate judges.</b>
    /// The walk below claims to reach every body the compiler produced, and that
    /// claim cannot be held by anything in this repository: every axis here is
    /// read from an ordinary top-level body, so narrowing the walk to skip
    /// compiler-generated types, or nested ones, leaves every assertion green.
    /// A snippet declaring one axis per body KIND is a population this project
    /// does not contain, and handing back the assembly lets the expected side be
    /// read from it rather than written down —
    /// <c>EnumAxisOwnershipTests.TheWalk_ReachesEveryBodyKindAnAxisCanBeReadFrom</c>
    /// is where the two meet.
    /// </remarks>
    public static (Assembly Assembly, IReadOnlyList<EnumAxisSite> Sites) Reading(
        params (string File, string Source)[] sources)
    {
        var compilation = CSharpCompilation.Create(
            "Trulic.Compiler.Tests.E2E.Snippet." + Guid.NewGuid().ToString("N"),
            sources.Select(source => CSharpSyntaxTree.ParseText(source.Source, path: source.File)),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);

        if (!emitted.Success)
        {
            throw new InvalidOperationException(
                "The snippet did not compile, so there is no IL to read:\n  "
                + string.Join("\n  ", emitted.Diagnostics
                    .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                    .Select(diagnostic => diagnostic.ToString())));
        }

        var loaded = Assembly.Load(image.ToArray());

        return (loaded, SitesIn(loaded, Locations.None));
    }

    /// <summary>Every site in every body the assembly carries.</summary>
    /// <remarks>
    /// <c>GetTypes()</c> hands back nested and compiler-generated types FLAT, so
    /// a display class, a state machine and an ordinary nested type are each
    /// reached without descending into anything. That is wider than a recursive
    /// walk of declared types, which reaches a nested type only through the one
    /// that declares it.
    /// <para>
    /// <b>What the walk cannot read, it refuses.</b> A type that fails to load
    /// and a call token that fails to resolve are the same failure at two
    /// levels, and both throw rather than shortening the population — one
    /// unreadable call is one the tables never answer for, and passing over it
    /// would be a boundary accepted because it happens to be empty here.
    /// </para>
    /// <para>
    /// <b>Nothing re-takes that, and no fixture could.</b> An unresolvable token
    /// is not a shape a compiler emits, so neither this assembly nor a snippet
    /// <see cref="Of"/> compiles and loads can produce one — a fixture would have
    /// to hand-write metadata. What makes the refusal safe to leave unheld is
    /// its direction: it can only fail, never credit, so getting it wrong costs
    /// a loud failure where passing over costs a silent population.
    /// </para>
    /// </remarks>
    private static List<EnumAxisSite> SitesIn(Assembly assembly, Locations locations)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        var sites = new List<EnumAxisSite>();

        foreach (var type in assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(Declared)
                .Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            {
                sites.AddRange(SitesIn(method, locations));
            }
        }

        return sites;
    }

    private static IEnumerable<EnumAxisSite> SitesIn(MethodBase method, Locations locations)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }

        if (il.Length == 0) yield break;

        var instructions = IlProbe.Instructions(il).ToList();

        for (var index = 0; index < instructions.Count; index++)
        {
            var instruction = instructions[index];

            if (instruction.Op != OpCodes.Call && instruction.Op != OpCodes.Callvirt) continue;

            var target = Resolve(method, instruction.Token)
                ?? throw new InvalidOperationException(
                    "The call at IL offset " + instruction.Offset + " of "
                    + (method.DeclaringType?.FullName ?? "?") + "." + method.Name
                    + " names a method this reading cannot resolve, so whether it reads an "
                    + "enum's member set is unknown.");

            var table = TableFor(target);
            if (table is null) continue;

            var where = locations.Describe(method, instruction.Offset);

            if (!table.TryGetValue(target.Name, out var disposition))
            {
                yield return new EnumAxisSite(
                    where, target.Name, Called(target), AxisOwnership.Refused, null,
                    "`" + target.DeclaringType!.Name + "." + target.Name
                        + "` is absent from the table that answers that type's members",
                    NamedAtTheSite: false);
                continue;
            }

            if (!disposition.ReadsTheMemberSet) continue;

            foreach (var site in Classify(where, target, method, instructions, index)) yield return site;
        }
    }

    /// <summary>
    /// Which enum a member-set call reads, and where that enum is declared.
    /// </summary>
    /// <remarks>
    /// <b>Two ways an enum is named AT THE SITE, and both are read off the call
    /// itself.</b> A generic instantiation carries the type in the call's own
    /// token. A <c>typeof(X)</c> written at the call is <c>ldtoken X</c> followed
    /// immediately by <c>Type.GetTypeFromHandle</c> — the two instructions
    /// directly before it, with no search and so no way to walk out of the block
    /// the call is in.
    /// <para>
    /// <b>Anything else is <see cref="AxisOwnership.RuntimeChosen"/>, and the
    /// enums the method NAMES are asked for beside it rather than instead of
    /// it.</b> Tracing the value would need the producer of a stack slot, and
    /// that is not the preceding instruction wherever control joins —
    /// <c>x ?? throw</c> is one join and it is already in this tree. So the site
    /// reports what it can prove, which is nothing, and every enum the method
    /// loads a token for is reported as read as well. That only ever ASKS for
    /// answers: a token belonging to some other site raises an answer somebody
    /// must write, and the site it did not belong to still says its own type was
    /// chosen while the program ran.
    /// </para>
    /// <para>
    /// Answering the site WITH such a token would replace the residue with a
    /// guess: two sites in one method would both take the one token, so the axis
    /// the second reads would be named nowhere and would never reach the residue
    /// it belongs to. A wrong positive there is silent, where an answer asked for
    /// twice is a loud failure a person resolves.
    /// </para>
    /// </remarks>
    private static IEnumerable<EnumAxisSite> Classify(
        string where, MethodBase target, MethodBase method,
        List<IlProbe.Instruction> instructions, int index)
    {
        if (target is MethodInfo { IsGenericMethod: true } generic)
        {
            yield return About(where, target, method, generic.GetGenericArguments().Single(), true);
            yield break;
        }

        if (TypeOfAtTheSite(method, instructions, index) is { } named)
        {
            yield return About(where, target, method, named, true);
            yield break;
        }

        yield return new EnumAxisSite(
            where, target.Name, Called(target), AxisOwnership.RuntimeChosen, null, null,
            NamedAtTheSite: false);

        foreach (var loaded in IlProbe.LoadedTypeTokens(method)
            .Where(type => type.IsEnum)
            .OrderBy(type => type.Name, StringComparer.Ordinal))
        {
            yield return About(where, target, method, loaded, false);
        }
    }

    /// <summary>
    /// One answer about one enum: where it is declared, or why it is no answer.
    /// </summary>
    private static EnumAxisSite About(
        string where, MethodBase target, MethodBase method, Type named, bool atTheSite)
    {
        // A generic method's own parameter reaches here when a helper reads the
        // member set of whatever its callers instantiate it with. No enum is
        // named at that site, and the axis is the caller's — the same residue a
        // `Type` from a scan leaves.
        if (named.IsGenericParameter)
        {
            return new EnumAxisSite(
                where, target.Name, Called(target), AxisOwnership.RuntimeChosen, null, null,
                NamedAtTheSite: false);
        }

        if (!named.IsEnum)
        {
            return new EnumAxisSite(
                where, target.Name, Called(target), AxisOwnership.Refused, null,
                "the type it reads is `" + named.FullName + "`, which is not an enum",
                NamedAtTheSite: false);
        }

        return new EnumAxisSite(
            where, target.Name, Called(target),
            named.Assembly == method.DeclaringType?.Assembly
                ? AxisOwnership.DeclaredHere
                : AxisOwnership.Outside,
            named.Name, null, atTheSite);
    }

    /// <summary>
    /// The type a <c>typeof</c> written at the call names, or nothing.
    /// </summary>
    /// <remarks>
    /// Strictly the two instructions before the call, adjacent, with nothing
    /// skipped. That is what <c>typeof(X).GetEnumNames()</c> and
    /// <c>Enum.GetNames(typeof(X))</c> lower to; requiring adjacency means this
    /// never searches backwards, so it cannot leave the call's own block and has
    /// no join to be wrong about.
    /// </remarks>
    private static Type? TypeOfAtTheSite(
        MethodBase method, List<IlProbe.Instruction> instructions, int index)
    {
        if (index < 2) return null;

        var handle = instructions[index - 1];
        var token = instructions[index - 2];

        if (handle.Op != OpCodes.Call || token.Op != OpCodes.Ldtoken) return null;

        return Resolve(method, handle.Token) is { } resolved
            && resolved.DeclaringType == typeof(Type)
            && resolved.Name == "GetTypeFromHandle"
                ? ResolveType(method, token.Token)
                : null;
    }

    private static MethodBase? Resolve(MethodBase method, int token)
    {
        try
        {
            return method.Module.ResolveMethod(token, GenericTypeArguments(method), GenericMethodArguments(method));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Type? ResolveType(MethodBase method, int token)
    {
        try
        {
            return method.Module.ResolveType(token, GenericTypeArguments(method), GenericMethodArguments(method));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Type[]? GenericTypeArguments(MethodBase method) =>
        method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;

    private static Type[]? GenericMethodArguments(MethodBase method) =>
        method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;

    private static string Called(MethodBase target) =>
        target.DeclaringType!.Name + "." + target.Name;

    private static IReadOnlyDictionary<string, EnumMemberDisposition>? TableFor(MethodBase target)
    {
        var owner = target.DeclaringType;

        if (owner == typeof(Enum)) return target.IsStatic ? RecognizedEnumMembers : null;

        return owner == typeof(Type) && target.Name.Contains(EnumMarker, StringComparison.Ordinal)
            ? RecognizedTypeMembers
            : null;
    }

    /// <summary>Every assembly beside the running tests, as a reference.</summary>
    private static List<MetadataReference> References() =>
        Directory
            .EnumerateFiles(AppContext.BaseDirectory, "*.dll")
            .Concat(Directory.EnumerateFiles(
                Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll"))
            .Select(TryReference)
            .OfType<MetadataReference>()
            .ToList();

    /// <summary>
    /// A reference to one file beside the running tests, or nothing when the
    /// file carries no managed metadata.
    /// </summary>
    /// <remarks>
    /// The output directory holds native libraries beside the managed ones —
    /// the solver's <c>libz3</c> is there — and a native image is not a
    /// reference this compilation could ever have used.
    /// </remarks>
    private static MetadataReference? TryReference(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
        catch (FileLoadException)
        {
            return null;
        }

        return MetadataReference.CreateFromFile(path);
    }

    /// <summary>
    /// Every enum the compiler could see when it built this project, with the
    /// members each declares.
    /// </summary>
    /// <remarks>
    /// <b>The files, not the emitted reference list.</b> The built assembly's
    /// <c>AssemblyRef</c> set records the references the emitted code actually
    /// USED, so a reference the project compiled against and did not touch is
    /// absent from it and an axis could mirror an enum there unseen; it also
    /// carries only forwarders, which have to be chased by hand.
    /// <para>
    /// This asks each referenced FILE for the types it DECLARES, and the
    /// implementation assemblies are referenced in their own right: nothing is
    /// reached here by resolving a forward, and
    /// <c>System.Private.CoreLib</c> declaring <c>System.DateTimeKind</c> is why
    /// the pin in <c>NoStatedUnownedAxis_MirrorsAnEnumOutsideThisAssembly</c>
    /// separates this population from that one.
    /// </para>
    /// <para>
    /// <b>The bound, which is the runtime's closure and not the compiler's.</b>
    /// The files are the ones beside the running tests plus the runtime's own
    /// directory. A reference the project compiles against and does not ship — a
    /// <c>Private=false</c> reference, or a package whose runtime assets are
    /// excluded — is not among them, so an axis could mirror an enum there and
    /// the rule would report no owner. This project has no such reference today,
    /// and closing it would mean running MSBuild from a test to ask for the
    /// project's reference list.
    /// </para>
    /// <para>
    /// This assembly's own output is skipped. It is referenced like any other
    /// file beside the tests, and an enum this assembly declares is not an
    /// owner outside it.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<(string Name, IReadOnlySet<string> Members)> ReferencedEnums()
    {
        var compilation = _referenceClosure ??= CSharpCompilation.Create(
            "Trulic.Compiler.Tests.E2E", references: References());

        var enums = new List<(string, IReadOnlySet<string>)>();

        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly) continue;

            // The project's own previously-built output sits beside the tests
            // and is referenced with everything else, so without this every
            // stated-unowned axis mirrors ITSELF and the rule reports six
            // owners that are the axes it is judging.
            if (string.Equals(assembly.Name, compilation.AssemblyName, StringComparison.Ordinal)) continue;

            foreach (var type in EnumsUnder(assembly.GlobalNamespace))
            {
                enums.Add((
                    type.ToDisplayString(),
                    type.GetMembers().OfType<IFieldSymbol>()
                        .Where(field => field.HasConstantValue)
                        .Select(field => field.Name)
                        .ToHashSet(StringComparer.Ordinal)));
            }
        }

        return enums;
    }

    private static IEnumerable<INamedTypeSymbol> EnumsUnder(INamespaceOrTypeSymbol scope)
    {
        foreach (var member in scope.GetMembers())
        {
            if (member is INamespaceSymbol space)
            {
                foreach (var found in EnumsUnder(space)) yield return found;
            }
            else if (member is INamedTypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Enum) yield return type;

                foreach (var found in EnumsUnder(type)) yield return found;
            }
        }
    }
}

/// <summary>
/// Where in the source a method's IL offset came from, read out of the portable
/// PDB the build emitted beside the assembly.
/// </summary>
/// <remarks>
/// <b>Decoration, and nothing decides on it.</b> The population, the members and
/// the types are all read out of IL; this only turns a site into something a
/// reader can open. A missing or unreadable PDB therefore falls back to naming
/// the method rather than refusing — refusing would make the gate depend on a
/// file that carries no part of its claim. That is not a promise:
/// <see cref="EnumAxisSurface.Of"/> runs the whole classification under
/// <see cref="None"/>, so every assertion over it answers with no positions at
/// all. The stronger evidence is a negative rather than a fixture —
/// <c>Where</c> is read in message construction and nowhere else, which is
/// settled by inspecting every consumer and is therefore total where a fixture
/// would be partial.
/// </remarks>
internal sealed class Locations
{
    private readonly MetadataReader? _reader;
    private readonly IDisposable[] _held;

    private Locations(MetadataReader? reader, params IDisposable[] held)
    {
        _reader = reader;
        _held = held;
    }

    /// <summary>No source positions, so every site is named by its method.</summary>
    public static Locations None { get; } = new(null);

    /// <summary>The positions the running assembly's own PDB records.</summary>
    public static Locations ForRunningAssembly()
    {
        var assembly = typeof(Locations).Assembly;
        var pdb = Path.ChangeExtension(assembly.Location, ".pdb");

        if (!File.Exists(pdb)) return None;

        try
        {
            var stream = File.OpenRead(pdb);
            var provider = MetadataReaderProvider.FromPortablePdbStream(stream);

            return new Locations(provider.GetMetadataReader(), provider, stream);
        }
        catch (BadImageFormatException)
        {
            return None;
        }
    }

    /// <summary>The file and line a site sits on, or the method that holds it.</summary>
    public string Describe(MethodBase method, int offset)
    {
        var name = (method.DeclaringType?.Name ?? "?") + "." + method.Name;

        if (_reader is null || _held.Length == 0) return name;

        try
        {
            var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken).ToDebugInformationHandle();
            var information = _reader.GetMethodDebugInformation(handle);

            if (information.Document.IsNil) return name;

            var file = _reader.GetString(_reader.GetDocument(information.Document).Name);
            var relative = Path.GetRelativePath(GoldenFile.RepoRoot(), file).Replace('\\', '/');

            var line = information.GetSequencePoints()
                .Where(point => !point.IsHidden && point.Offset <= offset)
                .Select(point => (int?)point.StartLine)
                .LastOrDefault();

            return line is null ? name : $"{relative}:{line} ({name})";
        }
        catch (BadImageFormatException)
        {
            return name;
        }
        catch (ArgumentException)
        {
            return name;
        }
    }
}
