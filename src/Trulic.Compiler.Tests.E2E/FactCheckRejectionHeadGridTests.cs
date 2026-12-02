using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A fact's check reads its rejection head as a command's does (language
/// reference "Qualified names", §3.6.1 Facts rule 3): a head that names a
/// value rejects with that value, and the group's error is the one the
/// binder gives its first check (<see cref="TransitionRejections.FactError"/>),
/// through an alias chain and in the module that declares it.
/// <para>
/// The cube crosses the head's form (a field's member path, a path from the
/// fact's own binding, the field itself) and its depth with what else is
/// named like the field (an error, a rejecting alias, a shape, an enum,
/// nothing), the held type, and whether the facts stand in a plain block or
/// a decorating one. The expected outcome is derived from the held type
/// alone: a value of a built-in error is TRULIC2059, any other value that is
/// no declared error TRULIC2103, and every other cell analyses clean,
/// compiles and runs. Each legal cell holds a member other than the written
/// <c>Bad</c>, so a channel or a row that read the spelling would fail. The
/// field itself has no depth two, which would be the member form again
/// (<see cref="Excluded"/>). The group's channel against a second check, the
/// rows that name a member of it, its module and the reference index, a
/// payload field the head binds by position, and its visibility are the named
/// theories below.
/// </para>
/// </summary>
public sealed class FactCheckRejectionHeadGridTests
{
    private static readonly string[] Forms = ["field", "binding", "bare"];
    private static readonly string[] Owners = ["error", "rejecting alias", "shape", "enum", "absent"];
    private static readonly string[] HeldTypes = ["Integer", "Mood", "AliasInt", "Record", "Option<Fault>", "ExternFault", "Fault", "Alias", "Alias2"];
    private static readonly string[] Blocks = ["plain", "decorating"];

    private sealed record Cell(string Form, int Depth, string Owner, string Held, string Block);

    private static string? Excluded(string form, int depth) =>
        form == "bare" && depth == 2
            ? "the field itself one member deeper is the field's member path, the field form at depth one"
            : null;

    public static TheoryData<string, int, string, string, string> Cells()
    {
        var data = new TheoryData<string, int, string, string, string>();
        foreach (var form in Forms)
            foreach (var depth in new[] { 1, 2 })
                foreach (var owner in Owners)
                    foreach (var held in HeldTypes)
                        foreach (var block in Blocks)
                            if (Excluded(form, depth) is null)
                                data.Add(form, depth, owner, held, block);
        return data;
    }

    private static IEnumerable<Cell> AllCells() =>
        Cells().Select(row => new Cell((string)row[0], (int)row[1], (string)row[2], (string)row[3], (string)row[4]));

    /// <summary>The population, counted by hand: 3 forms × 2 depths, less the
    /// 1 bare form at depth two, × 5 owners × 9 held types × 2 blocks; the 3
    /// error types are legal, the 5 other types TRULIC2103 and ExternFault
    /// TRULIC2059, whatever the rest.</summary>
    [Fact]
    public void Population_IsComplete()
    {
        var cells = AllCells().ToList();
        Assert.Equal(450, cells.Count);
        Assert.Equal(150, cells.Count(cell => Expected(cell) is null));
        Assert.Equal(250, cells.Count(cell => Expected(cell)?.StartsWith("TRULIC2103", StringComparison.Ordinal) == true));
        Assert.Equal(50, cells.Count(cell => Expected(cell)?.StartsWith("TRULIC2059", StringComparison.Ordinal) == true));
    }

    /// <summary>
    /// Each cell's error list, and for a legal cell the error the binder
    /// gives the value and the group, read from the typed table: the
    /// declared <c>Fault</c> of the host module, whatever the spelling's
    /// head is also named.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void AFactHead_IsJudgedByTheValueItReads(string form, int depth, string owner, string held, string block)
    {
        var cell = new Cell(form, depth, owner, held, block);
        var (source, _) = SourceOf(cell, legal: false);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}").ToList();
        Assert.Equal(Expected(cell) is { } expected ? [expected] : [], errors);
        if (errors.Count > 0)
            return;
        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var host = set.Modules.Single();
        var analysis = set.For(host);
        var group = host.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Box").Transitions!.Handles.Single();
        var payload = TransitionRejections.FactPayloads(group).Single();
        Assert.True(TransitionRejections.ReadsAValue(payload, analysis.Typed));
        var error = Assert.IsType<VariantDomain>(TransitionRejections.FactError(group, analysis));
        Assert.Equal(("P.Fact", "Fault"), (error.DeclaringModule!, error.Name));
    }

    /// <summary>
    /// Every legal cell, compiled together and run. The value's rejection
    /// verifies, and a row that names the written member (<c>Bad</c>) fails,
    /// so a row cannot pass whatever arrives. <c>Apply</c>'s return type
    /// names the host's <c>Fault</c>; a fact with no payload is also applied
    /// directly, and the rejection it returns is the held member.
    /// </summary>
    [Fact]
    public void EveryLegalCell_CompilesAndRunsItsRows()
    {
        var cells = AllCells().Where(cell => Expected(cell) is null).ToList();
        var sources = cells.Select((cell, index) =>
        {
            var (text, rows) = SourceOf(cell, legal: true, index + 1);
            return (Id: $"F{index + 1}", Module: $"P.Fact{index + 1}", Cell: cell, Text: text, Rows: rows);
        }).ToList();
        var trees = new List<SyntaxTree>();
        foreach (var source in sources)
        {
            var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(source.Text)]);
            Assert.DoesNotContain(analysed.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
            foreach (var (hint, text) in CodeGenPipeline.EmitProject(analysed.Modules, [$"{source.Id}.trulic"], config: null))
                trees.Add(CSharpSyntaxTree.ParseText(text, path: $"{source.Id}/{hint}"));
        }
        var assembly = Compile(trees, "FactCheckHead_");
        var ran = Run(assembly);
        foreach (var source in sources)
        {
            Assert.Equal(
                source.Rows.OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell}@{r.Key} {r.Value}"),
                ran[source.Id].OrderBy(r => r.Key).Select(r => $"{source.Id} {source.Cell}@{r.Key} {r.Value}"));
            Assert.Equal($"{source.Module}.Fault", ApplyError(assembly, source.Module, out var rejected));
            if (source.Cell.Form == "binding")
                continue;
            Assert.NotNull(rejected);
            Assert.Equal("Worse", rejected.GetType().Name);
            Assert.Equal($"{source.Module}.Fault", rejected.GetType().BaseType!.FullName);
        }
    }

    /// <summary>
    /// The group's channel is the error of its first check, and every other
    /// check rejects into it (§3.6.1, Facts, rule 3). <c>Hit</c> rejects with
    /// the field's value (<c>Kind.Bad</c>, a <c>Fault</c>); <c>Tap</c> rejects
    /// with a static owner or the value again. A static check of the value's
    /// error is legal in either order and runs; another error is TRULIC3004
    /// at the check that leaves the channel, worded for a static member or a
    /// value. A check that reads a value may reject with any member of its
    /// error, so it leaves no member dead (TRULIC3003), while a group of
    /// static checks still does. A bare member no value binds names no
    /// error (TRULIC2095).
    /// </summary>
    [Theory]
    [InlineData("value alone", null, "Kind.Bad", true)]
    [InlineData("value then the same error", "Fault.Bad", "Kind.Bad", true)]
    [InlineData("the same error then value", "Fault.Bad", "Kind.Bad", false)]
    [InlineData("value twice", "Kind.Bad", "Kind.Bad", true)]
    [InlineData("value then another error", "Other.Bad", "Kind.Bad", true)]
    [InlineData("another error then value", "Other.Bad", "Kind.Bad", false)]
    [InlineData("static alone", null, "Fault.Bad", true)]
    [InlineData("a bare member", null, "Worse", true)]
    public void AGroupOfFacts_RejectsIntoTheErrorOfItsFirstCheck(string cell, string? tap, string hit, bool hitFirst)
    {
        var lines = new List<string>
        {
            "module P.Channel", "", "error Kind {", "  Bad", "}", "", "error Fault {", "  Bad", "  Worse", "}", "",
            "error Other {", "  Bad", "}", "", "shape Holder {", "  Bad: Fault", "}", "",
            "union Ev {", "  Hit", "  Tap", "}", "",
            "shape Box {", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            "    init { Kind: Holder { Bad: Fault.Worse }, N: 0 }", "", "    Ev {",
        };
        string[] hitLines = ["      Hit: _ => with { N: N + 1 }", $"        check N < 1 rejects {hit}"];
        string[] tapLines = tap is null
            ? ["      Tap: _ => unchanged"]
            : ["      Tap: _ => with { N: N + 1 }", $"        check N < 1 rejects {tap}"];
        lines.AddRange(hitFirst ? [.. hitLines, .. tapLines] : [.. tapLines, .. hitLines]);
        lines.Add("    }");
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        var legal = cell is "value alone" or "value then the same error" or "the same error then value" or "value twice";
        if (legal)
        {
            lines.AddRange(["", "    verify \"facts\" {"]);
            Row("      [Ev.Hit] is { N: 1 }", VerificationState.Verified);
            Row("      [Ev.Hit, Ev.Hit] rejects Fault.Worse", VerificationState.Verified);
            Row("      [Ev.Hit, Ev.Hit] rejects Fault.Bad", VerificationState.Failed);
            if (tap is not null)
                Row($"      [Ev.Tap, Ev.Tap] rejects {(tap == "Kind.Bad" ? "Fault.Worse" : tap)}", VerificationState.Verified);
            lines.Add("    }");
        }
        lines.AddRange(["  }", "}", ""]);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(string.Join("\n", lines))]);
        var reported = analysed.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error || d.Code == "TRULIC3003")
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        int At(string written) => lines.IndexOf($"        check N < 1 rejects {written}") + 1;
        const string Subject = "the facts of `Ev` in 'Box'";
        List<string> expected = cell switch
        {
            "value then another error" => [$"TRULIC3004@{At("Other.Bad")} Rejection 'Bad' is a variant of 'Other', not of 'Fault', in {Subject}"],
            "another error then value" => [$"TRULIC3004@{At("Kind.Bad")} Rejection 'Kind.Bad' reads a value of 'Fault', not of 'Other', in {Subject}"],
            "static alone" => [$"TRULIC3003@{At("Fault.Bad")} Rejection variant 'Worse' is declared in 'Fault' but never rejected by {Subject}"],
            "a bare member" => [$"TRULIC2095@{At("Worse")} fact 'Hit' in shape 'Box' rejects 'Worse', which names no error union; "
                + "a fact is refused only through its own `check … rejects E.Member`"],
            _ => [],
        };
        Assert.Equal(expected, reported);
        if (!legal)
            return;
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Channel.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var ran = Run(Compile(trees, "FactChannel_"));
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            ran["Channel"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>
    /// The group's error keeps the module that declares it. Beside a library
    /// <c>P.L</c> that declares <c>Fault</c> and the holder, the host imports
    /// it by name, or only the holder (hidden), or only the holder while it
    /// declares a <c>shape Fault</c> of its own (collision). The generated
    /// code spells the error from its module and needs no import, so each
    /// compiles and runs, and <c>Apply</c> returns P.L's <c>Fault</c>. A row
    /// that writes the member alone is read in the group's error; a row that
    /// names the error needs it in scope, as a command's row does, and its
    /// refusal says how to bring it in and offers the member alone. The docs
    /// show the group's error as the host spells it, and the reference graph
    /// records the host's reference to it.
    /// </summary>
    [Theory]
    [InlineData("imported")]
    [InlineData("hidden")]
    [InlineData("collision")]
    public void AGroupsError_KeepsItsDeclaringModule(string identity)
    {
        const string library = "module P.L\n\nerror Fault {\n  Bad\n  Worse\n}\n\nshape Holder {\n  Bad: Fault\n}\n\n"
            + "pure MakeHolder(): Holder\n  verify \"make\" {\n    () is { Bad: Fault.Worse }\n  }\n{\n  return Holder { Bad: Fault.Worse };\n}\n";
        var lines = new List<string>
        {
            "module P.H", "", identity == "imported" ? "import P.L { Holder, Fault, MakeHolder }" : "import P.L { Holder, MakeHolder }", "",
        };
        if (identity == "collision")
            lines.AddRange(["shape Fault {", "  X: Integer", "}", ""]);
        lines.AddRange(["union Ev {", "  Hit", "}", "", "shape Box {", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            "    init { Kind: MakeHolder(), N: 0 }", "", "    Ev {", "      Hit: _ => with { N: N + 1 }",
            "        check N < 1 rejects Kind.Bad", "    }", "", "    verify \"facts\" {"]);
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        Row("      [Ev.Hit] is { N: 1 }", VerificationState.Verified);
        Row("      [Ev.Hit, Ev.Hit] rejects Worse", VerificationState.Verified);
        Row("      [Ev.Hit, Ev.Hit] rejects Bad", VerificationState.Failed);
        var named = lines.Count + 1;
        lines.Add("      [Ev.Hit, Ev.Hit] rejects Fault.Worse");
        if (identity == "imported")
            rows[named] = VerificationState.Verified;
        lines.AddRange(["    }", "  }", "}", ""]);
        var modules = new List<ModuleDecl> { TrulicParser.Parse(string.Join("\n", lines)), TrulicParser.Parse(library) };
        var analysed = SemanticAnalyzer.Analyze(modules);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message} | {d.Help}").ToList();
        Assert.Equal(identity == "imported" ? [] : [$"TRULIC2001@{named} Verify row rejects 'Fault.Worse', but 'Fault' is not a declared "
            + $"error type; the `Ev` facts in 'Box' rejects 'P.L.Fault'. | {RowHelp(identity)}"], errors);
        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var hostModule = set.Modules.Single(m => m.Name == "P.H");
        var group = hostModule.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Box").Transitions!.Handles.Single();
        var error = Assert.IsType<VariantDomain>(TransitionRejections.FactError(group, set.For(hostModule)));
        Assert.Equal(("P.L", "Fault"), (error.DeclaringModule!, error.Name));

        var spelled = identity == "imported" ? "Fault" : "P.L.Fault";
        var docs = DocSystemBuilder.Build(modules, analysed).System;
        var handles = docs.Modules.Single(m => m.Name == "P.H").Shapes.Single(s => s.Name == "Box").TransitionGraph!.Handles.Single();
        Assert.Equal(spelled, handles.Rejects);
        Assert.Equal($"Kind.Bad: {spelled}", handles.Members.Single().Arrows.Single().Checks.Single().Rejects);
        Assert.Contains(docs.ReferenceIndex, edge => edge.Module == "P.L" && edge.Name == "Fault" && edge.ReferencedBy.Contains("P.H"));

        // The row that names the error is left out where the host cannot write it.
        if (identity != "imported")
        {
            lines.RemoveAt(named - 1);
            modules = [TrulicParser.Parse(string.Join("\n", lines)), TrulicParser.Parse(library)];
            analysed = SemanticAnalyzer.Analyze(modules);
            Assert.DoesNotContain(analysed.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        }
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["H.trulic", "L.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var assembly = Compile(trees, "FactModule_");
        Assert.Equal("P.L.Fault", ApplyError(assembly, "P.H", out var rejected));
        Assert.Equal("Worse", rejected!.GetType().Name);
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            Run(assembly)["H"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    private static string RowHelp(string identity) => identity switch
    {
        "hidden" => "'Fault' is declared in 'P.L', and this module does not import it by name. A row that names the block's error "
            + "needs it in scope: `import P.L { Fault }`. A row that writes the member alone (`rejects Worse`) is read in the "
            + "block's error and needs no import.",
        _ => "'Fault' in this module is the type it declares, so a row cannot name the block's error 'P.L.Fault'. A row that "
            + "writes the member alone (`rejects Worse`) is read in the block's error and needs no import. To name the error, "
            + "rename the 'Fault' this module declares, then import it: `import P.L { Fault }`.",
    };

    /// <summary>
    /// A payload field the head binds by position is a value too (AQ-S1):
    /// <c>Hit(w)</c> over <c>Hit(Why: Fault)</c> rejects with the
    /// <c>Fault</c> the fact carries, so the group's error is P.Positional's
    /// <c>Fault</c>, <c>Apply</c> returns it, and a row of the carried member
    /// verifies where the other fails. A payload of another type is
    /// TRULIC2103.
    /// </summary>
    [Theory]
    [InlineData("Fault")]
    [InlineData("Integer")]
    public void APositionalPayloadBinding_RejectsWithTheValueItBinds(string held)
    {
        var legal = held == "Fault";
        var fact = legal ? "Ev.Hit(Fault.Worse)" : "Ev.Hit(3)";
        var lines = new List<string>
        {
            "module P.Positional", "", "error Fault {", "  Bad", "  Worse", "}", "", "union Ev {", $"  Hit(Why: {held})", "}", "",
            "shape Box {", "  N: Integer", "", "  transitions {", "    init { N: 0 }", "", "    Ev {",
            "      Hit(w): _ => with { N: N + 1 }", "        check N < 1 rejects w", "    }",
        };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        if (legal)
        {
            lines.AddRange(["", "    verify \"facts\" {"]);
            Row($"      [{fact}] is {{ N: 1 }}", VerificationState.Verified);
            Row($"      [{fact}, {fact}] rejects Fault.Worse", VerificationState.Verified);
            Row($"      [{fact}, {fact}] rejects Fault.Bad", VerificationState.Failed);
            lines.Add("    }");
        }
        lines.AddRange(["  }", "}", ""]);
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(string.Join("\n", lines))]);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        var at = lines.IndexOf("        check N < 1 rejects w") + 1;
        Assert.Equal(legal ? [] : [$"TRULIC2103@{at} Rejection 'w' in fact 'Hit' reads a value of type 'Integer', which is not a "
            + "declared error; a transition rejects with a declared error."], errors);
        if (!legal)
            return;

        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var host = set.Modules.Single();
        var group = host.Declarations.OfType<ShapeDecl>().Single().Transitions!.Handles.Single();
        Assert.True(TransitionRejections.ReadsAValue(TransitionRejections.FactPayloads(group).Single(), set.For(host).Typed));
        var error = Assert.IsType<VariantDomain>(TransitionRejections.FactError(group, set.For(host)));
        Assert.Equal(("P.Positional", "Fault"), (error.DeclaringModule!, error.Name));
        var trees = CodeGenPipeline.EmitProject(analysed.Modules, ["Positional.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        var assembly = Compile(trees, "FactPositional_");
        Assert.Equal("P.Positional.Fault", ApplyError(assembly, "P.Positional", out _));
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            Run(assembly)["Positional"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>
    /// A public host whose facts reject with a field's value names the
    /// value's error, not the owner its spelling looks like: a private
    /// written owner gives no TRULIC2177, and a private error the value has
    /// gives one at the check, beside the one at the field whose holder hides
    /// it. A private host names nothing to another module.
    /// </summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public void AFactValue_IsAsVisibleAsItsError(bool publicOwner, bool publicError, bool publicHost)
    {
        static string Modifier(bool isPublic) => isPublic ? "" : "private ";
        var source = string.Join("\n", [
            "module P.Vis", "",
            $"{Modifier(publicError)}error Fault {{", "  Bad", "  Worse", "}", "",
            $"{Modifier(publicOwner)}error Kind {{", "  Bad", "}", "",
            $"{Modifier(publicError)}shape Holder {{", "  Bad: Fault", "}", "",
            "union Ev {", "  Hit", "}", "",
            $"{Modifier(publicHost)}shape Box {{", "  Kind: Holder", "  N: Integer", "", "  transitions {",
            "    init { Kind: Holder { Bad: Fault.Worse }, N: 0 }", "", "    Ev {", "      Hit: _ => with { N: N + 1 }",
            "        check N < 1 rejects Kind.Bad", "    }", "",
            "    verify \"facts\" {", "      [Ev.Hit] is { N: 1 }", "      [Ev.Hit, Ev.Hit] rejects Fault.Worse", "    }", "  }", "}", ""]);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        var lines = source.Split('\n');
        int LineOf(string text) => Array.IndexOf(lines, text) + 1;
        List<string> expected = publicHost && !publicError
            ? [
                $"TRULIC2177@{LineOf("  Kind: Holder")} 'Box' is public, but its field 'Kind' names the private type 'Holder': a module that reaches 'Box' cannot name 'Holder'",
                $"TRULIC2177@{LineOf("        check N < 1 rejects Kind.Bad")} 'Box' is public, but its fact rejection names the private type 'Fault': a module that reaches 'Box' cannot name 'Fault'",
            ]
            : [];
        Assert.Equal(expected, errors);
    }

    private static readonly string[] RowChannels = ["static", "value", "bare", "alias", "imported"];
    private static readonly string[] RowForms = ["qualified", "bare", "payload", "invalid payload", "decoy payload"];

    public static TheoryData<string, string> RowCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var channel in RowChannels)
            foreach (var row in RowForms)
                data.Add(channel, row);
        return data;
    }

    /// <summary>The row population, counted by hand: 5 channels × 5 row
    /// forms; the 3 legal forms run in every channel, and each invalid
    /// payload is one TRULIC2115.</summary>
    [Fact]
    public void RowPopulation_IsComplete()
    {
        var cells = RowCells().Select(row => ((string)row[0], (string)row[1])).ToList();
        Assert.Equal(25, cells.Count);
        Assert.Equal(15, cells.Count(cell => RowExpected(cell.Item2) is null));
        Assert.Equal(10, cells.Count(cell => RowExpected(cell.Item2)?.StartsWith("TRULIC2115", StringComparison.Ordinal) == true));
    }

    /// <summary>
    /// A row of facts names a member of the group's error, which the typing
    /// pass reads once it has typed the checks, as a command row's block
    /// error is read (AQ-R1). Beside an <c>error Kind</c> whose <c>Worse</c>
    /// holds a <c>String</c>, the group rejects into <c>Fault</c>, whose
    /// <c>Worse</c> holds an <c>Integer</c>: by a static check
    /// (<c>Fault.Worse(1)</c>), a field's member (<c>Kind.Bad</c>), a field
    /// itself (<c>Err</c>), an alias's value, or a library's error the host
    /// imports. A row written qualified, bare or with a payload runs against
    /// <c>Fault</c>, and the row's rejection is typed as P.Row's or the
    /// library's <c>Fault</c>, which the docs show. A payload <c>Fault</c>
    /// cannot hold is TRULIC2115, a <c>String</c> among them, which a row
    /// read in <c>Kind</c> would take.
    /// </summary>
    [Theory]
    [MemberData(nameof(RowCells))]
    public void ARowOfFacts_NamesAMemberOfTheGroupsError(string channel, string row)
    {
        const string library = "module P.RowLib\n\nerror Fault {\n  Bad\n  Worse(Code: Integer)\n}\n\nshape Holder {\n  Bad: Fault\n}\n\n"
            + "pure MakeHolder(): Holder\n  verify \"make\" {\n    () is { Bad: Fault.Worse(1) }\n  }\n{\n  return Holder { Bad: Fault.Worse(1) };\n}\n";
        var imported = channel == "imported";
        var lines = new List<string> { "module P.Row", "" };
        if (imported)
            lines.AddRange(["import P.RowLib { Holder, Fault, MakeHolder }", ""]);
        lines.AddRange(["error Kind {", "  Bad", "  Worse(Code: String)", "}", ""]);
        if (!imported)
            lines.AddRange(["error Fault {", "  Bad", "  Worse(Code: Integer)", "}", "", "type Alias: Fault", "",
                "shape Holder {", $"  Bad: {(channel == "alias" ? "Alias" : "Fault")}", "}", ""]);
        lines.AddRange(["union Ev {", "  Hit"]);
        if (channel == "static")
            lines.Add("  Abort");
        lines.AddRange(["}", "", "shape Box {"]);
        var (field, seed, head) = channel switch
        {
            "static" => ("Kind: Holder", "Holder { Bad: Fault.Worse(1) }", "Fault.Worse(1)"),
            "bare" => ("Kind: Fault", "Fault.Worse(1)", "Kind"),
            "imported" => ("Kind: Holder", "MakeHolder()", "Kind.Bad"),
            _ => ("Kind: Holder", "Holder { Bad: Fault.Worse(1) }", "Kind.Bad"),
        };
        lines.AddRange([$"  {field}", "  N: Integer", "", "  transitions {", $"    init {{ Kind: {seed}, N: 0 }}", "",
            "    Ev {", "      Hit: _ => with { N: N + 1 }", $"        check N < 1 rejects {head}"]);
        if (channel == "static")
            lines.AddRange(["      Abort: _ => with { N: N + 1 }", "        check N > 0 rejects Fault.Bad"]);
        lines.AddRange(["    }", "", "    verify \"facts\" {"]);
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        Row("      [Ev.Hit] is { N: 1 }", VerificationState.Verified);
        var written = row switch
        {
            "qualified" => "Fault.Worse(1)",
            "bare" => "Worse",
            "payload" => "Worse(1)",
            "invalid payload" => "Worse(1.5 + 0.5)",
            _ => "Worse(\"s\")",
        };
        var at = lines.Count + 1;
        Row($"      [Ev.Hit, Ev.Hit] rejects {written}", VerificationState.Verified);
        if (row == "payload")
            Row("      [Ev.Hit, Ev.Hit] rejects Worse(2)", VerificationState.Failed);
        if (channel == "static")
            Row("      [Ev.Abort] rejects Fault.Bad", VerificationState.Verified);
        lines.AddRange(["    }", "  }", "}", ""]);
        var modules = new List<ModuleDecl> { TrulicParser.Parse(string.Join("\n", lines)) };
        if (imported)
            modules.Add(TrulicParser.Parse(library));
        var analysed = SemanticAnalyzer.Analyze(modules);
        var errors = analysed.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line} {d.Message}").ToList();
        Assert.Equal(RowExpected(row) is { } expected ? [$"{expected.Split(' ')[0]}@{at} {expected[(expected.IndexOf(' ') + 1)..]}"] : [], errors);
        if (errors.Count > 0)
            return;

        var declaring = imported ? "P.RowLib" : "P.Row";
        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var host = set.Modules.Single(m => m.Name == "P.Row");
        var box = host.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Box").Transitions!;
        var rejected = box.VerifyBlocks.Single().Assertions[1].Expected.RejectsValue!;
        var typed = Assert.IsType<BoundTypeIdentity.Declared>(set.For(host).Typed.TypeOf(rejected)?.Identity);
        Assert.Equal((declaring, "Fault"), (typed.ModuleName, typed.Name));
        var docs = DocSystemBuilder.Build(modules, analysed).System;
        var shown = docs.Modules.Single(m => m.Name == "P.Row").Shapes.Single(s => s.Name == "Box").TransitionGraph!
            .Verifications.Single().Assertions[1].Expected;
        Assert.Equal("Fault", Assert.IsType<DocValue.Shown>(Assert.IsType<DocExpected.Rejects>(shown).Value).Type);

        var trees = CodeGenPipeline.EmitProject(analysed.Modules, imported ? ["Row.trulic", "RowLib.trulic"] : ["Row.trulic"], config: null)
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).ToList();
        Assert.Equal(
            rows.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"),
            Run(Compile(trees, "FactRow_"))["Row"].OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"));
    }

    /// <summary>The one error a row form has, or null for a legal one.</summary>
    private static string? RowExpected(string row) => row switch
    {
        "invalid payload" => "TRULIC2115 `1.5 + 0.5` is `Rational`, and this slot is `Integer`, which it does not convert to: "
            + "a `Rational` holds values an `Integer` cannot. Narrowing is never implicit here. Write `.toIntegerExact()` to check "
            + "exact representability, or widen the slot",
        "decoy payload" => "TRULIC2115 a `String` cannot fill the `Integer` slot required here by field 'Code' of 'Fault.Worse': "
            + "a `String` is not an `Integer`, and this language defines no conversion between them.",
        _ => null,
    };

    /// <summary>
    /// The reference index names the group's error by its module, whatever
    /// order the modules arrive in (AQ-R2). The host imports only the holder
    /// from P.L and declares a <c>shape Fault</c> of its own; the library's
    /// holder names its own <c>Fault</c>. Each name is read in the module
    /// that writes it, so neither order adds a reference to the other's
    /// <c>Fault</c>.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReferenceIndex_NamesTheGroupsErrorByItsModule(bool libraryFirst)
    {
        const string library = "module P.L\n\nerror Fault {\n  Bad\n  Worse\n}\n\nshape Holder {\n  Bad: Fault\n}\n\n"
            + "pure MakeHolder(): Holder\n  verify \"make\" {\n    () is { Bad: Fault.Worse }\n  }\n{\n  return Holder { Bad: Fault.Worse };\n}\n";
        const string host = "module P.H\n\nimport P.L { Holder, MakeHolder }\n\nshape Fault {\n  X: Integer\n}\n\nunion Ev {\n  Hit\n}\n\n"
            + "shape Box {\n  Kind: Holder\n  N: Integer\n\n  transitions {\n    init { Kind: MakeHolder(), N: 0 }\n\n    Ev {\n"
            + "      Hit: _ => with { N: N + 1 }\n        check N < 1 rejects Kind.Bad\n    }\n\n    verify \"facts\" {\n"
            + "      [Ev.Hit] is { N: 1 }\n      [Ev.Hit, Ev.Hit] rejects Worse\n    }\n  }\n}\n";
        List<ModuleDecl> modules = libraryFirst
            ? [TrulicParser.Parse(library), TrulicParser.Parse(host)]
            : [TrulicParser.Parse(host), TrulicParser.Parse(library)];
        var analysed = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysed.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        var docs = DocSystemBuilder.Build(modules, analysed).System;
        Assert.Equal(
            ["P.L.Fault <- P.H", "P.L.Holder <- P.H"],
            docs.ReferenceIndex.Select(edge => $"{edge.Module}.{edge.Name} <- {string.Join(", ", edge.ReferencedBy)}"));
    }

    /// <summary>The one error a cell has, or null for a legal cell.</summary>
    private static string? Expected(Cell cell)
    {
        var written = Written(cell);
        var reads = cell.Form == "binding" ? "reads a value" : "reads its field 'Kind', a value";
        return cell.Held switch
        {
            "Fault" or "Alias" or "Alias2" => null,
            "ExternFault" => $"TRULIC2059 Rejection '{written}' in fact 'Hit' {reads} of the built-in error 'ExternFault'; "
                + "a transition rejects with a declared error.",
            _ => $"TRULIC2103 Rejection '{written}' in fact 'Hit' {reads} of type '{cell.Held}', which is not a declared error; "
                + "a transition rejects with a declared error.",
        };
    }

    private static string Written(Cell cell) => (cell.Form, cell.Depth) switch
    {
        ("field", 1) => "Kind.Bad",
        ("field", _) => "Kind.Inner.Bad",
        ("binding", 1) => "e.Bad",
        ("binding", _) => "e.Inner.Bad",
        _ => "Kind",
    };

    private static string MemberOf(string held) => held switch
    {
        "Integer" or "AliasInt" => "3",
        "Mood" => "Mood.Calm",
        "Record" => "Record { N: 1 }",
        "Option<Fault>" => "Some(Fault.Worse)",
        "ExternFault" => "ExternFault.Unexpected { Extern: \"e\", ExceptionType: \"t\", Detail: \"d\" }",
        _ => "Fault.Worse",
    };

    /// <summary>
    /// The cell's module. The field form reads <c>Kind</c>, a <c>Holder</c>
    /// (or an <c>Outer</c> over one) whose <c>Bad</c> holds the held type; the
    /// binding form reads the same path from the fact's payload, bound whole
    /// as <c>e</c>; the bare form reads a field <c>Kind</c> of the held type.
    /// A decorating block keeps its union's state, which a fact may not move.
    /// </summary>
    private static (string Text, Dictionary<int, VerificationState> Rows) SourceOf(Cell cell, bool legal, int index = 0)
    {
        var member = MemberOf(cell.Held);
        var holder = cell.Depth == 1 ? $"Holder {{ Bad: {member} }}" : $"Outer {{ Inner: Holder {{ Bad: {member} }} }}";
        var holderType = cell.Depth == 1 ? "Holder" : "Outer";
        var (kindType, kindValue) = cell.Form switch
        {
            "field" => (holderType, holder),
            "bare" => (cell.Held, member),
            _ => ("Integer", "0"),
        };
        var lines = new List<string> { $"module P.Fact{(index == 0 ? "" : index)}", "" };
        var rows = new Dictionary<int, VerificationState>();
        void Row(string text, VerificationState state)
        {
            lines.Add(text);
            rows[lines.Count] = state;
        }
        lines.AddRange(cell.Owner switch
        {
            "error" => ["error Kind {", "  Bad", "}", ""],
            "rejecting alias" => ["type Kind: Integer", "  check value > 0 rejects Low", "  verify \"k\" {", "    (1) == 1",
                "    (0) rejects Low", "  }", ""],
            "shape" => ["shape Kind {", "  X: Integer", "}", ""],
            "enum" => ["enum Kind { A, B }", ""],
            _ => [],
        });
        if (cell.Owner == "rejecting alias")
        {
            rows[lines.IndexOf("    (1) == 1") + 1] = VerificationState.Verified;
            rows[lines.IndexOf("    (0) rejects Low") + 1] = VerificationState.Verified;
        }
        lines.AddRange(["error Fault {", "  Bad", "  Worse", "}", "", "union Mood {", "  Calm", "}", "",
            "type Alias: Fault", "", "type Alias2: Alias", "", "type AliasInt: Integer", "",
            "shape Record {", "  N: Integer", "}", "", "shape Holder {", $"  Bad: {cell.Held}", "}", "",
            "shape Outer {", "  Inner: Holder", "}", ""]);
        var binding = cell.Form == "binding";
        lines.AddRange(binding
            ? ["union Ev {", cell.Depth == 1 ? $"  Hit(Bad: {cell.Held})" : "  Hit(Inner: Holder)", "}", ""]
            : ["union Ev {", "  Hit", "}", ""]);
        var fact = !binding ? "Ev.Hit" : cell.Depth == 1 ? $"Ev.Hit({member})" : $"Ev.Hit(Holder {{ Bad: {member} }})";
        var decorating = cell.Block == "decorating";
        if (decorating)
            lines.AddRange(["union Phase {", "  Draft", "  Paid", "", "  transitions {", "    init Draft",
                "    Pay: Draft => Paid", "  }", "}", ""]);
        var head = binding ? "Hit e" : "Hit";
        var written = Written(cell);
        lines.AddRange(["shape Box {", $"  Kind: {kindType}", "  N: Integer"]);
        if (decorating)
            lines.Add("  St: Phase");
        lines.AddRange(["", decorating ? "  transitions on St {" : "  transitions {",
            $"    init {{ Kind: {kindValue}, N: 0{(decorating ? ", St: Phase.Draft" : "")} }}", "",
            "    Ev {", $"      {head}: _ => with {{ N: N + 1 }}", $"        check N < 1 rejects {written}", "    }"]);
        if (legal)
        {
            lines.AddRange(["", "    verify \"facts\" {"]);
            Row($"      [{fact}] is {{ N: 1 }}", VerificationState.Verified);
            Row($"      [{fact}, {fact}] rejects Fault.Worse", VerificationState.Verified);
            Row($"      [{fact}, {fact}] rejects Fault.Bad", VerificationState.Failed);
            lines.Add("    }");
        }
        lines.AddRange(["  }", "}", ""]);
        return (string.Join("\n", lines), rows);
    }

    /// <summary>The full name of the error type <c>Apply</c> returns in
    /// <paramref name="module"/>, and for a fact with no payload the
    /// rejection it returns when a second fact arrives, else null.</summary>
    private static string ApplyError(Assembly assembly, string module, out object? rejected)
    {
        var transitions = assembly.GetType($"{module}.BoxTransitions")!;
        var apply = transitions.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Apply" && m.GetParameters() is [{ ParameterType.Name: "Box" }, { ParameterType.Name: "Ev" }]);
        var error = apply.ReturnType.GetGenericArguments()[1].FullName!;
        rejected = null;
        var factType = apply.GetParameters()[1].ParameterType;
        if (factType.GetField("Hit", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not { } hit)
            return error;
        var initial = (transitions.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? transitions.GetField("Initial", BindingFlags.Public | BindingFlags.Static)?.GetValue(null))!;
        var once = apply.Invoke(null, [initial, hit])!;
        Assert.True((bool)Property(once, "IsOk"));
        var twice = apply.Invoke(null, [Property(once, "Value"), hit])!;
        Assert.False((bool)Property(twice, "IsOk"));
        rejected = Property(twice, "Error");
        return error;
    }

    private static object Property(object value, string name) =>
        value.GetType().GetProperty(name)!.GetValue(value)!;

    private static Dictionary<string, Dictionary<int, VerificationState>> Run(Assembly assembly) =>
        VerificationExecutor.Run(EmittedManifest.EntriesIn(assembly))
            .Where(r => r.Claim == ModuleVcClaim.None)
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.SourceFile))
            .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Line, r => r.State));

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
}
