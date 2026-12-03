using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Sweeps the <c>probes/</c> corpus — verbatim repro modules, one defect
/// each (#615) — and classifies each probe against the
/// core invariant <em>"if analysis passes, the emitted C#
/// compiles"</em>. The classification is asserted against the probe's
/// committed <c>expected.txt</c> <b>exactly, in both directions</b>
/// (turnstile): a probe whose bug gets fixed flips classification and fails
/// this sweep until the manifest records the fix, and a regression flips it
/// back and fails again. See <c>probes/README.md</c> for the capture rule and
/// manifest format.
/// </summary>
public class ProbeCorpusTests : IDisposable
{
    private static string ProbesDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes");

    // Fixtures this class writes live under one root per test. xUnit disposes
    // the instance after the test method returns, and after a failure too. A
    // failing test's message is therefore built before the files go.
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "trulic-probe-tests", Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
        GC.SuppressFinalize(this);
    }

    public static TheoryData<string> ProbeDirectories()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.GetDirectories(ProbesDir).OrderBy(d => d, StringComparer.Ordinal))
            data.Add(Path.GetFileName(dir));
        return data;
    }

    [Fact]
    public void ProbeIndex_MatchesCommittedList()
    {
        // Pins probe IDENTITIES, not a count: a
        // count-only floor lets a probe be deleted once the corpus grows past
        // it, silently dropping the regression it pinned. Removing a probe
        // requires regenerating this golden — a reviewable act, allowed per
        // probes/README.md only when the construct leaves the language.
        var actual = string.Join("\n",
            Directory.GetDirectories(ProbesDir)
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal));
        GoldenFile.AssertMatches(
            Path.Combine(ProbesDir, "probes-index.txt"),
            actual,
            "The probe directory set drifted from probes/probes-index.txt. Adding a probe: " +
            "regenerate with UPDATE_GOLDENS=1. Removing one: that deletes a pinned regression — " +
            "see probes/README.md before you do.");
    }

    [Theory]
    [MemberData(nameof(ProbeDirectories))]
    public void Probe_MatchesCommittedClassification(string probeName)
    {
        var dir = Path.Combine(ProbesDir, probeName);
        var manifest = ProbeManifest.Load(Path.Combine(dir, "expected.txt"));

        var actual = InvariantClassifier.Classify(
            Directory.GetFiles(dir, "*.trulic").OrderBy(f => f, StringComparer.Ordinal).ToList());

        Assert.True(manifest.Matches(actual),
            $"Probe '{probeName}' is classified '{actual.Render()}' but expected.txt says " +
            $"'{manifest.Render()}' ({manifest.Issue}).\n" +
            "If you fixed the bug this probe reproduces, update expected.txt to the new " +
            "classification (and close the issue). If you did not touch this area, this is " +
            "a regression of the recorded state.\n" +
            $"Detail:\n{actual.Detail}");
    }

    [Fact]
    public void ContainerBuildersReportOnlyThePayloadSlot()
    {
        var source = File.ReadAllText(Path.Combine(ProbesDir, "1512-container-builder-diagnostics", "input.trulic"));
        var errors = Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message));
        Assert.Equal(
            [
                (Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch, 3, 71,
                    "An `Integer` cannot fill the `List<Integer>` slot required here: an `Integer` is not a list, "
                    + "and this language defines no conversion between them. Write a list, or declare the slot as an `Integer`."),
                (Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch, 4, 67,
                    "A value of type `Integer` cannot fill the `Option<Integer>` slot required here: "
                    + "`Integer` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it."),
            ],
            errors);
    }

    [Theory]
    [MemberData(nameof(ProbeDirectories))]
    public void Probe_ManifestNamesAnIssue(string probeName)
    {
        var manifest = ProbeManifest.Load(Path.Combine(ProbesDir, probeName, "expected.txt"));
        Assert.Matches(@"^#\d+$", manifest.Issue);
    }

    [Theory]
    [MemberData(nameof(ProbeDirectories))]
    public void Probe_HoldsOneProgram_OrPinsAgreement(string probeName)
    {
        var dir = Path.Combine(ProbesDir, probeName);
        var manifest = ProbeManifest.Load(Path.Combine(dir, "expected.txt"));
        var structure = ProbeProgramRoots.Read(dir);

        var complaint = ProbeProgramRoots.Complaint(probeName, structure, manifest.AgreementPin)
            ?? (manifest.AgreementPin is null ? null
                : ProbeProgramRoots.AgreementComplaint(
                    probeName, structure, manifest.AgreementPin,
                    files => InvariantClassifier.Classify(files).Render()));

        Assert.True(complaint is null, complaint);
    }

    [Fact]
    public void OneProgramGate_RefusesTwoRoots_WithNoMarker()
    {
        var complaint = ProbeProgramRoots.Complaint("p", Structure(2, ["P.One", "P.Two"]), null);

        Assert.Contains("holds 2 programs: P.One, P.Two", complaint, StringComparison.Ordinal);
        Assert.Contains("agreement-pin: <reason>", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_RefusesAMarker_OnASingleRoot()
    {
        var complaint = ProbeProgramRoots.Complaint("p", Structure(1, ["P.One"]), "two spellings");

        Assert.Contains("carries 'agreement-pin: two spellings'", complaint, StringComparison.Ordinal);
        Assert.Contains("there is no agreement to pin", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_AcceptsOneRoot_AndSeveralRootsUnderAMarker()
    {
        Assert.Null(ProbeProgramRoots.Complaint("p", Structure(1, ["P.One"]), null));
        Assert.Null(ProbeProgramRoots.Complaint("p", Structure(2, ["P.One", "P.Two"]), "spellings"));
    }

    [Fact]
    public void OneProgramGate_AcceptsOneTypesOnlyModule()
    {
        // A type that emits uncompilable C# is a legal probe. It needs no
        // function, so one declarations-only module is not a complaint.
        Assert.Null(ProbeProgramRoots.Complaint(
            "p", new ProbeStructure(1, ["A.Types"], [], Closures(), [], []), null));
    }

    [Fact]
    public void OneProgramGate_RefusesTwoTypesOnlyModules_ThatNothingTiesTogether()
    {
        var dir = WriteProbe(
            ("A.One.trulic", "module A.One\nunion Status { Draft }\ntype Flag: Status\n"),
            ("B.Two.trulic", "module B.Two\nunion Thing { Red }\ntype Mark: Thing\n"));

        var complaint = ProbeProgramRoots.Complaint("p", ProbeProgramRoots.Read(dir), null);

        Assert.Contains("no program root", complaint, StringComparison.Ordinal);
        Assert.Contains("2 import roots: A.One, B.Two", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_AcceptsTwoTypesOnlyModules_InOneImportClosure()
    {
        var dir = WriteProbe(
            ("A.Head.trulic", "module A.Head\nimport B.Base\ntype Flag: Status\n"),
            ("B.Base.trulic", "module B.Base\nunion Status { Draft }\n"));

        Assert.Null(ProbeProgramRoots.Complaint("p", ProbeProgramRoots.Read(dir), null));
    }

    [Fact]
    public void ProgramRoots_IgnoreAModulesOwnNameInItsImportList()
    {
        // A self-import is not another module depending on this one. It
        // must not retire the module as a root and zero the count.
        var dir = WriteProbe(
            ("P.One.trulic", "module P.One\nimport P.One\npure A(n: Integer): Integer { return n; }\n"),
            ("P.Two.trulic", "module P.Two\nimport P.Two\npure B(n: Integer): Integer { return n; }\n"));

        var structure = ProbeProgramRoots.Read(dir);

        Assert.Equal(["P.One", "P.Two"], structure.ProgramRoots);
        Assert.Contains("holds 2 programs", ProbeProgramRoots.Complaint("p", structure, null),
            StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_NamesTheModule_TwoFilesBothDeclare()
    {
        // The classifier handles this directory, so a probe pinning the
        // duplicate-module diagnostic is a legal capture. The gate must
        // complain in words rather than throw a key collision.
        var dir = WriteProbe(
            ("A1.trulic", "module A\npure One(n: Integer): Integer { return n; }\n"),
            ("A2.trulic", "module A\npure Two(n: Integer): Integer { return n; }\n"));

        var complaint = ProbeProgramRoots.Complaint("p", ProbeProgramRoots.Read(dir), null);

        Assert.Contains("declares A in more than one file", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_AcceptsAnImportCycle_AsOneProgram()
    {
        // A directory pinning the import-cycle diagnostic has no import root
        // at all. Refusing it would make that probe unaddable.
        var dir = WriteProbe(
            ("P.A.trulic", "module P.A\nimport P.B\npure One(n: Integer): Integer { return n; }\n"),
            ("P.B.trulic", "module P.B\nimport P.A\npure Two(n: Integer): Integer { return n; }\n"));
        var structure = ProbeProgramRoots.Read(dir);

        Assert.Empty(structure.ImportRoots);
        Assert.Equal(1, structure.ProgramCount);
        Assert.Null(ProbeProgramRoots.Complaint("p", structure, null));
    }

    [Fact]
    public void OneProgramGate_RefusesACycle_BesideAnIndependentRoot()
    {
        var dir = WriteProbe(
            ("P.A.trulic", "module P.A\nimport P.B\npure One(n: Integer): Integer { return n; }\n"),
            ("P.B.trulic", "module P.B\nimport P.A\npure Two(n: Integer): Integer { return n; }\n"),
            ("Z.C.trulic", "module Z.C\npure Three(n: Integer): Integer { return n; }\n"));

        var complaint = ProbeProgramRoots.Complaint("p", ProbeProgramRoots.Read(dir), null);

        Assert.Contains("holds 2 programs", complaint, StringComparison.Ordinal);
        Assert.Contains("Z.C", complaint, StringComparison.Ordinal);
        // Every refusal names its modules. A component is named by its members.
        Assert.Contains("orphan-component(P.A, P.B)", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProgramGate_RefusesATypesOnlyCycle_BesideOneRoot()
    {
        // A types-only MODULE is inert vocabulary. A types-only CYCLE is not:
        // it emits TRULIC2081. So the directory can pin that code while an
        // unrelated program sits inside it. And 'rejected' is contains-matched,
        // so the manifest still matches with the cycle present. Measured on PR
        // #824: rejected [TRULIC3001] and rejected [TRULIC2081, TRULIC3001]
        // both satisfy 'status: rejected TRULIC3001'. Every orphan component is
        // therefore a program, whether or not it carries code.
        var dir = WriteProbe(
            ("P.A.trulic", "module P.A\nimport P.B\ntype Flag: Integer\n"),
            ("P.B.trulic", "module P.B\nimport P.A\ntype Mark: Integer\n"),
            ("Z.C.trulic", "module Z.C\npure Three(n: Integer): Integer { return n; }\n"));

        var complaint = ProbeProgramRoots.Complaint("p", ProbeProgramRoots.Read(dir), null);

        Assert.Contains("holds 2 programs", complaint, StringComparison.Ordinal);
        Assert.Contains("Z.C", complaint, StringComparison.Ordinal);
        Assert.Contains("orphan-component(P.A, P.B)", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void AgreementPin_RefusesAProgramTheAgreementCheckCannotCompare()
    {
        // The pin claims the ROOTS agree, and the check compares each root's
        // import closure. An orphan component has no root, so no closure can
        // be formed for it. The pin therefore says nothing about it.
        var dir = WriteProbe(
            ("P.One.trulic", "module P.One\npure A(n: Integer): Integer { return n; }\n"),
            ("P.Two.trulic", "module P.Two\npure B(n: Integer): Integer { return n; }\n"),
            ("C.A.trulic", "module C.A\nimport C.B\npure C(n: Integer): Integer { return n; }\n"),
            ("C.B.trulic", "module C.B\nimport C.A\npure D(n: Integer): Integer { return n; }\n"));
        var structure = ProbeProgramRoots.Read(dir);

        Assert.Equal(3, structure.ProgramCount);
        Assert.Equal(2, structure.ProgramRoots.Count);

        var complaint = ProbeProgramRoots.Complaint("p", structure, "two spellings agree");

        Assert.Contains("no root closure to classify", complaint, StringComparison.Ordinal);
        // The complaint is about the programs that are NOT roots, so each
        // list carries its own label. One list of both points at the wrong set.
        Assert.Contains("Roots: P.One, P.Two.", complaint, StringComparison.Ordinal);
        Assert.Contains("Not roots: orphan-component(C.A, C.B).", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void AgreementPin_StillAcceptsSeveralRoots_WhenEveryProgramIsARoot()
    {
        // The guard above must not turn the marker into a no-op.
        var dir = WriteProbe(
            ("P.One.trulic", "module P.One\npure A(n: Integer): Integer { return n; }\n"),
            ("P.Two.trulic", "module P.Two\npure B(n: Integer): Integer { return n; }\n"));

        Assert.Null(ProbeProgramRoots.Complaint(
            "p", ProbeProgramRoots.Read(dir), "two spellings agree"));
    }

    [Fact]
    public void AgreementPin_PassesWhenEveryRootClassifiesTheSame()
    {
        var structure = Structure(2, ["P.One", "P.Two"]);

        Assert.Null(ProbeProgramRoots.AgreementComplaint(
            "p", structure, "two spellings", _ => "clean"));
    }

    [Fact]
    public void AgreementPin_FailsWhenTheRootsClassifyDifferently()
    {
        // The marker's claim is that the roots agree. A gate that checks
        // only the reason's spelling would let two DIFFERENT repros wear the
        // marker. That masks exactly what this rule targets.
        var structure = Structure(2, ["P.One", "P.Two"]);
        var byRoot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["P.One"] = "invariant-violation [CS0103]",
            ["P.Two"] = "invariant-violation [CS1503]",
        };

        var complaint = ProbeProgramRoots.AgreementComplaint(
            "p", structure, "both spellings agree", files => byRoot[Path.GetFileName(files[0])]);

        Assert.Contains("do not agree", complaint, StringComparison.Ordinal);
        Assert.Contains("P.One: invariant-violation [CS0103]", complaint, StringComparison.Ordinal);
        Assert.Contains("P.Two: invariant-violation [CS1503]", complaint, StringComparison.Ordinal);
    }

    [Fact]
    public void AgreementPin_ClassifiesEachRootsOwnImportClosure()
    {
        var dir = WriteProbe(
            ("P.One.trulic", "module P.One\nimport L.Lib\npure A(n: Integer): Integer { return Twice(n); }\n"),
            ("P.Two.trulic", "module P.Two\npure B(n: Integer): Integer { return n; }\n"),
            ("L.Lib.trulic", "module L.Lib\npure Twice(n: Integer): Integer { return n * 2; }\n"));
        var structure = ProbeProgramRoots.Read(dir);

        Assert.Equal(["P.One", "P.Two"], structure.ProgramRoots);
        Assert.Equal(2, structure.ClosureFiles["P.One"].Count);
        Assert.Single(structure.ClosureFiles["P.Two"]);
        Assert.Null(ProbeProgramRoots.AgreementComplaint(
            "p", structure, "both spellings agree",
            files => InvariantClassifier.Classify(files).Render()));
    }

    private static ProbeStructure Structure(int moduleCount, IReadOnlyList<string> roots) =>
        new(moduleCount, roots, roots, Closures(roots), [], []);

    private static Dictionary<string, IReadOnlyList<string>> Closures(
        IReadOnlyList<string>? roots = null)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var root in roots ?? [])
            map[root] = new[] { root };
        return map;
    }

    // The manifest's own error paths. No seeded probe pins a diagnostic code,
    // so without these the code branch of Load is never executed and a typo
    // there would surface as a classification mismatch — i.e. read as a
    // product regression rather than as the manifest error it is.

    [Fact]
    public void Manifest_AcceptsARequiredCode_ThatIsDeclared()
    {
        var manifest = ProbeManifest.Load(
            WriteManifest("status: rejected TRULIC2098\nissue: #612\n"));

        Assert.Equal("rejected", manifest.Status);
        Assert.Equal("TRULIC2098", manifest.RequiredCode);
        Assert.Equal("#612", manifest.Issue);
        Assert.Equal("rejected TRULIC2098", manifest.Render());
    }

    [Theory]
    [InlineData("TRULIC2O98", "a letter O for a zero")]
    [InlineData("[TRULIC2098]", "the format's optionality brackets typed literally")]
    [InlineData("TRULIC9999", "a well-formed code nothing declares")]
    public void Manifest_RejectsAnUndeclaredCode(string code, string why)
    {
        var path = WriteManifest($"status: rejected {code}\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains(code, ex.Message, StringComparison.Ordinal);
        Assert.Contains("DiagnosticCodes", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(why));
    }

    [Fact]
    public void Manifest_RejectsACodeOnACleanStatus()
    {
        var path = WriteManifest("status: clean TRULIC2098\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("'clean' takes no diagnostic codes", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_AcceptsAViolationFingerprint_AndMatchesItAsAnExactSet()
    {
        var manifest = ProbeManifest.Load(
            WriteManifest("status: invariant-violation CS0246 CS0103\nissue: #592\n"));

        Assert.Equal("invariant-violation", manifest.Status);
        Assert.Equal("invariant-violation CS0246 CS0103", manifest.Render());
        // Order-insensitive equality, but exact as a set: a gained or lost
        // failure mode must both drift.
        Assert.True(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103", "CS0246"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103", "CS0246", "CS0029"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0029"], "")));
    }

    [Fact]
    public void Manifest_RequiresAFingerprintOnAViolation()
    {
        var path = WriteManifest("status: invariant-violation\nissue: #592\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("must pin its Roslyn fingerprint", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsANonRoslynCodeOnAViolation()
    {
        var path = WriteManifest("status: invariant-violation TRULIC2098\nissue: #592\n");

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));
    }

    [Fact]
    public void Manifest_RejectsExtraTokensOnARejectedStatus()
    {
        var path = WriteManifest("status: rejected TRULIC2098 extra\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("exactly the one refusing diagnostic code", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RequiresACodeOnARejectedStatus()
    {
        // A bare 'rejected' would be satisfiable by ANY semantic error, so
        // removing the intended diagnostic could never drift the turnstile.
        var path = WriteManifest("status: rejected\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("exactly the one refusing diagnostic code", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsDuplicateAndUnrecognizedLines()
    {
        var duplicated = WriteManifest("status: clean\nstatus: clean\nissue: #612\n");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(duplicated));

        var unrecognized = WriteManifest("status: clean\nnote: hello\nissue: #612\n");
        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(unrecognized));
        Assert.Contains("unrecognized manifest line", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsAnUnknownStatus_AndDescribesTheAcceptedFormat()
    {
        var path = WriteManifest("status: broken\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        // The message must describe the format Load actually parses: a bare
        // status word optionally followed by a code, not a bracketed literal.
        Assert.Contains("rejected TRULIC2098", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("[TRULIC", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'broken'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RequiresAnIssueLine()
    {
        var path = WriteManifest("status: invariant-violation\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("issue: #NNN", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    // The agreement-pin path and the two-root arm of the gate. No probe
    // carries the marker today. Without these tests the corpus never runs
    // either branch. The gate would then read green with one of them broken.

    [Fact]
    public void Manifest_AcceptsAnAgreementPin_WithAReason()
    {
        var manifest = ProbeManifest.Load(WriteManifest(
            "status: clean\nissue: #596\nagreement-pin: both spellings must classify the same\n"));

        Assert.Equal("both spellings must classify the same", manifest.AgreementPin);
    }

    [Fact]
    public void Manifest_HasNoAgreementPin_WhenTheLineIsAbsent()
    {
        Assert.Null(ProbeManifest.Load(WriteManifest("status: clean\nissue: #596\n")).AgreementPin);
    }

    [Theory]
    [InlineData("agreement-pin:\n", "an empty reason")]
    [InlineData("agreement-pin:   \n", "whitespace for a reason")]
    public void Manifest_RejectsAnAgreementPin_WithNoReason(string line, string why)
    {
        var path = WriteManifest($"status: clean\nissue: #596\n{line}");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.True(ex.Message.Contains("must state a reason", StringComparison.Ordinal),
            $"Load accepted {why}: {ex.Message}");
    }

    [Fact]
    public void Manifest_RejectsADuplicateAgreementPin()
    {
        var path = WriteManifest("status: clean\nissue: #596\nagreement-pin: a\nagreement-pin: b\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("duplicate 'agreement-pin:' line", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProgramRoots_ExcludeAnImportedModule_AndAModuleThatCarriesNoExpression()
    {
        var dir = WriteProbe(
            ("Z.App.trulic", "module Z.App\nimport B.Lib\npure Use(n: Integer): Integer { return Twice(n); }\n"),
            ("B.Lib.trulic", "module B.Lib\npure Twice(n: Integer): Integer { return n * 2; }\n"),
            ("A.Unimported.trulic", "module A.Unimported\nunion Status { Draft }\ntype Flag: Status\n"));

        Assert.Equal(["Z.App"], ProbeProgramRoots.Read(dir).ProgramRoots);
    }

    [Fact]
    public void ProgramRoots_CountTwoModulesThatNothingImports_Separately()
    {
        var dir = WriteProbe(
            ("P.One.trulic", "module P.One\npure A(n: Integer): Integer { return n; }\n"),
            ("P.Two.trulic", "module P.Two\npure B(n: Integer): Integer { return n; }\n"));

        Assert.Equal(["P.One", "P.Two"], ProbeProgramRoots.Read(dir).ProgramRoots);
    }

    private string WriteProbe(params (string Name, string Source)[] modules)
    {
        var dir = NewFixtureDirectory();
        foreach (var (name, source) in modules)
            File.WriteAllText(Path.Combine(dir, name), source);
        return dir;
    }

    private string NewFixtureDirectory()
    {
        var dir = Path.Combine(_tempRoot, Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string WriteManifest(string content)
    {
        var path = Path.Combine(NewFixtureDirectory(), "expected.txt");
        File.WriteAllText(path, content);
        return path;
    }
}

/// <summary>The shape of one probe directory, as the one-program rule reads it.</summary>
/// <param name="OrphanComponents">Modules no import root reaches. Each entry
/// is one connected component. A component holds an import cycle, which is why
/// no root reaches it. It can also hold modules that only hang off that cycle.
/// The whole component counts as one program, whether or not it carries
/// code.</param>
/// <param name="DuplicateModules">Module names two files in the directory both
/// declare. The directory cannot be read as a graph until they differ.</param>
internal sealed record ProbeStructure(
    int ModuleCount,
    IReadOnlyList<string> ImportRoots,
    IReadOnlyList<string> ProgramRoots,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ClosureFiles,
    IReadOnlyList<IReadOnlyList<string>> OrphanComponents,
    IReadOnlyList<string> DuplicateModules)
{
    /// <summary>Every independent program the directory holds.</summary>
    public int ProgramCount => ProgramRoots.Count + OrphanComponents.Count;
}

/// <summary>
/// The gate for the one-program rule. That rule, and the property defining a
/// program root, are stated once in <c>probes/README.md</c>. Read the section
/// "One program in each directory". A probe author reads that file, so it is
/// the rule's home. This code enforces the rule and does not restate it.
/// <para>
/// The root property reads <see cref="ExpressionRootEnumerator"/>, the owner of
/// "what text will be lowered". It does not list the declaration kinds that
/// carry code. A new declaration kind joins that enumerator, because
/// <c>BindingWalkConvergenceTests</c> fails until it does. This gate then
/// follows with no edit.
/// </para>
/// </summary>
internal static class ProbeProgramRoots
{
    public static string? Complaint(string probeName, ProbeStructure s, string? agreementPin)
    {
        // Two files declaring one module name leave no graph to read. Say so,
        // rather than letting a dictionary throw a key collision that names
        // neither the probe nor the files. This refusal has no exemption, so
        // the corpus cannot hold a TRULIC2060 repro; probes/README.md records
        // that gap.
        if (s.DuplicateModules.Count > 0)
        {
            return $"Probe '{probeName}' declares {string.Join(", ", s.DuplicateModules)} in more " +
                   "than one file.\nThe one-program rule reads the directory's import graph, and " +
                   "a repeated module name gives two nodes one identity. Rename one module.";
        }

        if (agreementPin is not null)
        {
            // A pin covers exactly the programs the agreement check compares,
            // and that check classifies each root's import closure. A program
            // that is not a root has no closure to classify. The total is read
            // from ProgramCount. A program kind added later is then refused
            // here, rather than admitted a second time.
            if (s.ProgramCount != s.ProgramRoots.Count)
            {
                // Name each list. The complaint is about the programs that
                // are NOT roots. A reader must be able to see which those are.
                return $"Probe '{probeName}' carries 'agreement-pin: {agreementPin}' but holds " +
                       $"{s.ProgramCount} programs, of which {s.ProgramRoots.Count} are roots.\n" +
                       $"Roots: {string.Join(", ", s.ProgramRoots)}.\n" +
                       $"Not roots: {string.Join(", ", NamedComponents(s))}.\n" +
                       "The pin claims the roots agree, and the check classifies each root's " +
                       "import closure. A program that is not a root has no root closure to " +
                       "classify. The pin cannot cover it, so split the directory.";
            }

            return s.ProgramRoots.Count >= 2 ? null
                : $"Probe '{probeName}' carries 'agreement-pin: {agreementPin}' but holds " +
                  $"{s.ProgramRoots.Count} program root(s). The marker claims several roots " +
                  "agree; with one root there is no agreement to pin. Remove the line.";
        }

        if (s.ProgramCount >= 2)
        {
            return $"Probe '{probeName}' holds {s.ProgramCount} programs: " +
                   $"{string.Join(", ", Named(s))}.\n" +
                   "One expected.txt classifies one compilation, so independent programs mask " +
                   "each other — a fix that breaks one leaves the sweep green on the other. " +
                   "Split the directory into one probe for each program, or, when the directory " +
                   "exists to pin that they agree, add an 'agreement-pin: <reason>' line to " +
                   "expected.txt.";
        }

        if (s.ProgramCount == 0 && s.ImportRoots.Count >= 2)
        {
            return $"Probe '{probeName}' holds {s.ModuleCount} modules and no program root, " +
                   $"under {s.ImportRoots.Count} import roots: " +
                   $"{string.Join(", ", s.ImportRoots)}.\n" +
                   "A directory of pure declarations is a legal probe, but only when its modules " +
                   "form ONE import closure. Two or more import roots are two independent " +
                   "programs. Split the directory, or import the shared modules.";
        }

        return null;
    }

    private static List<string> NamedComponents(ProbeStructure s) =>
        s.OrphanComponents
            .Select(c => $"orphan-component({string.Join(", ", c)})").ToList();

    private static List<string> Named(ProbeStructure s) =>
        s.ProgramRoots.Concat(NamedComponents(s)).ToList();

    /// <summary>
    /// Why the marked directory's roots do not agree, or <c>null</c> when
    /// they do. The marker's claim is that the roots CLASSIFY the same. So the
    /// gate classifies each root's own import closure and compares them.
    /// Checking only that a reason was typed would make the marker an escape
    /// hatch.
    /// </summary>
    public static string? AgreementComplaint(
        string probeName,
        ProbeStructure s,
        string agreementPin,
        Func<IReadOnlyList<string>, string> classify)
    {
        var byRoot = s.ProgramRoots
            .Select(r => (Root: r, Classification: classify(s.ClosureFiles[r])))
            .OrderBy(pair => pair.Root, StringComparer.Ordinal)
            .ToList();

        if (byRoot.Select(pair => pair.Classification).Distinct(StringComparer.Ordinal).Count() == 1)
            return null;

        return $"Probe '{probeName}' carries 'agreement-pin: {agreementPin}', but its program " +
               "roots do not agree:\n" +
               string.Join("\n", byRoot.Select(pair => $"  {pair.Root}: {pair.Classification}")) +
               "\nEither the roots pin one fact and the difference is the defect, or they pin " +
               "different facts and belong in separate directories.";
    }

    public static ProbeStructure Read(string probeDir)
    {
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl>();
        var fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var duplicates = new List<string>();
        foreach (var file in Directory.GetFiles(probeDir, "*.trulic")
            .OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var module = TrulicParser.Parse(File.ReadAllText(file));
                modules.Add(module);
                if (!fileOf.TryAdd(module.Name, file))
                    duplicates.Add(module.Name);
            }
            catch (ParseException ex)
            {
                Assert.Fail($"Fixture '{file}' failed to PARSE: {ex.Message}");
            }
        }

        if (duplicates.Count > 0)
        {
            return new ProbeStructure(
                modules.Count, [], [], new Dictionary<string, IReadOnlyList<string>>(), [],
                duplicates.Distinct(StringComparer.Ordinal)
                    .OrderBy(n => n, StringComparer.Ordinal).ToList());
        }

        var present = new HashSet<string>(modules.Select(m => m.Name), StringComparer.Ordinal);
        var importsOf = modules.ToDictionary(
            m => m.Name,
            m => (IReadOnlyList<string>)m.Imports.Select(i => i.ModulePath)
                // A module's own name in its import list is not another
                // module depending on it. It must not retire it as a root.
                .Where(path => path != m.Name && present.Contains(path))
                .Distinct(StringComparer.Ordinal).ToList(),
            StringComparer.Ordinal);

        var imported = new HashSet<string>(
            importsOf.Values.SelectMany(paths => paths), StringComparer.Ordinal);
        var importRoots = modules.Select(m => m.Name)
            .Where(name => !imported.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        var carriesCode = new HashSet<string>(
            modules.Where(m => ExpressionRootEnumerator.Enumerate(m).Any()).Select(m => m.Name),
            StringComparer.Ordinal);
        var programRoots = importRoots.Where(carriesCode.Contains).ToList();

        var closures = programRoots.ToDictionary(
            root => root,
            root => (IReadOnlyList<string>)Closure(root, importsOf)
                .OrderBy(name => name, StringComparer.Ordinal)
                .Select(name => fileOf[name]).ToList(),
            StringComparer.Ordinal);

        // A module no import root reaches sits in a component holding an
        // import cycle. Every member is imported, so none is a root. Without
        // this the whole component would be invisible to the count.
        var reached = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in importRoots)
            reached.UnionWith(Closure(root, importsOf));
        var orphans = present.Where(name => !reached.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        var orphanComponents = Components(orphans, importsOf);

        return new ProbeStructure(
            modules.Count, importRoots, programRoots, closures, orphanComponents, []);
    }

    private static List<IReadOnlyList<string>> Components(
        IReadOnlyList<string> members, Dictionary<string, IReadOnlyList<string>> importsOf)
    {
        var pool = new HashSet<string>(members, StringComparer.Ordinal);
        var groups = new List<IReadOnlyList<string>>();
        foreach (var start in members)
        {
            if (!pool.Remove(start))
                continue;
            var group = new List<string> { start };
            var pending = new Stack<string>();
            pending.Push(start);
            while (pending.Count > 0)
            {
                var here = pending.Pop();
                var touching = importsOf[here]
                    .Concat(pool.Where(other => importsOf[other].Contains(here)));
                foreach (var next in touching.ToList())
                {
                    if (pool.Remove(next))
                    {
                        group.Add(next);
                        pending.Push(next);
                    }
                }
            }
            group.Sort(StringComparer.Ordinal);
            groups.Add(group);
        }
        return groups;
    }

    private static HashSet<string> Closure(
        string root, Dictionary<string, IReadOnlyList<string>> importsOf)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { root };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            foreach (var next in importsOf[pending.Pop()])
            {
                if (seen.Add(next))
                    pending.Push(next);
            }
        }
        return seen;
    }
}

/// <summary>
/// Parsed <c>expected.txt</c>: a status line, an issue line, and an optional
/// <c>agreement-pin:</c> line. The status
/// line's codes depend on the status: <c>rejected</c> MUST pin the ONE
/// refusing Trulic diagnostic that must be among the errors (a bare
/// <c>rejected</c> would be satisfiable by any error); <c>invariant-violation</c>
/// MUST pin its Roslyn failure fingerprint — the exact sorted distinct CS ids
/// — so a probe whose bug is fixed but which a
/// different codegen regression re-breaks drifts visibly instead of staying
/// green under the same status word; <c>clean</c> takes no codes.
/// </summary>
internal sealed record ProbeManifest(
    string Status, IReadOnlyList<string> Codes, string Issue, string? AgreementPin = null)
{
    public string? RequiredCode => Status == "rejected" && Codes.Count > 0 ? Codes[0] : null;

    public static ProbeManifest Load(string path)
    {
        Assert.True(File.Exists(path), $"Probe manifest missing: {path}");
        string? status = null, issue = null, agreementPin = null;
        var codes = new List<string>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("status:", StringComparison.Ordinal))
            {
                Assert.True(status is null, $"{path}: duplicate 'status:' line.");
                var parts = line["status:".Length..].Trim()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                status = parts.Length > 0 ? parts[0] : null;
                codes.AddRange(parts.Skip(1));
            }
            else if (line.StartsWith("issue:", StringComparison.Ordinal))
            {
                Assert.True(issue is null, $"{path}: duplicate 'issue:' line.");
                issue = line["issue:".Length..].Trim();
            }
            else if (line.StartsWith("agreement-pin:", StringComparison.Ordinal))
            {
                Assert.True(agreementPin is null, $"{path}: duplicate 'agreement-pin:' line.");
                agreementPin = line["agreement-pin:".Length..].Trim();
                // The reason is the whole value of the marker. Without it
                // the line reads as a waiver. A reader cannot then tell a
                // deliberate pin from a directory nobody split.
                Assert.False(string.IsNullOrWhiteSpace(agreementPin),
                    $"{path}: 'agreement-pin:' must state a reason — what the several program " +
                    "roots pin together.");
            }
            else
            {
                // Fail fast on anything unrecognized — a malformed manifest
                // must never be able to masquerade as a probe regression.
                Assert.Fail($"{path}: unrecognized manifest line '{line}' — only 'status:', " +
                            "'issue:' and 'agreement-pin:' lines are allowed.");
            }
        }

        Assert.True(status is "clean" or "rejected" or "invariant-violation",
            $"{path}: status must be 'clean', 'rejected', or 'invariant-violation', " +
            $"where 'rejected' must be followed by the single refusing diagnostic " +
            $"code (\"rejected TRULIC2098\") and 'invariant-violation' must be followed " +
            $"by its Roslyn fingerprint (\"invariant-violation CS0103\"); was '{status}'.");
        Assert.False(string.IsNullOrWhiteSpace(issue), $"{path}: an 'issue: #NNN' line is required.");

        switch (status)
        {
            case "clean":
                Assert.True(codes.Count == 0,
                    $"{path}: 'clean' takes no diagnostic codes; found '{string.Join(" ", codes)}'.");
                break;

            case "rejected":
                // Exactly one pinned code: a bare 'rejected' would be
                // satisfiable by ANY semantic error, so removing the intended
                // diagnostic could not drift. The
                // pinned code is contains-matched — NOT exact-set like the
                // Roslyn fingerprint — because the diagnostic SET on an
                // invalid program legitimately grows as other analyzers
                // evolve; the probe's contract is "refused BY this
                // diagnostic", not "refused by exactly these".
                Assert.True(codes.Count == 1,
                    $"{path}: 'rejected' must pin exactly the one refusing diagnostic code " +
                    $"(\"rejected TRULIC2098\"); found '{string.Join(" ", codes)}'.");
                // Matched by string equality against the codes the run
                // actually produced, so an unknown one can never match —
                // without this check a typo ("TRULIC2O98", "[TRULIC2098]", a
                // retired code) would surface as a probe-classification
                // mismatch and read as a product regression rather than as
                // the manifest error it is.
                Assert.True(KnownDiagnosticCodes.Value.Contains(codes[0]),
                    $"{path}: '{codes[0]}' is not a diagnostic code declared in " +
                    $"{nameof(Trulic.Compiler.Diagnostics.DiagnosticCodes)}.");
                break;

            case "invariant-violation":
                Assert.True(codes.Count > 0,
                    $"{path}: 'invariant-violation' must pin its Roslyn fingerprint " +
                    "(the sorted distinct CS ids, e.g. \"invariant-violation CS0103\") so a " +
                    "changed failure mode cannot hide under the status word.");
                foreach (var c in codes)
                {
                    Assert.Matches(@"^CS\d{4}$", c);
                }
                break;
        }

        return new ProbeManifest(status!, codes, issue!, agreementPin);
    }

    internal static readonly Lazy<HashSet<string>> KnownDiagnosticCodes = new(() =>
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in typeof(Trulic.Compiler.Diagnostics.DiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string))
                codes.Add((string)field.GetRawConstantValue()!);
        }
        return codes;
    });

    public bool Matches(InvariantOutcome actual) => Status switch
    {
        // The fingerprint is matched as an exact set: a violation that gains
        // OR loses a failure mode must both drift.
        "invariant-violation" => actual.Status == Status
            && Codes.OrderBy(c => c, StringComparer.Ordinal)
                .SequenceEqual(actual.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal)),
        "rejected" => actual.Status == Status
            && (RequiredCode is null || actual.DiagnosticCodes.Contains(RequiredCode)),
        _ => actual.Status == Status,
    };

    public string Render() => Codes.Count == 0 ? Status : $"{Status} {string.Join(" ", Codes)}";
}

/// <summary>
/// The one classifier for the check-pass ⇒ emit-compiles invariant, shared by
/// the probe sweep and the construct matrix: parse (a parse failure is a
/// harness bug, not an outcome), analyze, and — only when analysis is clean —
/// emit and compile under Roslyn.
/// </summary>
internal static class InvariantClassifier
{
    public static InvariantOutcome Classify(IReadOnlyList<string> files) =>
        ClassifySources(files.Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList(),
            () => files.SelectMany(file => TrulicParser.Parse(File.ReadAllText(file)).ImplPaths
                    .Select(impl => Path.Combine(Path.GetDirectoryName(file)!, impl)))
                .Distinct(StringComparer.Ordinal).Select(path => (Path.GetFileName(path), File.ReadAllText(path))).ToList());

    public static InvariantOutcome ClassifySources(IReadOnlyList<(string Name, string Source)> sources,
        Func<IReadOnlyList<(string Name, string Source)>>? readHosts = null)
    {
        // Zero sources would analyse an empty set and compile an empty
        // assembly — a vacuous "clean": a probe whose
        // .trulic files were deleted (but whose directory survives in the
        // index) must fail loudly, not classify as clean.
        Assert.True(sources.Count > 0,
            "No .trulic sources to classify — an empty fixture is a harness/corpus error, " +
            "not a classifiable outcome.");

        var modules = new List<Trulic.Compiler.Ast.ModuleDecl>();
        foreach (var (name, source) in sources)
        {
            // A probe or matrix cell that does not parse tests nothing — the
            // "reports a diagnostic" arm of the invariant must never be
            // dischargeable by a syntax error in the fixture itself.
            try
            {
                modules.Add(TrulicParser.Parse(source));
            }
            catch (ParseException ex)
            {
                Assert.Fail($"Fixture '{name}' failed to PARSE — fix the fixture, this is not a " +
                            $"classifiable outcome: {ex.Message}");
            }
        }

        var analysis = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics;
        var analysisErrors = analysis
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        // Warnings are carried alongside the status rather than folded into it:
        // a WARNING-severity rule leaves the program legal, so "clean" stays the
        // right status, but a matrix cell that exists to pin such a rule has
        // nothing to assert without them. TRULIC2102 (#599) is the first such
        // code; folding it into the status would make every cell that pins it
        // claim the wrong intent for a program that stays legal.
        var warningCodes = analysis
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Warning)
            .Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        if (analysisErrors.Count > 0)
        {
            var codes = analysisErrors.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
            return new InvariantOutcome(
                "rejected", codes,
                string.Join(Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")),
                warningCodes);
        }

        // Emit through the canonical project pipeline:
        // production compiles CodeGenPipeline.EmitProject output — domain code
        // AND verification manifests, with project-wide ordering and hint
        // names — so classifying against CSharpEmitter alone would let a
        // manifest-only or orchestration-only emit regression classify clean.
        var emitted = Trulic.Compiler.CodeGen.CodeGenPipeline.EmitProject(
            modules,
            sources.Select(s => s.Name).ToList(),
            config: null).ToList();
        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        foreach (var host in readHosts?.Invoke() ?? [])
            trees.Add(CSharpSyntaxTree.ParseText(host.Source, path: HostInference.HostImplementationPrefix + host.Name));
        var compilation = RoslynReferences.CreateCompilation(trees, nrtStrict: true);
        var roslynErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (roslynErrors.Count == 0)
            return new InvariantOutcome("clean", [], "", warningCodes);

        var detail = string.Join(Environment.NewLine,
            roslynErrors.Take(10).Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}"));
        // The violation carries its failure identity — the sorted distinct
        // Roslyn IDs — so a baselined broken cell whose
        // failure MODE changes (original defect fixed, a different regression
        // introduced) drifts visibly instead of staying green under the same
        // status word. IDs, not full messages: spans and wording churn.
        var roslynIds = roslynErrors.Select(d => d.Id).Distinct()
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
        return new InvariantOutcome("invariant-violation", roslynIds, detail, warningCodes);
    }
}

internal sealed record InvariantOutcome(
    string Status,
    IReadOnlyList<string> DiagnosticCodes,
    string Detail,
    IReadOnlyList<string> WarningCodes)
{
    public InvariantOutcome(string status, IReadOnlyList<string> diagnosticCodes, string detail)
        : this(status, diagnosticCodes, detail, []) { }

    public string Render() =>
        DiagnosticCodes.Count == 0 ? Status : $"{Status} [{string.Join(", ", DiagnosticCodes)}]";

    /// <summary>
    /// The status plus the analysis warnings, for a cell that pins one. Kept
    /// separate from <see cref="Render"/> so an existing baseline key cannot
    /// move just because a cell happens to draw an unrelated warning.
    /// </summary>
    public string RenderWithWarnings() =>
        $"{Render()} warnings=[{string.Join(", ", WarningCodes)}]";
}
