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
/// The first cube crosses where the value stands (an arrow's check, an
/// <c>otherwise</c>, a decorating block's clause) with the type of the held
/// member, where that type is declared (here, in a library imported by name,
/// or in a library that is imported only for the holder) and what else the
/// block rejects (nothing, the value's error, another error, the value
/// again). The second crosses what else is named like the field (an error,
/// a rejecting alias, a shape, an enum, nothing) with the held type, the
/// position and the depth of the path (D38: the field head decides). The
/// expected outcome is derived from the axes: a value of a built-in error is
/// TRULIC2059, any other value that is no declared error TRULIC2103, two
/// errors TRULIC2056; every other cell analyses clean, compiles and runs.
/// Each legal cell holds a member other than the written <c>Bad</c>, so a
/// channel or a row that read the spelling would fail. Three cells are left
/// out of the first cube, each with its reason at <see cref="Excluded"/>. A
/// generic holder is no axis: a field <c>Holder&lt;Fault&gt;</c> is
/// TRULIC2052, so no transition reaches one. Parameter values, a union's
/// lent value and what the rule still refuses are the named theories below.
/// </para>
/// </summary>
public sealed class TransitionFieldValueGridTests
{
    private static readonly string[] Positions = ["check", "otherwise", "decorating"];
    private static readonly string[] Results = ["Integer", "Mood", "AliasInt", "Record", "Option<Fault>", "ExternFault", "Fault", "Alias", "Alias2", "Kind"];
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
    /// axes: 3 positions × 10 types × 3 identities × 4 contributions, less the
    /// 12 cells of the library's Kind imported by name, the 30 hidden cells
    /// whose static owner would name the hidden error, and the 3 cells whose
    /// static owner would name the shadowed local Kind. Each of the 5 types
    /// that is no error gives 11 TRULIC2103 cells in each position, the
    /// built-in ExternFault 11 TRULIC2059 cells, and those that reject the
    /// value twice give two refusals.</summary>
    [Fact]
    public void Population_IsComplete()
    {
        var cells = Cells().Select(row => new Cell((string)row[0], (string)row[1], (string)row[2], (string)row[3])).ToList();
        Assert.Equal(315, cells.Count);
        Assert.Equal(84, cells.Count(cell => Expected(cell).Count == 0));
        Assert.Equal(165, cells.Count(cell => Expected(cell) is [var first, ..] && first.StartsWith("TRULIC2103", StringComparison.Ordinal)));
        Assert.Equal(33, cells.Count(cell => Expected(cell) is [var first, ..] && first.StartsWith("TRULIC2059", StringComparison.Ordinal)));
        Assert.Equal(33, cells.Count(cell => Expected(cell) is [var first] && first.StartsWith("TRULIC2056", StringComparison.Ordinal)));
        Assert.Equal(54, cells.Count(cell => Expected(cell).Count == 2));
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
        var assembly = Compile(trees, "TransitionFieldValue_");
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

    private static readonly string[] HeadOwners = ["error", "rejecting alias", "shape", "enum", "absent"];
    private static readonly string[] HeldTypes = ["Integer", "Mood", "AliasInt", "Record", "Option<Fault>", "ExternFault", "Fault", "Alias", "Alias2"];

    public static TheoryData<string, string, string, int> HeadCells()
    {
        var data = new TheoryData<string, string, string, int>();
        foreach (var owner in HeadOwners)
            foreach (var held in HeldTypes)
                foreach (var position in new[] { "check", "otherwise" })
                    foreach (var depth in new[] { 1, 2 })
                        data.Add(owner, held, position, depth);
        return data;
    }

    /// <summary>The head-owner population, counted by hand: 5 owners × 9 held
    /// types × 2 positions × 2 depths; the 3 error types are legal, the 5 other
    /// types TRULIC2103 and ExternFault TRULIC2059, whatever the owner.</summary>
    [Fact]
    public void HeadPopulation_IsComplete()
    {
        var cells = HeadCells().Select(row => ((string)row[0], (string)row[1], (string)row[2], (int)row[3])).ToList();
        Assert.Equal(180, cells.Count);
        Assert.Equal(60, cells.Count(cell => HeadExpected(cell.Item2, cell.Item4) is null));
        Assert.Equal(100, cells.Count(cell => HeadExpected(cell.Item2, cell.Item4)?.StartsWith("TRULIC2103", StringComparison.Ordinal) == true));
        Assert.Equal(20, cells.Count(cell => HeadExpected(cell.Item2, cell.Item4)?.StartsWith("TRULIC2059", StringComparison.Ordinal) == true));
    }

    /// <summary>
    /// D38: a rejection head that names a field is the field, whatever else
    /// shares its name. Beside a field <c>Kind</c> whose holder's member
    /// holds the held type, one member deep (<c>Kind.Bad</c>) or two
    /// (<c>Kind.Inner.Bad</c>), an <c>error Kind</c>, a rejecting
    /// <c>type Kind</c>, a <c>shape Kind</c>, an <c>enum Kind</c> or no
    /// <c>Kind</c> at all change nothing: the held type alone decides the
    /// outcome, so an unused declaration cannot turn a refused module legal.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeadCells))]
    public void AFieldHead_IsTheFieldWhateverSharesItsName(string owner, string held, string position, int depth)
    {
        var (source, _) = HeadSource(owner, held, position, depth, legal: false);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal(HeadExpected(held, depth) is { } expected ? [expected] : [], errors);
    }

    /// <summary>Every legal head cell, compiled together and run: the value's
    /// member verifies, and a row that names the written member fails.</summary>
    [Fact]
    public void EveryLegalHeadCell_CompilesAndRunsItsRows()
    {
        var cells = HeadCells().Select(row => ((string)row[0], (string)row[1], (string)row[2], (int)row[3]))
            .Where(cell => HeadExpected(cell.Item2, cell.Item4) is null).ToList();
        var sources = cells.Select((cell, index) =>
        {
            var (text, rows) = HeadSource(cell.Item1, cell.Item2, cell.Item3, cell.Item4, legal: true, index + 1);
            return (Id: $"H{index + 1}", Text: text, Rows: rows);
        }).ToList();
        var trees = new List<SyntaxTree>();
        foreach (var source in sources)
        {
            var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(source.Text)]).Modules;
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(modules, [$"{source.Id}.trulic"], config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{source.Id}/{hint}"));
        }
        var rows = CompileAndRun(trees, "TransitionFieldHead_");
        foreach (var source in sources)
            Assert.Equal(
                source.Rows.OrderBy(r => r.Key).Select(r => $"{source.Id}@{r.Key} {r.Value}"),
                rows[source.Id].OrderBy(r => r.Key).Select(r => $"{source.Id}@{r.Key} {r.Value}"));
    }

