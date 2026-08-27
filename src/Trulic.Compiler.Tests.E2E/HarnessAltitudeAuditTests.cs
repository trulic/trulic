using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>docs/testing/harness-altitude-audit.md</c>.
///
/// <para>An audit whose membership is hand-kept is the defect it records, so
/// the population is derived: every class in <c>Trulic.Verification.Tests</c>
/// that references one of the parser facade's MODULE entry points. Both halves of
/// that sentence are read from an owner. The entry points come from
/// <see cref="TrulicParser"/> by reflection — the methods that answer with a
/// <see cref="ModuleDecl"/> — rather than from a name spelled here, because a
/// facade with two module entry points and a gate that knows one is a gate
/// whose silence means nothing. The reaching comes from REFERENCES in the
/// syntax tree — a call, or the method group handed to something else —
/// attributed to the type that encloses them.</para>
///
/// <para><b>Why not a regex over the source.</b> A token match cannot tell an
/// invocation from a mention: an entry point named in an XML doc comment reads
/// exactly like a call, and a class that calls the other entry point reads like
/// no call at all. Both were live here. This repository already reads syntax
/// where it wants a relation — <see cref="ProseSeverityClaimTests"/> walks
/// <c>new Diagnostic(...)</c> sites for the same reason — and this class does
/// the same. What it counts is a REFERENCE to an entry point rather than a call
/// on one, because <c>sources.Select(TrulicParser.Parse)</c> parses every source
/// it is handed and is not an invocation of anything.</para>
///
/// <para><b>Both signals are read from the class itself, and the shape that
/// would break that fails by name.</b> The audit's own remediation guidance
/// prescribes a shared fixture helper, and a helper standing between a class and
/// either entry point would leave this census reading that class as reaching
/// neither. Guessing through it with a name-matched call graph is not the
/// answer — it links every type declaring a method called <c>Run</c>, and
/// measured here it swept most of the project into the population. So the
/// population is bounded instead: no type but a test class may reach an entry
/// point, and the day one does,
/// <see cref="NoHelperStandsBetweenAClassAndAnEntryPoint"/> names it and says
/// the census has to learn to see through it.</para>
/// </summary>
public class HarnessAltitudeAuditTests
{
    private const string AuditedProject = "src/Trulic.Verification.Tests";
    private const string TableHeading = "## Audit: Trulic.Verification.Tests classes that parse source";

    /// <summary>
    /// The types whose use runs semantic analysis over a fixture: the analyzer
    /// itself, and the two drivers that call it before verifying. Three names,
    /// not a derived set — a fourth driver would be outside this signal, which
    /// is why the audit states the column as what a class NAMES.
    /// <see cref="EveryAnalysisEntryPoint_RunsTheAnalyzerItStandsFor"/> holds
    /// that relation rather than assuming it.
    /// </summary>
    private static readonly string[] AnalysisEntryPoints = ["SemanticAnalyzer", "VerifyRunner", "IncrementalDriver"];

    private static readonly string[] Risks = ["high", "medium", "low"];

    /// <summary>
    /// The attribute names xUnit marks a test method with, taken from the
    /// library rather than spelled — a rename there fails this file's build
    /// instead of emptying the predicate below.
    /// </summary>
    private static readonly string[] TestMarkers =
    [
        nameof(FactAttribute).Replace("Attribute", string.Empty, StringComparison.Ordinal),
        nameof(TheoryAttribute).Replace("Attribute", string.Empty, StringComparison.Ordinal),
    ];

    /// <summary>
    /// A floor under the population sweep. A walk that stops matching would
    /// otherwise compare an empty population against an empty table.
    /// </summary>
    private const int LeastParsingClasses = 25;

