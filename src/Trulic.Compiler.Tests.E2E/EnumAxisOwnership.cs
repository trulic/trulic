using System.Xml.Linq;
using Microsoft.CodeAnalysis;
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
    /// The type is chosen while the test runs, so no enum is named at compile
    /// time and there is no single axis to answer for. Stated rather than
    /// refused; <see cref="EnumAxisSurface"/>'s remarks say what that costs.
    /// </summary>
    RuntimeChosen,

    /// <summary>The reading could not classify the call, and says why.</summary>
    Refused,
}

/// <summary>One call that reads an enum's member set, and which enum it reads.</summary>
internal sealed record EnumAxisSite(
    string File, int Line, string Member, string Call, AxisOwnership Ownership, string? Axis, string? Refusal);

/// <summary>
/// Every place this project asks an enum for its member set, and which enum
/// each one asks.
/// </summary>
/// <remarks>
/// <b>The population is the project's compiled source, and the reading is
/// SEMANTIC.</b> The file set comes from
/// <see cref="CitationIntegrityTests.CompiledFiles"/> — the same derivation the
/// citation gates read, honouring both exclusion routes — narrowed to this
/// project's directory, then compiled and asked for symbols. An earlier reading
/// matched the receiver's TEXT against two spellings and decided ownership from
/// a namespace prefix; four spellings of one assertion over one enum then
/// reached green and one reddened, and the escaping spellings included the
/// ordinary one, because every axis in this project is a NESTED enum named
/// through its containing type. Enumerating the spellings and answering them
/// is the defect this gate exists to refuse, so the spellings are not the axis:
/// the symbol is.
/// <para>
/// <b>Two routes read a member set, and both are answered against a table
/// closed against the BCL.</b> A static member of <c>System.Enum</c>, and a
/// member of <c>System.Type</c> whose name names an enum. A member absent from
/// its table refuses by name, which is the arrangement
/// <c>WorkflowCrashDumps.RecognizedKeys</c> holds over workflow keys.
/// Resolving the symbol rather than the text means an alias, a
/// <c>global::</c> qualifier, a <c>using static</c> and a nested type's
/// qualifier are all the same call to this reading, because they are the same
/// call.
/// </para>
/// <para>
/// <b>What the reading cannot see, stated where the boundary is.</b> An enum
/// whose type is chosen WHILE THE TEST RUNS is
/// <see cref="AxisOwnership.RuntimeChosen"/>: a static reading cannot follow a
/// <c>Type</c> value that came from a scan, so no enum is named and there is no
/// single axis to answer for. Every such site in this project today sweeps a
/// derived population — <c>NoStatedUnownedAxisMirrors…</c> reads the member
/// names of every enum reflection finds — which is the opposite of an axis
/// somebody wrote down. A single axis laundered through a runtime lookup would
/// be credited by this reading, and nothing here closes that: it is the residue,
/// and it is named rather than left for a reader to find. Members of
/// <c>System.Type</c> that do not name an enum are outside the reading too,
/// which is what <c>EveryTypeMemberNamingAnEnum_IsClassified</c> bounds.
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
    public static readonly IReadOnlyDictionary<string, EnumMemberDisposition> RecognizedTypeMembers =
        new Dictionary<string, EnumMemberDisposition>(StringComparer.Ordinal)
        {
            ["GetEnumNames"] = Reads("hands back every member's name of the enum the receiver is"),
            ["GetEnumValues"] = Reads("the same set, as values"),
            ["GetEnumValuesAsUnderlyingType"] = Reads("the same set, as the underlying numeric type"),
            ["GetEnumName"] = Ignores("names one member the caller already holds"),
            ["GetEnumUnderlyingType"] = Ignores("names the numeric type, and no member"),
            ["IsEnumDefined"] = Ignores("asks about one candidate, and the answer is a Boolean"),
        };

    /// <summary>The token by which <c>System.Type</c> marks a member as concerning an enum.</summary>
    public const string EnumMarker = "Enum";

    private static EnumMemberDisposition Reads(string reason) => new(true, reason);

    private static EnumMemberDisposition Ignores(string reason) => new(false, reason);

    private static IReadOnlyList<string>? _files;
    private static IReadOnlyList<EnumAxisSite>? _sites;
    private static CSharpCompilation? _compilation;

    /// <summary>The <c>.cs</c> files this project compiles.</summary>
    /// <remarks>
    /// Two sources, because a project compiles from two places. The files under
    /// its own directory come from
    /// <see cref="CitationIntegrityTests.CompiledFiles"/>, which honours both
    /// exclusion routes; the files it LINKS IN come from its own
    /// <c>Compile Include</c> items. Containment alone is not the population —
    /// this project links <c>GoldenFile.cs</c> from a sibling, and a reading
    /// bounded by the directory could not see a call in it. That was measured
    /// rather than anticipated: the linked file is where the semantic reading
    /// first failed to bind.
    /// <para>
    /// Cached: several assertions ask for it, and the answer is a
    /// repository-wide walk that cannot change inside one run.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ProjectFiles()
    {
        if (_files is not null) return _files;

        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E");
        var root = directory + Path.DirectorySeparatorChar;

        return _files = CitationIntegrityTests.CompiledFiles()
            .Where(path => path.StartsWith(root, StringComparison.Ordinal))
            .Concat(LinkedFiles(directory))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The <c>.cs</c> files this project pulls in from outside its own
    /// directory, read from its <c>Compile Include</c> items.
    /// </summary>
    /// <remarks>
    /// An item naming a file that is not there throws rather than being
    /// dropped: a link that has stopped resolving is a source the reading would
    /// otherwise lose without saying so.
    /// </remarks>
    private static IEnumerable<string> LinkedFiles(string directory)
    {
        var project = XDocument.Load(Path.Combine(directory, "Trulic.Compiler.Tests.E2E.csproj"));

        foreach (var include in project.Descendants()
            .Where(element => element.Name.LocalName == "Compile")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => value is not null && value.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.GetFullPath(Path.Combine(
                directory, include!.Replace('\\', Path.DirectorySeparatorChar)));

            yield return File.Exists(path)
                ? path
                : throw new InvalidOperationException(
                    "The project links " + include + ", which is not at " + path
                    + ". The reading would lose that source without saying so.");
        }
    }

    /// <summary>Every enum this assembly declares, by simple name.</summary>
    public static ILookup<string, Type> DeclaredEnums() =>
        typeof(EnumAxisSurface).Assembly.GetTypes()
            .Where(type => type.IsEnum)
            .ToLookup(type => type.Name, StringComparer.Ordinal);

    /// <summary>
    /// This project's own sources, compiled so that a call can be asked what it
    /// resolves to rather than what it is spelled as.
    /// </summary>
    /// <remarks>
    /// Every assembly beside the running test assembly is referenced, which is
    /// the same closure the project itself compiled against. The compilation is
    /// never emitted; it exists to bind names.
    /// </remarks>
    public static CSharpCompilation Compilation()
    {
        if (_compilation is not null) return _compilation;

        var references = Directory
            .EnumerateFiles(AppContext.BaseDirectory, "*.dll")
            .Concat(Directory.EnumerateFiles(
                Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll"))
            .Select(TryReference)
            .OfType<MetadataReference>()
            .ToList();

        var options = ParseOptions();

        var trees = ProjectFiles().Concat(GeneratedSources())
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, path))
            .ToList();

        // Named for the project, because that is what the compiler's
        // `InternalsVisibleTo` grants to: a compilation under any other name
        // cannot see the internals these sources use, and the calls beneath an
        // inaccessible name then bind to nothing and leave the population.
        return _compilation = CSharpCompilation.Create(
            "Trulic.Compiler.Tests.E2E",
            trees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>
    /// The sources the SDK generates for this project, and the configuration it
    /// generated them under.
    /// </summary>
    /// <remarks>
    /// Read from the build's own output rather than written down here. The
    /// implicit usings and the assembly attributes are properties of the
    /// project's framework and settings, and a hand-written copy would be a
    /// second side to keep in step — these files are the ones the project
    /// itself compiled. Reference assemblies under <c>ref/</c> are not sources.
    /// Nothing found means the reading would lose every call under an implicit
    /// using, so it throws instead of returning a smaller population.
    /// </remarks>
    private static List<string> GeneratedSources()
    {
        var directory = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "obj");

        var generated = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList()
            : [];

        return generated.Count > 0
            ? generated
            : throw new InvalidOperationException(
                "No generated source under " + directory + ". The reading binds this project's "
                + "sources, and without the implicit usings most of them do not bind, which would "
                + "empty the population rather than fail it.");
    }

    /// <summary>
    /// The preprocessor symbols this project compiles under.
    /// </summary>
    /// <remarks>
    /// <b>Parse options are part of the population, not a formality.</b> The
    /// default defines no symbols, so a declaration behind <c>#if DEBUG</c> is
    /// emitted into the real assembly, its own tests run against it, and the
    /// reading never sees it — a source present, compiled, tested and invisible.
    /// <para>
    /// The configuration is taken from where the build put its own generated
    /// sources, and the symbols follow the SDK's rule for it. That rule is a
    /// stated assumption rather than a derivation, and it is not the last word:
    /// <c>EveryTypeTheAssemblyDeclares_IsInTheReading</c> crosses what the
    /// reading parsed against what the compiler actually produced, so a project
    /// that sets its own <c>DefineConstants</c> fails there by name instead of
    /// quietly reading less.
    /// </para>
    /// </remarks>
    private static CSharpParseOptions ParseOptions()
    {
        var segments = GeneratedSources()[0]
            .Split(Path.DirectorySeparatorChar);
        var index = Array.LastIndexOf(segments, "obj");

        var configuration = index >= 0 && index + 1 < segments.Length
            ? segments[index + 1]
            : throw new InvalidOperationException(
                "No configuration directory under obj/, so the symbols this project compiles "
                + "under cannot be read from where its build put its output.");

        return new CSharpParseOptions(preprocessorSymbols:
            string.Equals(configuration, "Debug", StringComparison.Ordinal)
                ? ["DEBUG", "TRACE"]
                : ["TRACE"]);
    }

    /// <summary>
    /// Every type the reading's own sources declare, by simple name.
    /// </summary>
    /// <remarks>
    /// The reading's side of the crossing against the built assembly. A nested
    /// type is a declaration like any other, so the walk is over every
    /// declaration in the tree rather than the top-level ones.
    /// </remarks>
    /// <summary>
    /// The namespaces the reading's own sources declare, which bounds the
    /// crossing against the built assembly.
    /// </summary>
    /// <remarks>
    /// Derived, not written: a test host injects an entry point into the
    /// assembly and the compiler emits anonymous types, read-only list shims and
    /// its private implementation details, and every one of those sits in NO
    /// namespace. What the project writes is under a namespace its own files
    /// declare, so that set is the boundary and it moves with the sources.
    /// </remarks>
    public static IReadOnlySet<string> NamespacesTheReadingSees() =>
        Compilation().SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes()
                .OfType<BaseNamespaceDeclarationSyntax>())
            .Select(declaration => declaration.Name.ToString())
            .ToHashSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> TypesTheReadingSees() =>
        Compilation().SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes())
            .Select(node => node switch
            {
                BaseTypeDeclarationSyntax declaration => declaration.Identifier.ValueText,
                DelegateDeclarationSyntax declaration => declaration.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The errors binding this project's sources produced. A reading over
    /// sources that do not bind is a reading that saw fewer calls than the
    /// project has, so this is asserted rather than assumed.
    /// </summary>
    public static IReadOnlyList<string> BindingErrors() =>
        Compilation().GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every enum the compiler could see when it built this project, with the
    /// members each declares.
    /// </summary>
    /// <remarks>
    /// <b>The compiler's reference closure, not the assembly's.</b> An earlier
    /// reading asked the built assembly for its <c>AssemblyRef</c> set, which
    /// records the references the emitted code actually USED — a reference the
    /// project compiled against but did not touch is absent from it, so an axis
    /// could mirror an enum in that reference unseen. It also had to chase
    /// forwarded types by hand, because <c>System.Runtime</c> declares almost
    /// nothing and forwards the framework; asking the compiler resolves a
    /// forward the way the compiler does, with no second mechanism.
    /// <para>
    /// This assembly's own output is skipped. It is referenced like any other
    /// file beside the tests, and an enum this assembly declares is not an
    /// owner outside it.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<(string Name, IReadOnlySet<string> Members)> ReferencedEnums()
    {
        var compilation = Compilation();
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

    /// <summary>Every call in this project that reads an enum's member set.</summary>
    public static IReadOnlyList<EnumAxisSite> Sites()
    {
        if (_sites is not null) return _sites;

        var sites = new List<EnumAxisSite>();
        var compilation = Compilation();
        var here = compilation.Assembly;

        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            var relative = Path.GetRelativePath(GoldenFile.RepoRoot(), tree.FilePath).Replace('\\', '/');

            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) continue;

                var table = TableFor(method);
                if (table is null) continue;

                var line = tree.GetLineSpan(call.Span).StartLinePosition.Line + 1;
                var text = Squash(call.ToString());

                if (!table.TryGetValue(method.Name, out var disposition))
                {
                    sites.Add(new EnumAxisSite(
                        relative, line, method.Name, text, AxisOwnership.Refused, null,
                        "`" + method.ContainingType.Name + "." + method.Name
                            + "` is absent from the table that answers that type's members"));
                    continue;
                }

                if (!disposition.ReadsTheMemberSet) continue;

                sites.Add(Classify(relative, line, method, call, model, here, text));
            }
        }

        return _sites = sites;
    }

    /// <summary>
    /// A reference to one file beside the running tests, or nothing when the
    /// file carries no managed metadata.
    /// </summary>
    /// <remarks>
    /// The output directory holds native libraries beside the managed ones —
    /// the solver's <c>libz3</c> is there — and a native image is not a
    /// reference this compilation could ever have used. Only that one failure
    /// is swallowed: a managed assembly that will not open is a reference the
    /// project did compile against, and it surfaces as a binding error rather
    /// than being dropped here.
    /// </remarks>
    private static MetadataReference? TryReference(string path)
    {
        try
        {
            // Asked before the reference is made, because CreateFromFile defers
            // reading the image: a native library accepted here surfaces later
            // as a binding error with no name attached to it.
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

    private static IReadOnlyDictionary<string, EnumMemberDisposition>? TableFor(IMethodSymbol method)
    {
        var owner = method.ContainingType?.ToDisplayString();

        if (owner == "System.Enum") return method.IsStatic ? RecognizedEnumMembers : null;

        return owner == "System.Type" && method.Name.Contains(EnumMarker, StringComparison.Ordinal)
            ? RecognizedTypeMembers
            : null;
    }

    /// <summary>
    /// Which enum a member-set call reads, and where that enum is declared.
    /// </summary>
    /// <remarks>
    /// The enum arrives one of three ways and each is asked of the symbol, never
    /// of the text: as the call's type argument, as the type of a
    /// <c>typeof</c> the reading can trace, or not at all — which is the
    /// runtime-chosen case the type's remarks state.
    /// </remarks>
    private static EnumAxisSite Classify(
        string file, int line, IMethodSymbol method, InvocationExpressionSyntax call,
        SemanticModel model, IAssemblySymbol here, string text)
    {
        var named = method.TypeArguments.Length == 1
            ? method.TypeArguments[0]
            : NamedByATypeOf(method, call, model);

        if (named is null)
        {
            return new EnumAxisSite(
                file, line, method.Name, text, AxisOwnership.RuntimeChosen, null, null);
        }

        if (named.TypeKind != TypeKind.Enum)
        {
            return new EnumAxisSite(
                file, line, method.Name, text, AxisOwnership.Refused, null,
                "the type it reads is `" + named.ToDisplayString() + "`, which is not an enum");
        }

        return SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, here)
            ? new EnumAxisSite(file, line, method.Name, text, AxisOwnership.DeclaredHere, named.Name, null)
            : new EnumAxisSite(file, line, method.Name, text, AxisOwnership.Outside, named.Name, null);
    }

    /// <summary>
    /// The type a <c>Type</c>-valued receiver or argument stands for, when the
    /// reading can trace it to exactly one <c>typeof</c>.
    /// </summary>
    private static ITypeSymbol? NamedByATypeOf(
        IMethodSymbol method, InvocationExpressionSyntax call, SemanticModel model)
    {
        var supplier = method.IsStatic
            ? call.ArgumentList.Arguments.Count == 1
                ? call.ArgumentList.Arguments[0].Expression
                : null
            : call.Expression is MemberAccessExpressionSyntax access ? access.Expression : null;

        if (supplier is null) return null;

        if (Unwrap(supplier) is TypeOfExpressionSyntax direct) return model.GetTypeInfo(direct.Type).Type;

        if (supplier is not IdentifierNameSyntax identifier) return null;

        // The local is resolved to its SYMBOL and followed to the declaration
        // that symbol came from. Searching the enclosing body for the first
        // declarator of that name picks a sibling scope's local: two blocks may
        // each legally declare `axis`, and the reading then answers about the
        // wrong one — an external type credited for a call that reads a local
        // axis.
        if (model.GetSymbolInfo(identifier).Symbol is not ILocalSymbol local) return null;

        var initializer = local.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax())
            .OfType<VariableDeclaratorSyntax>()
            .Select(declarator => declarator.Initializer?.Value)
            .FirstOrDefault(value => value is not null);

        // The local must BE a `typeof`, not merely contain one. An earlier
        // reading took the single `typeof` anywhere inside the initializer,
        // which on `typeof(X).Assembly.GetType(...).GetNestedType(...)` handed
        // back X — the assembly anchor rather than the type actually read.
        return Unwrap(initializer) is TypeOfExpressionSyntax root
            ? model.GetTypeInfo(root.Type).Type
            : null;
    }

    /// <summary>The expression under any parentheses or null-forgiving operator.</summary>
    private static ExpressionSyntax? Unwrap(ExpressionSyntax? expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Unwrap(parenthesized.Expression),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } forgiving =>
            Unwrap(forgiving.Operand),
        _ => expression,
    };

    private static string Squash(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