    private static string? HeadExpected(string held, int depth)
    {
        var written = depth == 1 ? "Kind.Bad" : "Kind.Inner.Bad";
        return held switch
        {
            "Fault" or "Alias" or "Alias2" => null,
            "ExternFault" => $"TRULIC2059 Rejection '{written}' in transition 'Go' reads its field 'Kind', a value of the built-in "
                + "error 'ExternFault'; a transition rejects with a declared error.",
            _ => $"TRULIC2103 Rejection '{written}' in transition 'Go' reads its field 'Kind', a value of type '{held}', "
                + "which is not a declared error; a transition rejects with a declared error.",
        };
    }

    private static (string Text, Dictionary<int, VerificationState> Rows) HeadSource(
        string owner, string held, string position, int depth, bool legal, int index = 0)
    {
        var member = held switch
        {
            "Integer" or "AliasInt" => "3",
            "Mood" => "Mood.Calm",
            "Record" => "Record { N: 1 }",
            "Option<Fault>" => "Some(Fault.Worse)",
            "ExternFault" => "ExternFault.Unexpected { Extern: \"e\", ExceptionType: \"t\", Detail: \"d\" }",
            _ => "Fault.Worse",
        };
        var holder = depth == 1 ? $"Holder {{ Bad: {member} }}" : $"Outer {{ Inner: Holder {{ Bad: {member} }} }}";
        var written = depth == 1 ? "Kind.Bad" : "Kind.Inner.Bad";
        var lines = new List<string> { $"module P.Head{index}", "" };
        var rows = new Dictionary<int, VerificationState>();
        lines.AddRange(owner switch
        {
            "error" => ["error Kind {", "  Bad", "}", ""],
            "rejecting alias" => ["type Kind: Integer", "  check value > 0 rejects Low", "  verify \"k\" {", "    (1) == 1",
                "    (0) rejects Low", "  }", ""],
            "shape" => ["shape Kind {", "  X: Integer", "}", ""],
            "enum" => ["enum Kind { A, B }", ""],
            _ => [],
        });
        // The rejecting alias's own rows run beside the block's.
        if (owner == "rejecting alias")
        {
            rows[lines.IndexOf("    (1) == 1") + 1] = VerificationState.Verified;
            rows[lines.IndexOf("    (0) rejects Low") + 1] = VerificationState.Verified;
        }
        lines.AddRange(["error Fault {", "  Bad", "  Worse", "}", "", "union Mood {", "  Calm", "}", "",
            "type Alias: Fault", "", "type Alias2: Alias", "", "type AliasInt: Integer", "",
            "shape Record {", "  N: Integer", "}", "", "shape Holder {", $"  Bad: {held}", "}", "",
            "shape Outer {", "  Inner: Holder", "}", "",
            "shape Box {", $"  Kind: {(depth == 1 ? "Holder" : "Outer")}", "  N: Integer", "", "  transitions {",
            $"    init {{ Kind: {holder}, N: 0 }}", ""]);
        if (position == "check")
            lines.AddRange(["    Go(n: Integer): _ => with { N: n }", $"      check n != 7 rejects {written}"]);
        else
            lines.AddRange(["    Go(n: Integer) {", "      _ => with { N: n } when n != 7", $"      otherwise rejects {written}", "    }"]);
        if (legal)
        {
            var box = $"Box {{ Kind: {holder}, N: 0 }}";
            lines.AddRange(["", "    verify \"go\" {"]);
            void Row(string text, VerificationState state)
            {
                lines.Add(text);
                rows[lines.Count] = state;
            }
            Row($"      Go({box}, 1) is {{ N: 1 }}", VerificationState.Verified);
            Row($"      Go({box}, 7) rejects Fault.Worse", VerificationState.Verified);
            Row($"      Go({box}, 7) rejects Fault.Bad", VerificationState.Failed);
            lines.Add("    }");
        }
        lines.AddRange(["  }", "}", ""]);
        return (string.Join("\n", lines), rows);
    }

