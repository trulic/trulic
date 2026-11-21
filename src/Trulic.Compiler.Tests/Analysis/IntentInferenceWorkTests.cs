using System.Collections;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class IntentInferenceWorkTests
{
    [Theory]
    [InlineData("")]
    [InlineData("import Lib.Events { State }")]
    [InlineData("import Lib.Events { Identity }")]
    public void NoVisibleDirectEmits_DoesNotScanTheProjectForBinding(string import)
    {
        var library = TrulicParser.Parse("""
            module Lib.Events
            union State { Ready }
            pure EmitEvent(): Integer { emit State.Ready; return 1; }
            pure Identity(value: Integer): Integer { return value; }
            """);
        var app = TrulicParser.Parse($$"""
            module App.Use
            {{import}}
            pure Read(value: Integer): Integer { return value; }
            pure Forward(value: Integer): Integer { return Read(value); }
            """);
        ModuleDecl[] modules = [app, library];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        var observed = new ObservedModules(modules);

        var inferred = IntentInferrer.InferEmits(app, observed, lookup);

        Assert.Empty(inferred);
        Assert.Equal(0, observed.ProjectScans);
    }

    [Fact]
    public void VisibleDirectEmits_KeepTheCompletePropagationMapAndBindingPath()
    {
        var library = TrulicParser.Parse("""
            module Lib.Events
            union State { Ready }
            pure EmitEvent(): Integer { emit State.Ready; return 1; }
            """);
        var app = TrulicParser.Parse("""
            module App.Use
            import Lib.Events
            pure Read(): Integer { return EmitEvent(); }
            pure Forward(): Integer { return Read(); }
            pure Identity(value: Integer): Integer { return value; }
            """);
        ModuleDecl[] modules = [app, library];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        var observed = new ObservedModules(modules);

        var inferred = IntentInferrer.InferEmits(app, observed, lookup);

        Assert.Equal(
            new[] { ("Forward", "State"), ("Read", "State") },
            inferred.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (pair.Key, pair.Value)).ToArray());
        Assert.True(observed.ProjectScans > 0);
    }

    /// <summary>
    /// An imported function that emits only through its own call makes its
    /// caller emit: the fixed point spans modules (#1374). The importer
    /// marked only callers of an imported function whose body held an
    /// `emit`.
    /// </summary>
    [Fact]
    public void AnImportedTransitiveEmitter_MakesItsCallerEmit()
    {
        var library = TrulicParser.Parse("""
            module Lib.Events
            union State { Ready }
            pure EmitEvent(): Integer { emit State.Ready; return 1; }
            pure Relay(): Integer { return EmitEvent(); }
            pure Identity(value: Integer): Integer { return value; }
            """);
        var app = TrulicParser.Parse("""
            module App.Use
            import Lib.Events
            pure Read(): Integer { return Relay(); }
            pure Keep(value: Integer): Integer { return Identity(value); }
            """);
        ModuleDecl[] modules = [app, library];

        var inferred = IntentInferrer.InferEmits(app, modules, UfcsRewriter.BuildModuleLookup(modules));

        Assert.Equal(["Read"], inferred.Keys);
    }

    /// <summary>
    /// A project pass answers each module once, however many consumers ask
    /// and however deep the import chain (#1374). Each `InferEmits` call
    /// recomputed its whole import closure, so asking every module of a chain
    /// of N computed N(N+1)/2 answers, and each built an analysis. A second
    /// pass over the same modules reuses every answer; a pass over an edited
    /// module recomputes that module and the modules that import it.
    /// </summary>
    [Fact]
    public void AProjectPass_AnswersEachModuleOnce()
    {
        const int Depth = 12;
        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse("""
                module Chain.M0
                union State { Ready }
                pure F0(): Integer { emit State.Ready; return 1; }
                """),
        };
        for (var i = 1; i < Depth; i++)
        {
            modules.Add(TrulicParser.Parse($$"""
                module Chain.M{{i}}
                import Chain.M{{i - 1}}
                pure F{{i}}(): Integer { return F{{i - 1}}(); }
                """));
        }

        int Pass(IReadOnlyList<ModuleDecl> project)
        {
            var lookup = UfcsRewriter.BuildModuleLookup(project);
            var before = IntentInferrer.ComputedAnswers;
            var scansBefore = IntentInferrer.ExternScans;
            foreach (var module in project)
                Assert.True(IntentInferrer.InferEmits(module, project, lookup).ContainsKey(module.Name.Replace("Chain.M", "F")));
            // The modules that declare an extern are found once per lookup.
            Assert.Equal(1, IntentInferrer.ExternScans - scansBefore);
            return IntentInferrer.ComputedAnswers - before;
        }

        Assert.Equal(Depth, Pass(modules));
        Assert.Equal(0, Pass(modules));

        var edited = modules.ToList();
        edited[Depth - 3] = TrulicParser.Parse($$"""
            module Chain.M{{Depth - 3}}
            import Chain.M{{Depth - 4}}
            pure F{{Depth - 3}}(): Integer { return F{{Depth - 4}}() + 1; }
            """);
        Assert.Equal(3, Pass(edited));
    }

    /// <summary>
    /// Under an import cycle (A and B import each other), an answer that
    /// read a module still being answered is partial, and so is every answer
    /// that reads it later in the same call: C, outside the cycle, read B's
    /// partial answer and was kept as emitting nothing. A later call for C
    /// computes it again and finds that it emits.
    /// </summary>
    [Fact]
    public void AnAnswerThatReadsAPartialAnswer_IsNotKept()
    {
        ModuleDecl[] modules =
        [
            TrulicParser.Parse("""
                module Cycle.A
                import Cycle.B
                union E { X }
                pure Ea(): Integer { emit E.X; return 1; }
                pure Fa(): Integer { return Ea(); }
                pure Ga(): Integer { return Fb(); }
                """),
            TrulicParser.Parse("""
                module Cycle.B
                import Cycle.A
                pure Fb(): Integer { return Fa(); }
                """),
            TrulicParser.Parse("""
                module Cycle.C
                import Cycle.B
                pure Fc(): Integer { return Fb(); }
                """),
            TrulicParser.Parse("""
                module Cycle.X
                import Cycle.A
                import Cycle.C
                pure Fx(): Integer { return Fa() + Fc(); }
                """),
        ];
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        IntentInferrer.InferEmits(modules[3], modules, lookup);

        var before = IntentInferrer.ComputedAnswers;
        var c = IntentInferrer.InferEmits(modules[2], modules, lookup);

        Assert.True(IntentInferrer.ComputedAnswers > before, "C's partial answer was kept");
        Assert.Equal(["Fc"], c.Keys);
    }

    /// <summary>
    /// Two modules named `N`: the lookup holds the first, and the second
    /// reaches it through `X`. The second's answer reads the first, so an
    /// edit of the first computes the second again. Its inputs recorded the
    /// name `N` once, for itself, so the edit left them the same and the old
    /// answer was reused.
    /// </summary>
    [Fact]
    public void ADuplicateModuleName_RecordsTheModuleTheLookupReaches()
    {
        IReadOnlyDictionary<string, string> SecondAnswer(string first)
        {
            ModuleDecl[] modules =
            [
                TrulicParser.Parse(first),
                Second,
                Through,
            ];
            return IntentInferrer.InferEmits(modules[1], modules, UfcsRewriter.BuildModuleLookup(modules));
        }

        Assert.Equal(["Fd"], SecondAnswer("""
            module Dup.N
            union E { X }
            pure G(): Integer { emit E.X; return 1; }
            """).Keys);
        Assert.Empty(SecondAnswer("""
            module Dup.N
            pure G(): Integer { return 1; }
            """));
    }

    private static readonly ModuleDecl Second = TrulicParser.Parse("""
        module Dup.N
        import Dup.X
        pure Fd(): Integer { return Fx(); }
        """);

    private static readonly ModuleDecl Through = TrulicParser.Parse("""
        module Dup.X
        import Dup.N
        pure Fx(): Integer { return G(); }
        """);

    /// <summary>
    /// A kept answer does not hold the modules it read alive: an old version
    /// of an imported module can be collected while the importer, and its
    /// kept answer, live on. A collected input can never match a new module.
    /// </summary>
    [Fact]
    public void AKeptAnswer_DoesNotHoldAnOldImportAlive()
    {
        var importer = TrulicParser.Parse("""
            module Weak.App
            import Weak.Lib
            pure Read(): Integer { return Relay(); }
            """);
        var old = KeepAnAnswerReading(importer);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(old.TryGetTarget(out _), "the kept answer held the old import alive");
        GC.KeepAlive(importer);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<ModuleDecl> KeepAnAnswerReading(ModuleDecl importer)
    {
        var library = TrulicParser.Parse("""
            module Weak.Lib
            union State { Ready }
            pure EmitEvent(): Integer { emit State.Ready; return 1; }
            pure Relay(): Integer { return EmitEvent(); }
            """);
        ModuleDecl[] modules = [importer, library];
        Assert.Equal(["Read"], IntentInferrer.InferEmits(importer, modules, UfcsRewriter.BuildModuleLookup(modules)).Keys);
        return new WeakReference<ModuleDecl>(library);
    }

    [Theory]
    [InlineData("union State { Ready }", "State")]
    [InlineData("", "Missing")]
    public void DirectEmit_PropagatesThroughACycleAndKeepsUnresolvedTargetBehavior(
        string declaration, string target)
    {
        var module = TrulicParser.Parse($$"""
            module App.Cycle
            {{declaration}}
            pure EmitEvent(): Integer { emit {{target}}.Ready; return 1; }
            pure Read(): Integer { return Forward(); }
            pure Forward(): Integer { return Read() + EmitEvent(); }
            pure Identity(value: Integer): Integer { return value; }
            """);

        var inferred = IntentInferrer.InferEmits(module);

        Assert.Equal(
            new[] { ("EmitEvent", target), ("Forward", target), ("Read", target) },
            inferred.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (pair.Key, pair.Value)).ToArray());
    }

    private sealed class ObservedModules(ModuleDecl[] modules) : IReadOnlyList<ModuleDecl>
    {
        public int ProjectScans { get; private set; }
        public int Count => modules.Length;
        public ModuleDecl this[int index]
        {
            get
            {
                ProjectScans++;
                return modules[index];
            }
        }

        public IEnumerator<ModuleDecl> GetEnumerator()
        {
            ProjectScans++;
            return ((IEnumerable<ModuleDecl>)modules).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
