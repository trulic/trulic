using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A transition that rejects with a field's value (<c>rejects Kind.Bad</c>
/// beside a field <c>Kind: Holder</c> and an <c>error Kind</c>, language
/// reference "Qualified names") takes its block's error from the value's type,
/// as the binder answers it (<see cref="TransitionRejections.ErrorOf"/>):
/// through an alias chain, and in the module that declares it.
/// <para>
/// The grid crosses where the value stands (an arrow's check, an
/// <c>otherwise</c>, a decorating block's clause) with the type of the held
/// member, where that type is declared (here, in a library imported by name,
/// or in a library that is imported only for the holder) and what else the
/// block rejects (nothing, the value's error, another error, the written
/// owner). The expected outcome is derived from the axes: a value that is no
/// declared error is TRULIC2103; two errors are TRULIC2056; every other cell
/// analyses clean, compiles and runs. Each legal cell holds a member other
/// than the written <c>Bad</c>, so a channel or a row that read the spelling
/// would fail. Two cells are left out of the cube, each with its reason at
/// <see cref="Excluded"/>. The forms other than a path, and a head that is no
/// field, are <see cref="GeneratedMemberNameGridTests"/>' and the named facts
/// below.
/// </para>
/// </summary>
public sealed class TransitionFieldValueGridTests
{
    private static readonly string[] Positions = ["check", "otherwise", "decorating"];
    private static readonly string[] Results = ["Integer", "Mood", "AliasInt", "Record", "Option<Fault>", "Fault", "Alias", "Alias2", "Kind"];
    private static readonly string[] Identities = ["local", "imported", "hidden"];
    private static readonly string[] Contributions = ["alone", "same", "other", "again"];

