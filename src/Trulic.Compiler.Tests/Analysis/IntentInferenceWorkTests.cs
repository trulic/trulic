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
            foreach (var module in project)
                Assert.True(IntentInferrer.InferEmits(module, project, lookup).ContainsKey(module.Name.Replace("Chain.M", "F")));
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