    /// <summary>Compiles <paramref name="trees"/> and runs every row, by the
    /// file name of the module each row stands in.</summary>
    private static Dictionary<string, Dictionary<int, VerificationState>> CompileAndRun(List<SyntaxTree> trees, string name)
    {
        var compilation = RoslynReferences.CreateCompilation(trees);
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)
            .Select(d => $"{d.Location.SourceTree?.FilePath}{d.Location.GetLineSpan().StartLinePosition}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")));
        return RoslynReferences.RunInCollectible(stream, assembly =>
            VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
                .Where(r => r.Claim == ModuleVcClaim.None)
                .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
                .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Line, r => r.State)));
    }

    private static Assembly Compile(IEnumerable<SyntaxTree> trees, string name)
    {
        _ = name;
        var compilation = RoslynReferences.CreateCompilation(trees);
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)
            .Select(d => $"{d.Location.SourceTree?.FilePath}{d.Location.GetLineSpan().StartLinePosition}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")));
        return Assembly.Load(stream.ToArray());
    }

    /// <summary>
    /// What D38 still refuses as written, beside a field <c>Kind</c> whose
    /// holder's member holds a <c>Fault</c>. A doubled application calls the
    /// field's member, which the member-call rule refuses (TRULIC2002). An
    /// owner nothing declares, behind a qualifier, is TRULIC2001 once. A row
    /// has no field in scope, so its <c>rejects Kind.Bad</c> names a type
    /// nothing declares: TRULIC2001 at the row alone, while the transition's
    /// own value rejection is legal.
    /// </summary>
    [Theory]
    [InlineData("doubled application", "Kind.Bad(1)(2)", "TRULIC2002 Member call 'Bad' is not a Trulic intrinsic or a known function")]
    [InlineData("unknown qualified owner", "Nope.Kind.Bad",
        "TRULIC2001 Rejection 'Nope.Kind.Bad' in transition 'Go' names 'Nope.Kind', which is not a declared error type.")]
    [InlineData("row naming the field", "Kind.Bad",
        "TRULIC2001 Verify row rejects 'Kind.Bad', but 'Kind' is not a declared error type; 'Box' transitions rejects 'Fault'.")]
    public void WhatTheValueRuleLeavesRefused_IsRefusedOnce(string head, string written, string expected)
    {
        var source = string.Join("\n", [
            "module P.Head", "",
            "error Fault {", "  Bad", "  Worse", "}", "",
            "shape Holder {", "  Bad: Fault", "}", "",
            "shape Box {", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            "    init { Kind: Holder { Bad: Fault.Worse }, N: 0 }", "",
            "    Go(n: Integer) {", "      _ => with { N: n } when n != 7", $"      otherwise rejects {written}", "    }", "",
            "    verify \"go\" {",
            head == "row naming the field" ? "      Go(Box { Kind: Holder { Bad: Fault.Worse }, N: 0 }, 7) rejects Kind.Bad" : "",
            "    }", "  }", "}", ""]);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal([expected], errors);
    }

    /// <summary>
    /// A parameter's value is judged as a field's is, written as its member
    /// (<c>rejects k.Bad</c> over <c>k: Holder</c>) or bare (<c>rejects why</c>
    /// over <c>why</c> of the type, O-R6): a declared error, through an alias
    /// chain, is the block's error and runs; a built-in error is TRULIC2059;
    /// any other type is TRULIC2103 at the rejection.
    /// </summary>
    [Theory]
    [InlineData("member", "Integer", "3")]
    [InlineData("member", "Mood", "Mood.Calm")]
    [InlineData("member", "AliasInt", "3")]
    [InlineData("member", "ExternFault", "ExternFault.Unexpected { Extern: \"e\", ExceptionType: \"t\", Detail: \"d\" }")]
    [InlineData("member", "Fault", "Fault.Worse")]
    [InlineData("member", "Alias", "Fault.Worse")]
    [InlineData("member", "Alias2", "Fault.Worse")]
    [InlineData("bare", "Integer", "3")]
    [InlineData("bare", "Mood", "Mood.Calm")]
    [InlineData("bare", "ExternFault", "ExternFault.Unexpected { Extern: \"e\", ExceptionType: \"t\", Detail: \"d\" }")]
    [InlineData("bare", "Fault", "Fault.Worse")]
    [InlineData("bare", "Alias", "Fault.Worse")]
    [InlineData("bare", "Alias2", "Fault.Worse")]
    public void AParameterValue_IsJudgedByItsType(string form, string type, string held)
    {
        var error = type is "Fault" or "Alias" or "Alias2";
        var (parameter, written, argument) = form == "member"
            ? ("k: Holder", "k.Bad", $"Holder {{ Bad: {held} }}")
            : ($"why: {type}", "why", held);
        var lines = new List<string>
        {
            "module P.Param", "", "error Fault {", "  Bad", "  Worse", "}", "", "union Mood {", "  Calm", "}", "",
            "type Alias: Fault", "", "type Alias2: Alias", "", "type AliasInt: Integer", "",
            "shape Holder {", $"  Bad: {type}", "}", "", "shape Box {", "  N: Integer", "", "  transitions {", "    init { N: 0 }", "",
            $"    Go(n: Integer, {parameter}) {{", "      _ => with { N: n } when n != 7", $"      otherwise rejects {written}", "    }", "",
            "    verify \"go\" {",
        };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        if (error)
        {
            Row($"      Go(Box {{ N: 0 }}, 1, {argument}) is {{ N: 1 }}", VerificationState.Verified);
            Row($"      Go(Box {{ N: 0 }}, 7, {argument}) rejects Fault.Worse", VerificationState.Verified);
            Row($"      Go(Box {{ N: 0 }}, 7, {argument}) rejects Fault.Bad", VerificationState.Failed);
        }
        lines.AddRange(["    }", "  }", "}", ""]);
        var source = string.Join("\n", lines);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        var at = lines.IndexOf($"      otherwise rejects {written}") + 1;
        Assert.Equal(
            error ? []
            : type == "ExternFault"
                ? [$"TRULIC2059@{at} Rejection '{written}' in transition 'Go' reads a value of the built-in error 'ExternFault'; "
                    + "a transition rejects with a declared error."]
                : [$"TRULIC2103@{at} Rejection '{written}' in transition 'Go' reads a value "
                    + $"of type '{type}', which is not a declared error; a transition rejects with a declared error."],
            errors);
        if (!error)
            return;
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Param.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var ran = CompileAndRun(trees, "TransitionParameterValue_");
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            ran["Param"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>
    /// A union's block that rejects with a parameter's value lends a
    /// decorating block the declared error the value's type is, judged in the
    /// union's module (O-R2): with no decoration, an empty decorating block,
    /// or a clause of that error, it compiles and passes the union's
    /// rejection on; a clause of another error is TRULIC2056.
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("empty")]
    [InlineData("same")]
    [InlineData("other")]
    public void AUnionValueRejection_IsLentByItsError(string decoration)
    {
        var lines = new List<string>
        {
            "module P.Lend", "", "error Fault {", "  Bad", "  Worse", "}", "", "error Other {", "  Bad", "}", "",
            "shape Holder {", "  Bad: Fault", "}", "",
            "union Phase {", "  Draft", "  Paid", "", "  transitions {", "    init Draft",
            "    Pay(k: Holder, at: Integer): Draft => Paid", "      check at > 0 rejects k.Bad", "",
            "    verify \"u\" {",
        };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        const string holder = "Holder { Bad: Fault.Worse }";
        Row($"      Pay(Draft, {holder}, 1) is Paid", VerificationState.Verified);
        Row($"      Pay(Draft, {holder}, 0) rejects Fault.Worse", VerificationState.Verified);
        lines.AddRange(["    }", "  }", "}", ""]);
        var clause = decoration switch
        {
            "same" => "Fault.Bad",
            "other" => "Other.Bad",
            _ => null,
        };
        if (decoration != "none")
        {
            lines.AddRange(["shape Order {", "  St: Phase", "  Paid: Integer", "", "  transitions on St {"]);
            if (decoration != "empty")
                lines.AddRange(["    Pay(amount: Integer)", $"      check amount != 7 rejects {clause}", "      with { Paid: amount }"]);
            if (decoration != "other")
            {
                const string order = "Order { St: Phase.Draft, Paid: 0 }";
                lines.AddRange(["", "    verify \"o\" {"]);
                if (decoration == "empty")
                {
                    Row($"      Pay({order}, {holder}, 1) is {{ St: Phase.Paid }}", VerificationState.Verified);
                    Row($"      Pay({order}, {holder}, 0) rejects Fault.Worse", VerificationState.Verified);
                }
                else
                {
                    Row($"      Pay({order}, {holder}, 1, 5) is {{ St: Phase.Paid, Paid: 5 }}", VerificationState.Verified);
                    Row($"      Pay({order}, {holder}, 0, 5) rejects Fault.Worse", VerificationState.Verified);
                    Row($"      Pay({order}, {holder}, 1, 7) rejects Fault.Bad", VerificationState.Verified);
                }
                lines.Add("    }");
            }
            lines.AddRange(["  }", "}", ""]);
        }
        var source = string.Join("\n", lines);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        if (decoration == "other")
        {
            Assert.Equal(
                [$"TRULIC2056@{lines.IndexOf("      check amount != 7 rejects Other.Bad") + 1} the `transitions on St` block of shape "
                    + "'Order' rejects Other, but union 'Phase' rejects Fault in the transitions the block takes over; a transition "
                    + "block rejects a single error union, so its helpers share one typed error channel"],
                errors);
            return;
        }
        Assert.Empty(errors);
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Lend.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var ran = CompileAndRun(trees, "TransitionUnionValue_");
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            ran["Lend"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>
    /// A union in one module whose block rejects with a parameter's value lends
    /// the declared error its type is (P.C's <c>Fault</c>) to a decorating
    /// shape in another module (O-R9, D42). The decorator owes no import of
    /// it: the generated code spells it from its module (none; a clause that
    /// rejects with a field value of the same error). A type of its name in
    /// the decorator (a private or a public error, a shape, an enum) would
    /// read as it, so it is TRULIC2001 at the block, as it is for a static
    /// lend (the two static rows). A type of its name the decorator imports
    /// (P.D's <c>shape Fault</c> through <c>import P.D</c>) is refused the
    /// same way, and the help names where it comes from (O-R15). A private
    /// namesake there never enters the decorator's scope, as an import reads
    /// it, so it holds no name, for either lend (O5-S6); its import stands
    /// before the one of P.C, so a lookup that took the first namesake would
    /// find it. The value lend then compiles and runs. The static lend's
    /// generated code spells the error bare, which C# reads as P.D's private
    /// shape (plan item AZ), so that cell stops at a clean analysis.
    /// </summary>
    [Theory]
    [InlineData("value", "none")]
    [InlineData("value", "clause")]
    [InlineData("value", "private error")]
    [InlineData("value", "public error")]
    [InlineData("value", "shape")]
    [InlineData("value", "enum")]
    [InlineData("value", "imported shape")]
    [InlineData("value", "private imported shape")]
    [InlineData("static", "shape")]
    [InlineData("static", "public error")]
    [InlineData("static", "imported shape")]
    [InlineData("static", "private imported shape")]
    public void AUnionLend_AcrossModules_FollowsOneCollisionRule(string lend, string decorator)
    {
        const string library = "module P.C\n\nerror Fault {\n  Bad\n  Worse\n}\n\nshape Holder {\n  Bad: Fault\n}\n";
        var written = lend == "value" ? "k.Bad" : "Fault.Bad";
        var rejected = lend == "value" ? "Fault.Worse" : "Fault.Bad";
        var union = string.Join("\n", [
            "module P.A", "", "import P.C", "", "union Phase {", "  Draft", "  Paid", "", "  transitions {", "    init Draft",
            "    Pay(k: Holder, at: Integer) {", "      Draft => Paid when at > 0", $"      otherwise rejects {written}", "    }", "",
            "    verify \"u\" {", "      Pay(Draft, Holder { Bad: Fault.Worse }, 1) is Paid",
            $"      Pay(Draft, Holder {{ Bad: Fault.Worse }}, 0) rejects {rejected}", "    }", "  }", "}", ""]);
        var own = decorator switch
        {
            "private error" => "private error Fault {\n  X\n}\n",
            "public error" => "error Fault {\n  X\n}\n",
            "shape" => "shape Fault {\n  X: Integer\n}\n",
            "enum" => "enum Fault { A, B }\n",
            _ => "",
        };
        const string order = "Order { St: Phase.Draft, H: Holder { Bad: Cx.Fault.Bad }, Paid: 0 }";
        const string holder = "Holder { Bad: Cx.Fault.Worse }";
        var hidden = decorator == "private imported shape";
        var lines = new List<string>
        {
            "module P.B", "", "import P.A { Phase }", hidden ? "import P.D" : "",
            decorator == "clause" ? "import P.C as Cx" : hidden && lend == "static" ? "import P.C as Cx { Holder, Fault }" : "import P.C as Cx { Holder }",
            decorator == "imported shape" ? "import P.D" : "", "", own,
            "shape Order {", "  St: Phase", "  H: Holder", "  Paid: Integer", "", "  transitions on St {",
        };
        if (decorator == "clause")
            lines.AddRange(["    Pay(amount: Integer)", "      check amount != 7 rejects H.Bad", "      with { Paid: amount }", ""]);
        lines.Add("    verify \"o\" {");
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text)
        {
            lines.Add(text);
            rows[lines.Count] = VerificationState.Verified;
        }
        if (decorator == "clause")
        {
            Row($"      Pay({order}, {holder}, 1, 5) is {{ St: Phase.Paid, Paid: 5 }}");
            Row($"      Pay({order}, {holder}, 0, 5) rejects Cx.Fault.Worse");
            Row($"      Pay({order}, {holder}, 1, 7) rejects Cx.Fault.Bad");
        }
        else
            Row($"      Pay({order}, {holder}, 1) is {{ St: Phase.Paid }}");
        lines.AddRange(["    }", "  }", "}", ""]);
        var decorating = string.Join("\n", lines);
        List<string> sources = [library, union, decorating];
        if (decorator == "imported shape")
            sources.Add(string.Join("\n", ["module P.D", "", "shape Fault {", "  X: Integer", "}", ""]));
        if (hidden)
            sources.Add(string.Join("\n", ["module P.D", "", "private shape Fault {", "  X: Integer", "}", "", "shape Keep {", "  X: Integer", "}", ""]));
        var analysed = SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message} | {d.Help}").ToList();
        if (decorator is not ("none" or "clause" or "private imported shape"))
        {
            var from = decorator == "imported shape" ? "P.D" : "P.B";
            var help = lend == "static" ? "import it: `import P.C { Fault }`"
                : from == "P.B" ? "rename the 'Fault' module 'P.B' declares"
                : "import only the names you use from 'P.D', leaving out 'Fault'";
            Assert.Equal(
                [$"TRULIC2001 the `transitions on St` block of shape 'Order' takes over transition 'Pay' of union 'Phase', whose "
                    + $"`rejects {written}` {(lend == "value" ? "rejects with" : "names")} 'Fault' of module 'P.C'; in module 'P.B' "
                    + $"'Fault' is the one module '{from}' declares | {help}"],
                errors);
            return;
        }
        Assert.Empty(errors);
        if (hidden && lend == "static")
            return;
        var trees = CodeGenPipeline.EmitProject(
                analysed.Modules, hidden ? ["C.trulic", "A.trulic", "B.trulic", "D.trulic"] : ["C.trulic", "A.trulic", "B.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var ran = CompileAndRun(trees, "TransitionUnionLendAcross_");
        Assert.Equal(["2 Verified"], ran["A"].Values.GroupBy(v => v).Select(g => $"{g.Count()} {g.Key}"));
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            ran["B"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>
    /// A decorating clause that rejects with another module's error of the
    /// lent error's name (O-R12): neither is a name the decorator writes, so
    /// the TRULIC2056 message spells each from its module and the two read
    /// apart.
    /// </summary>
    [Fact]
    public void TwoErrorsOfOneName_ReadApartInTheDecoratingMessage()
    {
        var modules = new[]
        {
            "module P.C\n\nerror Fault {\n  Bad\n  Worse\n}\n\nshape Holder {\n  Bad: Fault\n}\n",
            "module P.D\n\nerror Fault {\n  X\n}\n\nshape Box2 {\n  Bad: Fault\n}\n",
            string.Join("\n", [
                "module P.A", "", "import P.C", "", "union Phase {", "  Draft", "  Paid", "", "  transitions {", "    init Draft",
                "    Pay(k: Holder, at: Integer): Draft => Paid", "      check at > 0 rejects k.Bad", "  }", "}", ""]),
            string.Join("\n", [
                "module P.B", "", "import P.A { Phase }", "import P.C as Cx { Holder }", "import P.D as Dy { Box2 }", "",
                "shape Order {", "  St: Phase", "  H: Box2", "  Paid: Integer", "", "  transitions on St {",
                "    Pay(amount: Integer)", "      check amount != 7 rejects H.Bad", "      with { Paid: amount }", "  }", "}", ""]),
        };
        var errors = SemanticAnalyzer.Analyze(modules.Select(TrulicParser.Parse).ToList()).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal(
            ["TRULIC2056 the `transitions on St` block of shape 'Order' rejects P.D.Fault, but union 'Phase' rejects P.C.Fault "
                + "in the transitions the block takes over; a transition block rejects a single error union, so its helpers "
                + "share one typed error channel"],
            errors);
    }

    /// <summary>
    /// A field itself is a value (O-R11): <c>otherwise rejects Err</c> over
    /// <c>Err: Fault</c> rejects with the <c>Fault</c> it holds and runs; over
    /// <c>Err: Integer</c> it is TRULIC2103.
    /// </summary>
    [Theory]
    [InlineData("Fault", "Fault.Worse")]
    [InlineData("Integer", "3")]
    public void AFieldItself_IsJudgedByItsType(string type, string held)
    {
        var lines = new List<string>
        {
            "module P.Bare", "", "error Fault {", "  Bad", "  Worse", "}", "",
            "shape Box {", $"  Err: {type}", "  N: Integer", "", "  transitions {", $"    init {{ Err: {held}, N: 0 }}", "",
            "    Go(n: Integer) {", "      _ => with { N: n } when n != 7", "      otherwise rejects Err", "    }", "",
            "    verify \"go\" {",
        };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        var legal = type == "Fault";
        if (legal)
        {
            Row($"      Go(Box {{ Err: {held}, N: 0 }}, 1) is {{ N: 1 }}", VerificationState.Verified);
            Row($"      Go(Box {{ Err: {held}, N: 0 }}, 7) rejects Fault.Worse", VerificationState.Verified);
            Row($"      Go(Box {{ Err: {held}, N: 0 }}, 7) rejects Fault.Bad", VerificationState.Failed);
        }
        lines.AddRange(["    }", "  }", "}", ""]);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(string.Join("\n", lines))]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        if (!legal)
        {
            Assert.Equal(
                ["TRULIC2103 Rejection 'Err' in transition 'Go' reads its field 'Err', a value of type 'Integer', which is not a "
                    + "declared error; a transition rejects with a declared error."],
                errors);
            return;
        }
        Assert.Empty(errors);
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Bare.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var ran = CompileAndRun(trees, "TransitionBareField_");
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            ran["Bare"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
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
        var assembly = Compile(trees, "TransitionFieldValueImport_");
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

    /// <summary>
    /// A block whose error its module does not import by name (O5-S1), run
    /// as <c>trulic compile</c> runs it, so the rows the verification tier
    /// owes are met. The generated code needs no import. The check's
    /// rejection is owed a row (TRULIC3005 with none). A row that names the
    /// error (<c>Fault.Worse</c>, <c>L.Fault.Worse</c>) needs it in scope, and
    /// its refusal spells the block's error from its module and names the
    /// import. A bare member (<c>Worse</c>) is read in the block's error and
    /// needs none, and an imported name builds too. A check the arrow owes
    /// (TRULIC3020) is remedied with the name the import brings in. A
    /// decorating shape owes none of the union's rejections, so it builds
    /// without the import.
    /// <para>
    /// Where another type holds the error's name in the module (O5-S3: a
    /// <c>shape Fault</c> it declares, or one <c>import P.D</c> brings in),
    /// importing the error is TRULIC2003, so the row's help and the arrow's
    /// remedy first free the name. The arrow may instead reject with the
    /// value the block reads, which needs no name. Each remedy is applied in
    /// its own cell, and the module then builds.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("no row")]
    [InlineData("named row")]
    [InlineData("qualified row")]
    [InlineData("bare row")]
    [InlineData("imported row")]
    [InlineData("landing")]
    [InlineData("collision row")]
    [InlineData("held row")]
    [InlineData("collision landing")]
    [InlineData("collision renamed")]
    [InlineData("collision value")]
    [InlineData("held landing")]
    [InlineData("private row")]
    [InlineData("private landing")]
    [InlineData("private value")]
    [InlineData("decorating")]
    public void AnErrorTheImportLeavesOut_IsOwedRowsItsModuleCanWrite(string cell)
    {
        const string library = """
            module P.L

            error Fault {
              Bad
              Worse
            }

            shape Holder {
              Bad: Fault
            }

            pure MakeHolder(): Holder
              verify "make" {
                () is { Bad: Fault.Worse }
              }
            {
              return Holder { Bad: Fault.Worse };
            }

            """;
        var files = new List<(string File, string Text)> { ("L.trulic", library) };
        var invariantLine = 0;
        if (cell == "decorating")
        {
            files.Add(("A.trulic", string.Join("\n", [
                "module P.A", "", "import P.L { Holder, MakeHolder, Fault }", "", "union Phase {", "  Draft", "  Paid", "",
                "  transitions {", "    init Draft", "", "    Pay(h: Holder, at: Integer): Draft => Paid", "      check at > 0 rejects h.Bad", "",
                "    verify \"u\" {", "      Pay(Draft, MakeHolder(), 1) is Paid", "      Pay(Draft, MakeHolder(), 0) rejects Fault.Worse",
                "    }", "  }", "}", ""])));
            files.Add(("S.trulic", string.Join("\n", [
                "module P.S", "", "import P.A { Phase }", "import P.L as L { Holder, MakeHolder }", "",
                "shape Order {", "  St: Phase", "  Paid: Integer", "", "  transitions on St {",
                "    verify \"o\" {", "      Pay(Order { St: Phase.Draft, Paid: 0 }, MakeHolder(), 1) is { St: Phase.Paid }",
                "    }", "  }", "}", ""])));
        }
        else
        {
            var row = cell switch
            {
                "named row" or "imported row" or "collision row" or "held row" or "private row" => "Fault.Worse",
                "qualified row" => "L.Fault.Worse",
                "bare row" or "landing" or "collision landing" or "collision renamed" or "collision value" or "held landing"
                    or "private landing" or "private value" => "Worse",
                _ => null,
            };
            // An invariant the arrow may break (TRULIC3020), and where a
            // remedy is applied, the arrow's check and the rows it owes.
            var landing = cell is "landing" or "collision landing" or "collision renamed" or "collision value" or "held landing"
                or "private landing" or "private value";
            var applied = cell switch
            {
                "collision renamed" => "check n != 7 rejects Fault.Worse",
                "collision value" or "private value" => "check n != 7 rejects Kind.Bad",
                _ => null,
            };
            var lines = new List<string>
            {
                "module P.M", "", cell == "imported row" ? "import P.L as L { Holder, MakeHolder, Fault }" : "import P.L as L { Holder, MakeHolder }",
            };
            if (cell == "collision renamed")
                lines.Add("import P.L { Fault }");
            // P.D's `Fault` holds the name where it is public; a private one
            // never enters P.M's scope (O5-S5), so the name stays free.
            if (cell is "held row" or "held landing")
            {
                lines.Add("import P.D");
                files.Add(("D.trulic", "module P.D\n\nshape Fault {\n  X: Integer\n}\n"));
            }
            if (cell is "private row" or "private landing" or "private value")
            {
                lines.Add("import P.D");
                files.Add(("D.trulic", "module P.D\n\nprivate shape Fault {\n  X: Integer\n}\n\nshape Keep {\n  X: Integer\n}\n"));
            }
            lines.AddRange(["", "error Kind {", "  Bad", "}", ""]);
            if (cell is "collision row" or "collision landing" or "collision value")
                lines.AddRange(["shape Fault {", "  X: Integer", "}", ""]);
            if (cell == "collision renamed")
                lines.AddRange(["shape LocalFault {", "  X: Integer", "}", ""]);
            if (landing)
                lines.AddRange(["error Inv {", "  Low", "}", ""]);
            lines.AddRange(["shape Box {", "  Kind: Holder", "  N: Integer"]);
            if (landing)
            {
                lines.Add("  check N != 7 rejects Inv.Low");
                invariantLine = lines.Count;
            }
            lines.AddRange([
                "", "  transitions {", "    init { Kind: MakeHolder(), N: 0 }", "",
                "    Go(n: Integer): _ => with { N: n }", "      check n != 3 rejects Kind.Bad"]);
            if (applied is not null)
                lines.Add($"      {applied}");
            lines.AddRange(["", "    verify \"go\" {", "      Go(Box { Kind: MakeHolder(), N: 0 }, 1) is { N: 1 }"]);
            if (row is not null)
                lines.Add($"      Go(Box {{ Kind: MakeHolder(), N: 0 }}, 3) rejects {row}");
            if (applied is not null)
                lines.Add("      Go(Box { Kind: MakeHolder(), N: 0 }, 7) rejects Worse");
            lines.AddRange(["    }", "  }", "}", ""]);
            // The invariant's own refusal is owed a row, which a build of the
            // record meets.
            if (applied is not null)
                lines.AddRange([
                    "pure Build(n: Integer): Box rejects Inv", "  verify \"build\" {", "    (1) is { N: 1 }", "    (7) rejects Inv.Low", "  }",
                    "{", "  return Box { Kind: MakeHolder(), N: n };", "}", ""]);
            files.Add(("M.trulic", string.Join("\n", lines)));
        }

        var directory = Directory.CreateTempSubdirectory("trulic-hidden-error-");
        try
        {
            foreach (var (file, text) in files)
                File.WriteAllText(Path.Combine(directory.FullName, file), text);
            var run = VerifyRunner.Run(directory.FullName);
            var found = run.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Message} | {d.Help}")
                .Concat(run.Results.Where(r => r.State != VerificationState.Verified).Select(r => $"{r.State} {r.EntryName}: {r.Message}"))
                .ToList();
            const string import = "'Fault' is declared in 'P.L', and this module does not import it by name. A row that names "
                + "the block's error needs it in scope: `import P.L { Fault }`. A row that writes the member alone "
                + "(`rejects Worse`) is read in the block's error and needs no import.";
            const string owedRow = "TRULIC3005 P.M.Box.Go: Check outcome 0 is reached by no verify row. The verifier could not "
                + "name inputs a row can write that reach it, so no row is suggested | ";
            string Held(string holder, string freeIt) =>
                $"'Fault' in this module is the type {holder}, so a row cannot name the block's error 'P.L.Fault'. A row that "
                + "writes the member alone (`rejects Worse`) is read in the block's error and needs no import. To name the "
                + $"error, {freeIt}, then import it: `import P.L {{ Fault }}`.";
            // The invariant the arrow may break: its own refusal is owed a
            // row, and the arrow's update is TRULIC3020 with its remedies,
            // which the run's result repeats.
            IReadOnlyList<string> Landing(string checkIt)
            {
                const string broken = "`Go`'s `with { N: n }` may not be a valid Box: Z3 found that for n = 7, N = 0 it fails "
                    + "`N != 7` (Inv.Low).";
                var remedies = $"Remedies, in order: 1) guard the arrow with `when n != 7`; 2) check it on the arrow: {checkIt}.";
                return
                [
                    $"TRULIC3005 Box: the false side of check `N != 7` (line {invariantLine}) is reached by no verify row. The "
                        + "verifier could not name inputs a row can write that reach it, so no row is suggested | add a verify "
                        + "row whose path takes it, or a `verify … forall` claim that reaches it; a row of a function that calls "
                        + "`Box` counts too",
                    $"TRULIC3020 {broken} | {remedies}",
                    $"Failed vc.invariant.Box.Go.0.0: {broken}\n{remedies}",
                ];
            }
            IReadOnlyList<string> expected = cell switch
            {
                "no row" => [owedRow],
                "named row" or "private row" =>
                [
                    "TRULIC2001 Verify row rejects 'Fault.Worse', but 'Fault' is not a declared error type; "
                        + $"'Box' transitions rejects 'P.L.Fault'. | {import}",
                ],
                "qualified row" =>
                [
                    "TRULIC2001 Verify row rejects 'L.Fault.Worse', but 'L.Fault' is not a declared error type; "
                        + "'Box' transitions rejects 'P.L.Fault'. | 'L' does not bring 'Fault' into scope. "
                        + $"A qualifier reaches only the names its import brings in. {import}",
                ],
                "collision row" =>
                [
                    "TRULIC2001 Verify row rejects 'Fault.Worse', but 'Fault' is not a declared error type; "
                        + $"'Box' transitions rejects 'P.L.Fault'. | {Held("it declares", "rename the 'Fault' this module declares")}",
                ],
                "held row" =>
                [
                    "TRULIC2001 Verify row rejects 'Fault.Worse', but 'Fault' is not a declared error type; "
                        + $"'Box' transitions rejects 'P.L.Fault'. | "
                        + Held("module 'P.D' declares", "import only the names you use from 'P.D', leaving out 'Fault'"),
                ],
                "landing" or "private landing" => Landing(
                    "`check n != 7 rejects Fault.<Member>`, with a member of Fault, the error type the block rejects with, "
                    + "once this module imports it: `import P.L { Fault }`"),
                "held landing" => Landing(
                    "`check n != 7 rejects Fault.<Member>`, with a member of Fault, the error type the block rejects with, "
                    + "once this module imports only the names it uses from 'P.D', leaving out 'Fault', and imports it: "
                    + "`import P.L { Fault }`; or reject with the value the block reads, which needs no import: "
                    + "`check n != 7 rejects Kind.Bad`"),
                "collision landing" => Landing(
                    "`check n != 7 rejects Fault.<Member>`, with a member of Fault, the error type the block rejects with, "
                    + "once this module renames the 'Fault' it declares and imports it: `import P.L { Fault }`; or reject "
                    + "with the value the block reads, which needs no import: `check n != 7 rejects Kind.Bad`"),
                _ => [],
            };
            Assert.Equal(expected, found);
            if (expected.Count == 0)
                Assert.NotEmpty(run.Results);
        }
        finally { directory.Delete(recursive: true); }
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
            var refusal = cell.Result == "ExternFault"
                ? $"TRULIC2059 Rejection 'Kind.Bad' in transition '{entry}' reads its field 'Kind', a value of the built-in "
                    + "error 'ExternFault'; a transition rejects with a declared error."
                : $"TRULIC2103 Rejection 'Kind.Bad' in transition '{entry}' reads its field 'Kind', a value of type "
                    + $"'{cell.Result}', which is not a declared error; a transition rejects with a declared error.";
            return cell.Contribution == "again" ? [refusal, refusal] : [refusal];
        }
        if (StaticError(cell, host, library) is not { } other || other == value)
            return [];
        // The decorating message spells each error as the module writes it:
        // the hidden library's from its module (O-R12).
        if (cell.Position == "decorating")
            return [$"TRULIC2056 the `transitions on St` block of shape 'Box' rejects "
                + $"{(cell.Identity == "hidden" ? $"{value.Module}.{value.Name}" : value.Name)}, but union 'Phase' "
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
            "ExternFault" => "ExternFault.Unexpected { Extern: \"e\", ExceptionType: \"t\", Detail: \"d\" }",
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