    /// <summary>
    /// The cells left out of the cube, or null for a cell in it.
    /// </summary>
    private static string? Excluded(string result, string identity, string contribution) =>
        (result, identity, contribution) switch
        {
            ("Kind", "imported", _) =>
                "importing the library's Kind by name collides with the written owner, the module's own error Kind; "
                + "the hidden identity holds the library's Kind beside it",
            (_, "hidden", "same") =>
                "the selective import leaves the value's error out, so no static owner can spell it",
            ("Kind", "local", "same") =>
                "the field Kind shadows the error Kind, so `Kind.Bad` reads the field again; the again cell holds it",
            _ => null,
        };

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var position in Positions)
            foreach (var result in Results)
                foreach (var identity in Identities)
                    foreach (var contribution in Contributions)
                        if (Excluded(result, identity, contribution) is null)
                            data.Add(position, result, identity, contribution);
        return data;
    }

    /// <summary>The population and its outcomes, counted by hand from the
    /// axes: 3 positions × 9 types × 3 identities × 4 contributions, less the
    /// 12 cells of the library's Kind imported by name, the 27 hidden cells
    /// whose static owner would name the hidden error, and the 3 cells whose
    /// static owner would name the shadowed local Kind. Each of the 5 types
    /// that is no error gives 11 refused cells in each position, and those
    /// that reject the value twice give two refusals.</summary>
    [Fact]
    public void Population_IsComplete()
    {
        var cells = Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3])).ToList();
        Assert.Equal(282, cells.Count);
        Assert.Equal(84, cells.Count(cell => Expected(cell).Count == 0));
        Assert.Equal(165, cells.Count(cell => Expected(cell) is [var first, ..] && first.StartsWith("TRULIC2103", StringComparison.Ordinal)));
        Assert.Equal(33, cells.Count(cell => Expected(cell) is [var first] && first.StartsWith("TRULIC2056", StringComparison.Ordinal)));
        Assert.Equal(45, cells.Count(cell => Expected(cell).Count == 2));
    }

    /// <summary>
    /// Each cell's error list, and for a legal cell the error the binder
    /// gives the value and the block, read from the typed table of the
    /// analysed module.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void AFieldValue_GivesItsBlockTheErrorOfItsType(string position, string result, string identity, string contribution)
    {
        var cell = new Cell(position, result, identity, contribution);
        var source = SourceOf(cell, 0);
        var analysed = SemanticAnalyzer.Analyze(source.Files.Select(f => TrulicParser.Parse(f.Text)).ToList());
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        var expected = Expected(cell);
        Assert.Equal(expected, errors);
        if (expected.Count > 0)
            return;
        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var host = set.Modules.Single(m => m.Name == source.Host);
        var analysis = set.For(host);
        var block = host.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Box").Transitions!;
        var payload = TransitionRejections.RejectionPayloads(block)
            .First(p => TrulicExpressionFormatter.Format(p) == "Kind.Bad");
        var value = ValueError(cell, source)!.Value;
        Assert.True(analysis.Typed.TryGetType(payload, out var type));
        Assert.NotNull(type);
        Assert.True(TransitionRejections.ReadsAValue(payload, analysis.Typed));
        var error = Assert.IsType<VariantDomain>(TransitionRejections.ErrorOf(payload, analysis));
        Assert.Equal(value, (error.DeclaringModule!, error.Name));
        var channel = Assert.IsType<VariantDomain>(TransitionRejections.BlockError(block, analysis));
        Assert.Equal(value, (channel.DeclaringModule!, channel.Name));
    }

    /// <summary>
    /// Every legal cell, compiled together and run. Each row's state is
    /// pinned by its line: the value's rejection and a static one verify; a
    /// row that names the written member (<c>Bad</c>) or another error fails,
    /// so a row cannot pass whatever arrives. A record block's entry is also
    /// called directly: its return type names the value's error, and the
    /// rejection it returns is the held member of that error.
    /// </summary>
    [Fact]
    public void EveryLegalCell_CompilesAndRunsItsRows()
    {
        var cells = Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3]))
            .Where(cell => Expected(cell).Count == 0).ToList();
        var sources = cells.Select((cell, index) => SourceOf(cell, index + 1)).ToList();
        var trees = new List<SyntaxTree>();
        foreach (var source in sources)
        {
            var modules = SemanticAnalyzer.Analyze(source.Files.Select(f => TrulicParser.Parse(f.Text)).ToList()).Modules;
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(modules, source.Files.Select(f => f.File).ToList(), config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{source.Id}/{hint}"));
        }
        var compilation = CSharpCompilation.Create(
            "TransitionFieldValue_" + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)
            .Select(d => $"{d.Location.SourceTree?.FilePath}{d.Location.GetLineSpan().StartLinePosition}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")));
        var assembly = Assembly.Load(stream.ToArray());
        var rows = VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
            .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Line));
        foreach (var source in sources)
        {
            Assert.True(rows.TryGetValue(source.Id, out var states), $"{source.Id} ran no row");
            var cell = $"{source.Id} {source.Cell}";
            Assert.Equal(
                source.Rows.OrderBy(r => r.Key).Select(r => $"{cell}@{r.Key} {r.Value}"),
                states!.OrderBy(r => r.Key).Select(r => r.Value.State == source.Rows.GetValueOrDefault(r.Key)
                    ? $"{cell}@{r.Key} {r.Value.State}"
                    : $"{cell}@{r.Key} {r.Value.State} actual {r.Value.Actual} expected {r.Value.Expected}"));
            if (source.Cell.Position == "decorating")
                continue;
            var value = ValueError(source.Cell, source)!.Value;
            var transitions = assembly.GetType($"{source.Host}.BoxTransitions")!;
            var go = transitions.GetMethod("Go", BindingFlags.Public | BindingFlags.Static)!;
            Assert.Equal($"{value.Module}.{value.Name}", go.ReturnType.GetGenericArguments()[1].GetGenericArguments()[1].FullName);
            var initial = (transitions.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? transitions.GetField("Initial", BindingFlags.Public | BindingFlags.Static)?.GetValue(null))!;
            var outcome = go.Invoke(null, [initial, 7L])!;
            Assert.False((bool)Property(outcome, "IsOk"));
            var rejected = Property(Property(outcome, "Error"), "RejectedError");
            Assert.Equal("Worse", rejected.GetType().Name);
            Assert.Equal($"{value.Module}.{value.Name}", rejected.GetType().BaseType!.FullName);
        }
    }

    public static TheoryData<bool, bool, bool> VisibilityCells()
    {
        var data = new TheoryData<bool, bool, bool>();
        foreach (var publicOwner in new[] { true, false })
            foreach (var publicError in new[] { true, false })
                foreach (var publicHost in new[] { true, false })
                    data.Add(publicOwner, publicError, publicHost);
        return data;
    }

    /// <summary>
    /// A public host that rejects with a field's value names the value's
    /// error, not the owner its spelling looks like: a private written owner
    /// gives no TRULIC2177 (H-R14), and a private error the value has gives
    /// one at the rejection, beside the one at the field whose holder hides
    /// it. A private host names nothing to another module. The holder is as
    /// visible as its error, since a public holder of a private error is its
    /// own TRULIC2177.
    /// </summary>
    [Theory]
    [MemberData(nameof(VisibilityCells))]
    public void AFieldValue_IsAsVisibleAsItsError(bool publicOwner, bool publicError, bool publicHost)
    {
        static string Modifier(bool isPublic) => isPublic ? "" : "private ";
        var source = string.Join("\n", [
            "module P.Vis", "",
            $"{Modifier(publicError)}error Fault {{", "  Bad", "  Worse", "}", "",
            $"{Modifier(publicOwner)}error Kind {{", "  Bad", "}", "",
            $"{Modifier(publicError)}shape Holder {{", "  Bad: Fault", "}", "",
            $"{Modifier(publicHost)}shape Box {{", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            "    init { Kind: Holder { Bad: Fault.Worse }, N: 0 }", "",
            "    Go(n: Integer) {", "      _ => with { N: n } when n != 7", "      otherwise rejects Kind.Bad", "    }", "",
            "    verify \"go\" {", "      Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 1) is { N: 1 }",
            "      Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 7) rejects Fault.Worse", "    }", "  }", "}", "",
            "pure UseKind(n: Integer): Integer", "  rejects Kind", "  check n > 0 rejects Kind.Bad",
            "  verify \"k\" {", "    (1) == 1", "    (0) rejects Kind.Bad", "  }", "{", "  return n;", "}", ""]);
        var module = TrulicParser.Parse(publicOwner ? source : source.Replace("pure UseKind", "private pure UseKind", StringComparison.Ordinal));
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        var lines = source.Split('\n');
        int LineOf(string text) => Array.IndexOf(lines, text) + 1;
        List<string> expected = publicHost && !publicError
            ? [
                $"TRULIC2177@{LineOf("  Kind: Holder")} 'Box' is public, but its field 'Kind' names the private type 'Holder': a module that reaches 'Box' cannot name 'Holder'",
                $"TRULIC2177@{LineOf("      otherwise rejects Kind.Bad")} 'Box' is public, but its transition rejection names the private type 'Fault': a module that reaches 'Box' cannot name 'Fault'",
            ]
            : [];
        Assert.Equal(expected, errors);
    }

    /// <summary>
    /// The heads and forms the cube does not vary, beside a field
    /// <c>Kind</c> whose holder's member holds a <c>Fault</c>. A longer path
    /// writes the owner <c>Kind.Inner</c>, which names no error (TRULIC2001;
    /// the type checker and the transition rule each report it, as for any
    /// qualified owner nothing declares). An owner no error declares is
    /// TRULIC2001 at the rejection, and a row that names it is TRULIC2001
    /// against the value's error. A doubled application calls the field's
    /// member, which the member-call rule refuses (TRULIC2002).
    /// </summary>
    [Theory]
    [InlineData("deeper path", "Kind.Inner.Bad",
        "TRULIC2001 Rejection 'Kind.Inner.Bad' in transition 'Go' names 'Kind.Inner', which is not a declared error type.",
        "TRULIC2001 Transition in shape 'Box' rejects 'Kind.Inner.Bad', but 'Kind.Inner' names no error union in scope; declare it as an 'error' or import the module that declares it")]
    [InlineData("absent owner", "Kind.Bad",
        "TRULIC2001 Transition in shape 'Box' rejects 'Kind.Bad', but 'Kind' names no error union in scope; declare it as an 'error' or import the module that declares it",
        "TRULIC2001 Verify row rejects 'Kind.Bad', but 'Kind' is not a declared error type; 'Box' transitions rejects 'Fault'.")]
    [InlineData("doubled application", "Kind.Bad(1)(2)", "TRULIC2002 Member call 'Bad' is not a Trulic intrinsic or a known function")]
    public void AHeadTheCubeDoesNotVary_IsRefusedAsWritten(string head, string written, params string[] expected)
    {
        var source = string.Join("\n", [
            "module P.Head", "",
            "error Fault {", "  Bad", "  Worse", "}", "",
            head == "absent owner" ? "" : "error Kind {\n  Bad\n}\n",
            "shape Holder {", "  Bad: Fault", "}", "",
            "shape Outer {", "  Inner: Holder", "}", "",
            "shape Box {", $"  Kind: {(head == "deeper path" ? "Outer" : "Holder")}", "  N: Integer", "", "  transitions {",
            head == "deeper path" ? "    init { Kind: Outer { Inner: Holder { Bad: Fault.Worse } }, N: 0 }" : "    init { Kind: Holder { Bad: Fault.Worse }, N: 0 }", "",
            "    Go(n: Integer) {",
            "      _ => with { N: n } when n != 7", $"      otherwise rejects {written}", "    }", "",
            "    verify \"go\" {",
            head == "absent owner" ? "      Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 7) rejects Kind.Bad" : "",
            "    }", "  }", "}", ""]);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal(expected, errors);
    }

    /// <summary>
    /// A member of a parameter is a value as a field's is
    /// (<c>rejects k.Bad</c> over <c>k: Holder</c>), and its type decides it
    /// alike: a declared error, through an alias chain, is the block's error
    /// and runs; any other type is TRULIC2103 at the rejection.
    /// </summary>
    [Theory]
    [InlineData("Integer", "3")]
    [InlineData("Mood", "Mood.Calm")]
    [InlineData("AliasInt", "3")]
    [InlineData("Fault", "Fault.Worse")]
    [InlineData("Alias", "Fault.Worse")]
    [InlineData("Alias2", "Fault.Worse")]
    public void AParameterValue_IsJudgedByItsType(string type, string held)
    {
        var error = type is "Fault" or "Alias" or "Alias2";
        var lines = new List<string>
        {
            "module P.Param", "", "error Fault {", "  Bad", "  Worse", "}", "", "union Mood {", "  Calm", "}", "",
            "type Alias: Fault", "", "type Alias2: Alias", "", "type AliasInt: Integer", "",
            "shape Holder {", $"  Bad: {type}", "}", "", "shape Box {", "  N: Integer", "", "  transitions {", "    init { N: 0 }", "",
            "    Go(n: Integer, k: Holder) {", "      _ => with { N: n } when n != 7", "      otherwise rejects k.Bad", "    }", "",
            "    verify \"go\" {",
        };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        var holder = $"Holder {{ Bad: {held} }}";
        if (error)
        {
            Row($"      Go(Box {{ N: 0 }}, 1, {holder}) is {{ N: 1 }}", VerificationState.Verified);
            Row($"      Go(Box {{ N: 0 }}, 7, {holder}) rejects Fault.Worse", VerificationState.Verified);
            Row($"      Go(Box {{ N: 0 }}, 7, {holder}) rejects Fault.Bad", VerificationState.Failed);
        }
        lines.AddRange(["    }", "  }", "}", ""]);
        var source = string.Join("\n", lines);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        Assert.Equal(
            error ? [] : [$"TRULIC2103@{lines.IndexOf("      otherwise rejects k.Bad") + 1} Rejection 'k.Bad' in transition 'Go' reads a value "
                + $"of type '{type}', which is not a declared error; a transition rejects with a declared error."],
            errors);
        if (!error)
            return;
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Param.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionParameterValue_" + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            VerificationExecutor.Run(EmittedManifest.EntriesIn(Assembly.Load(stream.ToArray())))
                .Where(r => r.Claim == ModuleVcClaim.None).OrderBy(r => r.Line).Select(r => $"{r.Line} {r.State}"));
    }

    /// <summary>
    /// The H-R12 repros as their authors spelled them: a holder and its error
    /// in a library imported for the holder alone, the value written through
    /// the import alias or the library's path. The block's error is the
    /// library's, which the host spells from its module; both compile and
    /// run.
    /// </summary>
    [Theory]
    [InlineData("import P.Lib as Lib { Holder }", "Lib.Fault.Bad")]
    [InlineData("import P.Lib { Holder }", "P.Lib.Fault.Bad")]
    public void AnErrorTheImportLeavesOut_IsTheBlocksError(string import, string held)
    {
        var host = string.Join("\n", [
            "module P.Imp", "", import, "", "error Kind {", "  Bad", "}", "",
            "shape Box {", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            $"    init {{ Kind: Holder {{ Bad: {held} }}, N: 0 }}", "",
            "    Go(n: Integer) {", "      _ => with { N: n } when n != 7", "      otherwise rejects Kind.Bad", "    }", "",
            "    verify \"box\" {", $"      Go(Box {{ Kind: Holder {{ Bad: {held} }}, N: 0 }}, 1) is {{ N: 1 }}", "    }", "  }", "}", ""]);
        const string library = "module P.Lib\n\nerror Fault {\n  Bad\n}\n\nshape Holder {\n  Bad: Fault\n}\n";
        var modules = new List<ModuleDecl> { TrulicParser.Parse(host), TrulicParser.Parse(library) };
        var analysed = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysed.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Imp.trulic", "Lib.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionFieldValueImport_" + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var assembly = Assembly.Load(stream.ToArray());
        var transitions = assembly.GetType("P.Imp.BoxTransitions")!;
        var go = transitions.GetMethod("Go", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("P.Lib.Fault", go.ReturnType.GetGenericArguments()[1].GetGenericArguments()[1].FullName);
        var initial = transitions.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? transitions.GetField("Initial", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var rejected = Property(Property(go.Invoke(null, [initial, 7L])!, "Error"), "RejectedError");
        Assert.Equal("P.Lib.Fault", rejected.GetType().BaseType!.FullName);
        Assert.Equal(
            [VerificationState.Verified],
            VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly)).Where(r => r.Claim == ModuleVcClaim.None
                && r.SourceFile == "Imp.trulic").Select(r => r.State));
    }

    private static object Property(object value, string name) =>
        value.GetType().GetProperty(name)!.GetValue(value)!;

    private sealed record Cell(string Position, string Result, string Identity, string Contribution);

    private sealed record Source(
        Cell Cell, string Id, string Host, string Library,
        IReadOnlyList<(string File, string Text)> Files, IReadOnlyDictionary<int, VerificationState> Rows);

    /// <summary>The declared error the held member's type is, or null for a
    /// type that is no error.</summary>
    private static (string Module, string Name)? ValueError(Cell cell, Source source) =>
        ValueError(cell, source.Host, source.Library);

    private static (string Module, string Name)? ValueError(Cell cell, string host, string library) => cell.Result switch
    {
        "Fault" or "Alias" or "Alias2" => (cell.Identity == "local" ? host : library, "Fault"),
        "Kind" => (cell.Identity == "local" ? host : library, "Kind"),
        _ => null,
    };

    /// <summary>The error the static check, or the decorated union's check,
    /// rejects with; null when nothing else rejects.</summary>
    private static (string Module, string Name)? StaticError(Cell cell, string host, string library) => cell.Contribution switch
    {
        "same" => ValueError(cell, host, library) ?? (cell.Identity == "local" ? host : library, "Fault"),
        "other" => (host, "Other"),
        _ => null,
    };

    /// <summary>The one error a cell has, derived from the axes, or null for
    /// a legal cell. <paramref name="index"/> names the modules
    /// (<see cref="SourceOf"/>).</summary>
    private static IReadOnlyList<string> Expected(Cell cell, int index = 0)
    {
        var (host, library) = ($"P.Host{index}", $"P.Host{index}Lib");
        var entry = cell.Position == "decorating" ? "Pay" : "Go";
        if (ValueError(cell, host, library) is not { } value)
        {
            var refusal = $"TRULIC2103 Rejection 'Kind.Bad' in transition '{entry}' reads its field 'Kind', a value of type "
                + $"'{cell.Result}', which is not a declared error; a transition rejects with a declared error.";
            return cell.Contribution == "again" ? [refusal, refusal] : [refusal];
        }
        if (StaticError(cell, host, library) is not { } other || other == value)
            return [];
        if (cell.Position == "decorating")
            return [$"TRULIC2056 the `transitions on St` block of shape 'Box' rejects {value.Name}, but union 'Phase' "
                + $"rejects {other.Name} in the transitions the block takes over; a transition block rejects a single "
                + "error union, so its helpers share one typed error channel"];
        string Named((string Module, string Name) error) =>
            value.Name == other.Name ? $"{error.Module}.{error.Name}" : error.Name;
        var (first, second) = cell.Position == "check" ? (value, other) : (other, value);
        return [$"TRULIC2056 Transitions in shape 'Box' reject more than one error union ({Named(first)}, {Named(second)}); "
            + "a transition block must reject a single error union so its helpers share one typed error channel"];
    }

    /// <summary>
    /// The cell's modules: the host, which declares the written owner
    /// <c>error Kind</c>, another error and the block, and for a library
    /// identity the library that declares the holder and the value's type.
    /// Module names carry <paramref name="index"/>, so the legal cells compile
    /// together.
    /// </summary>
    private static Source SourceOf(Cell cell, int index)
    {
        var id = $"C{index}";
        var host = $"P.Host{index}";
        var library = $"P.Host{index}Lib";
        var local = cell.Identity == "local";
        var declarations = new List<string>
        {
            "error Fault {\n  Bad\n  Worse\n}",
            "union Mood {\n  Calm\n}",
            "type Alias: Fault",
            "type Alias2: Alias",
            "type AliasInt: Integer",
            "shape Record {\n  N: Integer\n}",
            $"shape Holder {{\n  Bad: {cell.Result}\n}}",
        };
        var member = cell.Result switch
        {
            "Integer" or "AliasInt" => "3",
            "Mood" => "Mood.Calm",
            "Record" => "Record { N: 1 }",
            "Option<Fault>" => "Some(Fault.Worse)",
            "Kind" => "Kind.Worse",
            _ => "Fault.Worse",
        };
        // A library seeds the holder through a public function, so the host
        // spells no type the import leaves out.
        if (!local)
        {
            if (cell.Result == "Kind")
                declarations.Insert(1, "error Kind {\n  Bad\n  Worse\n}");
            declarations.Add($"pure MakeHolder(): Holder\n  verify \"make\" {{\n    () is {{ Bad: {member} }}\n  }}\n{{\n  return Holder {{ Bad: {member} }};\n}}");
        }
        var holder = local ? $"Holder {{ Bad: {member} }}" : "MakeHolder()";
        var imports = cell.Identity switch
        {
            "imported" => $"import {library} {{ Holder, Fault, Mood, MakeHolder }}\n\n",
            "hidden" => $"import {library} as Lib {{ Holder, MakeHolder }}\n\n",
            _ => "",
        };
        var again = cell.Contribution == "again";
        var value = ValueError(cell, host, library);
        var other = StaticError(cell, host, library);
        // A spelling the host can write for an error: the hidden library's is
        // none.
        string? Spelled((string Module, string Name)? error) =>
            error is not { } e ? null : e.Module == library && cell.Identity == "hidden" ? null : e.Name;
        var staticCheck = Spelled(other) is { } staticOwner ? $"{staticOwner}.Bad" : null;

        var lines = new List<string> { $"module {host}", "" };
        lines.AddRange(imports.Split('\n').SkipLast(1));
        lines.AddRange(["error Kind {", "  Bad", "  Worse", "}", "", "error Other {", "  Bad", "}", ""]);
        if (local)
            foreach (var declaration in declarations)
                lines.AddRange([.. declaration.Split('\n'), ""]);
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        var legal = Expected(cell, index).Count == 0;
        var valueSpelled = Spelled(value);
        if (cell.Position == "decorating")
        {
            lines.AddRange(["union Phase {", "  Draft", "  Paid", "", "  transitions {", "    init Draft", "    Pay(at: Integer): Draft => Paid"]);
            if (staticCheck is not null)
                lines.Add($"      check at != 8 rejects {staticCheck}");
            lines.AddRange(["  }", "}", ""]);
            string Box(string state) => $"Box {{ St: Phase.{state}, Kind: {holder}, N: 0 }}";
            lines.AddRange(["shape Box {", "  St: Phase", "  Kind: Holder", "  N: Integer", "", "  transitions on St {",
                "    Pay(n: Integer)", "      check n != 7 rejects Kind.Bad"]);
            if (again)
                lines.Add("      check n != 8 rejects Kind.Bad");
            lines.Add("      with { N: n }");
            if (legal)
            {
                lines.AddRange(["", "    verify \"pay\" {"]);
                Row($"      Pay({Box("Draft")}, 1, 5) is {{ St: Phase.Paid, N: 5 }}", VerificationState.Verified);
                Row($"      Pay({Box("Paid")}, 1, 5) rejects NotAllowed", VerificationState.Verified);
                if (valueSpelled is not null)
                {
                    Row($"      Pay({Box("Draft")}, 1, 7) rejects {valueSpelled}.Worse", VerificationState.Verified);
                    Row($"      Pay({Box("Draft")}, 1, 7) rejects {valueSpelled}.Bad", VerificationState.Failed);
                    Row($"      Pay({Box("Draft")}, 1, 7) rejects Other.Bad", VerificationState.Failed);
                }
                if (staticCheck is not null)
                    Row($"      Pay({Box("Draft")}, 8, 5) rejects {staticCheck}", VerificationState.Verified);
                if (again && valueSpelled is not null)
                    Row($"      Pay({Box("Draft")}, 1, 8) rejects {valueSpelled}.Worse", VerificationState.Verified);
                lines.Add("    }");
            }
            lines.AddRange(["  }", "}"]);
        }
        else
        {
            var box = $"Box {{ Kind: {holder}, N: 0 }}";
            var second = again ? "Kind.Bad" : staticCheck;
            lines.AddRange(["shape Box {", "  Kind: Holder", "  N: Integer", "", "  transitions {",
                $"    init {{ Kind: {holder}, N: 0 }}", ""]);
            if (cell.Position == "check")
            {
                lines.Add("    Go(n: Integer): _ => with { N: n }");
                lines.Add("      check n != 7 rejects Kind.Bad");
                if (second is not null)
                    lines.Add($"      check n != 8 rejects {second}");
            }
            else
            {
                lines.AddRange(["    Go(n: Integer) {", "      _ => with { N: n } when n != 7"]);
                if (second is not null)
                    lines.Add($"        check n != 8 rejects {second}");
                lines.AddRange(["      otherwise rejects Kind.Bad", "    }"]);
            }
            if (legal)
            {
                lines.AddRange(["", "    verify \"go\" {"]);
                Row($"      Go({box}, 1) is {{ N: 1 }}", VerificationState.Verified);
                if (valueSpelled is not null)
                {
                    Row($"      Go({box}, 7) rejects {valueSpelled}.Worse", VerificationState.Verified);
                    Row($"      Go({box}, 7) rejects {valueSpelled}.Bad", VerificationState.Failed);
                    Row($"      Go({box}, 7) rejects Other.Bad", VerificationState.Failed);
                }
                if (staticCheck is not null)
                    Row($"      Go({box}, 8) rejects {staticCheck}", VerificationState.Verified);
                if (again && valueSpelled is not null)
                    Row($"      Go({box}, 8) rejects {valueSpelled}.Worse", VerificationState.Verified);
                lines.Add("    }");
            }
            lines.AddRange(["  }", "}"]);
        }
        var files = new List<(string File, string Text)> { ($"{id}.trulic", string.Join("\n", lines) + "\n") };
        if (!local)
            files.Add(($"{id}.Lib.trulic", $"module {library}\n\n" + string.Join("\n\n", declarations) + "\n"));
        return new Source(cell, id, host, library, files, rows);
    }
}