    [Fact]
    public void EveryClassThatParsesSource_HasARow()
    {
        var census = Census();
        var listed = Rows().Select(row => row.Class).ToHashSet(StringComparer.Ordinal);

        // The missing side reports the row it wants, because an audit gate whose
        // failure leaves the author to re-derive the census by hand is a gate
        // people repair by deleting.
        var report = string.Join('\n', census.Keys.Except(listed)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name =>
                $"  no row for {name} — it references a module entry point "
                + $"{census[name].ParseSites} time(s), analysis {census[name].Analysis}")
            .Concat(listed.Except(census.Keys)
                .OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => "  " + name + " has a row and references no module entry point")));

        Assert.True(report.Length == 0, "The audit's table is not the population:\n" + report);
    }

    [Fact]
    public void EveryRow_CarriesTheParseSiteCountItClaims()
    {
        var census = Census();
        var report = Rows()
            .Where(row => census.ContainsKey(row.Class))
            .Where(row => census[row.Class].ParseSites != row.ParseSites)
            .Select(row =>
                $"  {row.Class} is listed with {row.ParseSites} parse sites and references a module entry "
                + $"point {census[row.Class].ParseSites} times")
            .ToList();

        Assert.True(
            report.Count == 0,
            "A row's parse-site count is not the one taken:\n" + string.Join('\n', report));
    }

    [Fact]
    public void EveryRow_CarriesTheAnalysisSignalItClaims()
    {
        var census = Census();
        var report = Rows()
            .Where(row => census.ContainsKey(row.Class))
            .Where(row => census[row.Class].Analysis != row.Analysis)
            .Select(row =>
                $"  {row.Class} is listed as '{row.Analysis}' and names '{census[row.Class].Analysis}'")
            .ToList();

        Assert.True(
            report.Count == 0,
            "A row's analysis signal is not the one taken:\n" + string.Join('\n', report));
    }

    [Fact]
    public void EveryRow_CarriesARiskAndANote()
    {
        foreach (var row in Rows())
        {
            Assert.True(
                Risks.Contains(row.Risk, StringComparer.Ordinal),
                $"{row.Class} carries the risk '{row.Risk}', which is not one of "
                + string.Join(", ", Risks) + ". A row with no risk is a worklist entry nobody can act on.");

            Assert.True(
                row.Note.Length > 0,
                $"{row.Class} carries no note. The note is where the judgement the census cannot take is "
                + "written down, so an empty one leaves the row saying nothing the derivation did not.");
        }
    }

    /// <summary>
    /// The module entry points are whatever the facade answers modules with. A
    /// new one added there joins the sweep with no edit here, which is the
    /// difference between deriving the population and spelling one member of
    /// it.
    /// </summary>
    [Fact]
    public void TheEntryPoints_AreEveryModuleAnswerTheFacadeGives()
    {
        var entryPoints = ModuleEntryPoints();

        Assert.Contains("Parse", entryPoints);
        Assert.Contains("TryParse", entryPoints);
        Assert.DoesNotContain("ParseTypeRef", entryPoints);
    }

    /// <summary>
    /// The analysis signal names three types, and the claim it makes of them is
    /// that using one runs the analyzer over the fixture. That is a relation,
    /// so it is asserted: each entry point either IS the analyzer or its own
    /// source reaches it.
    /// </summary>
    [Fact]
    public void EveryAnalysisEntryPoint_RunsTheAnalyzerItStandsFor()
    {
        const string Analyzer = "SemanticAnalyzer";

        var declaring = TestingDocuments.ShippingSources()
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (var entryPoint in AnalysisEntryPoints)
        {
            Assert.True(
                declaring.ContainsKey(entryPoint),
                $"The analysis signal reads '{entryPoint}', which no shipped source file declares. "
                + "Every row of the audit would read 'none' while nothing about the fixtures changed.");

            Assert.True(
                entryPoint == Analyzer
                    || TestingDocuments.ReachedTypesIn(declaring[entryPoint]).Contains(Analyzer),
                $"'{entryPoint}' stands in this audit for reaching the analysis gate, and its own source "
                + $"no longer reaches {Analyzer}. The signal would then read 'named' for fixtures nothing "
                + "analyses.");
        }
    }

    /// <summary>
    /// The bound under both signals. The census reads a class's own nodes, so a
    /// helper that parsed or analysed on a class's behalf would make an honest
    /// <c>none</c> out of a class that does both. Nothing forbids such a helper
    /// — it is what the remediation guidance asks for — so the requirement is
    /// that it be VISIBLE: the day one appears, this names it rather than
    /// letting a row go quietly wrong.
    /// </summary>
    [Fact]
    public void NoHelperStandsBetweenAClassAndAnEntryPoint()
    {
        var report = Reach()
            .Where(entry => !entry.IsTest && (entry.ParseSites > 0 || entry.Analyses))
            .Select(entry => "  " + entry.Type
                + (entry.ParseSites > 0 ? " references a module entry point" : " names an analysis entry point"))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            report.Count == 0,
            "A type that is not a test class now reaches an entry point, so the per-class census can no "
            + "longer see what a class reaches THROUGH it:\n" + string.Join('\n', report)
            + "\nTeach the census to follow that type, or keep the fixtures in the classes.");
    }

    /// <summary>
    /// What the project says, per class: how many times it references a module
    /// entry point, and whether it names an analysis entry point at all.
    /// </summary>
    private static Dictionary<string, (int ParseSites, string Analysis)> Census()
    {
        var qualified = new Dictionary<string, (int ParseSites, string Analysis)>(StringComparer.Ordinal);

        foreach (var (type, _, sites, analyses) in Reach())
        {
            if (sites == 0)
            {
                continue;
            }

            var previous = qualified.GetValueOrDefault(type);
            qualified[type] = (
                previous.ParseSites + sites,
                previous.Analysis == "named" || analyses ? "named" : "none");
        }

        // Identity is the qualified name; the NAME IN THE TABLE is the short one
        // while it still identifies. Two classes sharing a simple name would
        // otherwise merge into one row — their counts summed, one of them
        // unauditable — and qualifying every row instead would spell a namespace
        // on thirty-odd rows to serve a collision that does not exist.
        var ambiguous = qualified.Keys
            .GroupBy(SimpleNameOf, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        var census = qualified.ToDictionary(
            entry => ambiguous.Contains(SimpleNameOf(entry.Key)) ? entry.Key : SimpleNameOf(entry.Key),
            entry => entry.Value,
            StringComparer.Ordinal);

        Assert.True(
            census.Count >= LeastParsingClasses,
            $"Found {census.Count} classes that reference a module entry point, below the floor of "
            + $"{LeastParsingClasses}. The sweep has stopped matching, so this gate proves nothing. "
            + "Repair it before you lower the floor.");

        return census;
    }

    /// <summary>
    /// Every type the audited project declares, with whether it declares tests,
    /// the module entry points it references and whether it names an analysis
    /// entry point — each read from the type's OWN nodes, so a nested type's
    /// references stay the nested type's.
    /// </summary>
    private static IEnumerable<(string Type, bool IsTest, int ParseSites, bool Analyses)> Reach()
    {
        var entryPoints = ModuleEntryPoints();

        foreach (var path in ProjectSources())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();

            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                yield return (
                    QualifiedName(type),
                    DeclaresTests(type),
                    EntryPointReferences(type, root).Count(reference => reference),
                    Names(type).Overlaps(AnalysisEntryPoints));
            }
        }
    }

    /// <summary>
    /// The facade methods that answer with a module, by reflection. A tuple
    /// answer counts: <c>TryParse</c> hands back a module beside its
    /// diagnostics and is a module entry point by any reading a fixture cares
    /// about.
    /// </summary>
    private static HashSet<string> ModuleEntryPoints()
    {
        var entryPoints = typeof(TrulicParser)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(method => AnswersWithAModule(method.ReturnType))
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(
            entryPoints.Count > 1,
            "The parser facade answers with a module through " + entryPoints.Count + " method(s). This "
            + "gate exists because it has more than one; with a single entry point the reflection has "
            + "stopped reading the facade.");

        return entryPoints;
    }

    /// <summary>
    /// Recurses through generic arguments, so a tuple or a task carrying a
    /// module counts. It does not descend an ARRAY element type: no facade
    /// method answers with one today, and a gate reaching for shapes the
    /// subject does not have is a claim nothing re-takes.
    /// </summary>
    private static bool AnswersWithAModule(Type returned) =>
        returned == typeof(ModuleDecl)
        || (returned.IsGenericType && returned.GetGenericArguments().Any(AnswersWithAModule));

    /// <summary>
    /// The names that reach the parser facade IN ONE FILE: its own — from the
    /// type, so a rename fails this build rather than this gate — plus every
    /// alias a <c>using X = ...TrulicParser;</c> in that file binds to it.
    ///
    /// <para>The file, not the project, because a <c>using</c> alias is scoped
    /// to the file that writes it. Aliasing is not hypothetical here: the
    /// tree carries 102 aliased usings under <c>src/</c>, six of them inside
    /// the audited project, and a receiver matched by its spelling alone reads
    /// every one of them as a call to something else.</para>
    /// </summary>
    private static HashSet<string> FacadeNames(SyntaxNode root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { nameof(TrulicParser) };

        foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (directive.Alias is not null
                && LastSegment(directive.Name) == nameof(TrulicParser))
            {
                names.Add(directive.Alias.Name.Identifier.ValueText);
            }
        }

        return names;
    }

    /// <summary>
    /// True when the file imports the facade's members directly, which makes a
    /// bare <c>Parse(...)</c> a reference to it with no receiver to read.
    /// </summary>
    private static bool ImportsFacadeStatically(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Any(directive => !directive.StaticKeyword.IsKind(SyntaxKind.None)
                && LastSegment(directive.Name) == nameof(TrulicParser));

    /// <summary>
    /// A type's identity, qualified by whatever encloses it — its namespace and
    /// any outer types. Two classes may legally share a simple name, and a
    /// census keyed on that merges their counts into one row while the table
    /// forbids the second a row of its own, so one of them can never be
    /// audited. The audit's cells stay short: only a collision spells the
    /// qualifier, because that is when the short name stops identifying.
    /// </summary>
    private static string SimpleNameOf(string qualified) =>
        qualified[(qualified.LastIndexOf('.') + 1)..];

    private static string QualifiedName(TypeDeclarationSyntax type)
    {
        var parts = new List<string> { type.Identifier.ValueText };

        foreach (var ancestor in type.Ancestors())
        {
            switch (ancestor)
            {
                case TypeDeclarationSyntax outer:
                    parts.Insert(0, outer.Identifier.ValueText);
                    break;
                case BaseNamespaceDeclarationSyntax space:
                    parts.Insert(0, space.Name.ToString());
                    break;
                default:
                    break;
            }
        }

        return string.Join('.', parts);
    }

    private static string? LastSegment(NameSyntax? name) => name switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => null,
    };

    private static bool IsMentionOnly(SyntaxNode node) =>
        node.Ancestors().OfType<InvocationExpressionSyntax>().Any(call =>
            call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    /// <summary>
    /// The nodes a type declaration owns, minus those a nested type owns — so a
    /// nested class's calls are booked to the nested class, and a second
    /// top-level class in the same file is never booked to the file's namesake.
    /// </summary>
    private static IEnumerable<SyntaxNode> OwnNodes(TypeDeclarationSyntax type)
    {
        var nested = type.DescendantNodes().OfType<TypeDeclarationSyntax>().ToHashSet();

        return type.DescendantNodes(node =>
            node == type || !(node is TypeDeclarationSyntax inner && nested.Contains(inner)));
    }

    /// <summary>
    /// One flag per reference to a module entry point in this type's own nodes:
    /// through the facade's name or a file-local alias, or bare where the file
    /// imports the facade's members statically. A <c>nameof</c> argument is
    /// excluded — it mentions the member without reaching it, the same
    /// distinction the syntax walk makes against a comment.
    /// </summary>
    private static IEnumerable<bool> EntryPointReferences(TypeDeclarationSyntax type, SyntaxNode root)
    {
        var entryPoints = ModuleEntryPoints();
        var facades = FacadeNames(root);
        var bare = ImportsFacadeStatically(root);

        foreach (var node in OwnNodes(type))
        {
            if (IsMentionOnly(node))
            {
                continue;
            }

            if (node is MemberAccessExpressionSyntax access
                && entryPoints.Contains(access.Name.Identifier.ValueText)
                && access.Expression switch
                {
                    SimpleNameSyntax simple => facades.Contains(simple.Identifier.ValueText),
                    MemberAccessExpressionSyntax qualified =>
                        facades.Contains(qualified.Name.Identifier.ValueText),
                    _ => false,
                })
            {
                yield return true;
            }
            else if (bare
                && node is IdentifierNameSyntax identifier
                && entryPoints.Contains(identifier.Identifier.ValueText)
                && identifier.Parent is not MemberAccessExpressionSyntax)
            {
                yield return true;
            }
        }
    }

    /// <summary>
    /// Whether a type declares tests, asked of its members' attributes rather
    /// than of its name. A helper called <c>...Tests</c> that declares none is
    /// a helper, and naming it well is not something a gate may rely on.
    /// </summary>
    private static bool DeclaresTests(TypeDeclarationSyntax type) =>
        OwnNodes(type)
            .OfType<AttributeSyntax>()
            .Any(attribute => TestMarkers.Contains(
                LastSegment(attribute.Name)?.Replace("Attribute", string.Empty, StringComparison.Ordinal),
                StringComparer.Ordinal));

    private static HashSet<string> Names(TypeDeclarationSyntax type) =>
        OwnNodes(type)
            .OfType<SimpleNameSyntax>()
            .Select(name => name.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> ProjectSources()
    {
        foreach (var path in Directory.EnumerateFiles(
            TestingDocuments.PathOf(AuditedProject), "*.cs", SearchOption.AllDirectories))
        {
            var normalized = path.Replace('\\', '/');
            if (!normalized.Contains("/bin/", StringComparison.Ordinal)
                && !normalized.Contains("/obj/", StringComparison.Ordinal))
            {
                yield return path;
            }
        }
    }

    /// <summary>What the audit says.</summary>
    private static List<(string Class, int ParseSites, string Analysis, string Risk, string Note)> Rows()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<(string, int, string, string, string)>();

        foreach (var cells in TestingDocuments.RowsUnder(TestingDocuments.AltitudeAudit, TableHeading))
        {
            Assert.True(
                cells.Length == 5,
                "An audit row carries a class, a parse-site count, an analysis signal, a risk and a note. "
                + "Offending row: " + string.Join(" | ", cells));

            var name = cells[0].Trim('`');
            Assert.True(
                seen.Add(name),
                $"The audit lists '{name}' twice. A class gets one row, so a repeat is a stale row rather "
                + "than an addition, and only one of the two would ever be compared.");

            Assert.True(
                int.TryParse(cells[1], out var parseSites),
                $"{name} carries '{cells[1]}' where its parse-site count belongs. A count that is not a "
                + "number cannot be re-taken, so it describes rather than asserts.");

            rows.Add((name, parseSites, cells[2], cells[3], cells[4]));
        }

        return rows;
    }
}
