using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #634. A qualified call target reads what its callee rejects from the
/// visible-scope registry <c>BuildCalleeParams</c> builds beside the parameter
/// map, never from the project-wide rejection map.
/// <para>
/// The two are paired by IDENTITY: <c>SetCalleeParams</c> keeps the rejects
/// companion only when it is handed back the very map that build produced. A
/// caller that supplies a hand-built parameter map is describing a scope this
/// class did not measure, and a stale companion would answer for the previous
/// one — so the companion is dropped and a qualified target declines.
/// </para>
/// <para>
/// These are the only tests that reach the pairing. Both production callers
/// inline <c>SetCalleeParams(BuildCalleeParams(…))</c>, so the clearing branch
/// cannot fire through the pipeline, and removing it leaves the E2E suites
/// green.
/// </para>
/// </summary>
public class CalleeRejectsRegistryTests : IDisposable
{
    public void Dispose()
    {
        // The registries are ThreadStatic; leaving them set would leak into
        // every later emitter test on this thread.
        ExpressionEmitter.ClearRegistries();
        GC.SuppressFinalize(this);
    }

    /// <summary>The caller's `let` is written with the target already qualified
    /// into the emitted functions class — the shape <c>UfcsRewriter</c> produces
    /// for every imported callee, and for a same-module one outside a function
    /// body.</summary>
    private const string Source = """
        module Test.Rejects

        error E {
          Bad(Why: String)
        }

        pure Risky(n: Integer): Integer rejects E {
          return n * 2;
        }

        pure Caller(n: Integer): Integer rejects E {
          let safe = RejectsFunctions.Risky(n);
          return safe;
        }
        """;

    private const string PropagationTemp = "@__trulic_r0";

    private static ModuleDecl Module => TrulicParser.Parse(Source);

    private static string EmitCallerBody()
    {
        var caller = Module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Caller");
        return ExpressionEmitter.EmitBlock(
            caller.Body!, "    ", "long", "E",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Risky"] = "E" });
    }

    /// <summary>The scope as the emitter hands it over: every visible
    /// declaration WITH the module that declared it, because a callee's
    /// `rejects` clause resolves in its own module's scope.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<ParamDecl>> BuildFromScope()
    {
        var module = Module;
        return ExpressionEmitter.BuildCalleeParams(
            module.Declarations.Select(decl => ((AstNode)decl, module)),
            module, [module], null);
    }

    [Fact]
    public void ABuiltParameterMap_CarriesTheRejectsCompanion_AndPropagates()
    {
        ExpressionEmitter.SetCalleeParams(BuildFromScope());

        Assert.Contains(PropagationTemp, EmitCallerBody(), StringComparison.Ordinal);
    }

    [Fact]
    public void AHandBuiltParameterMap_DropsTheCompanion_AndDeclines()
    {
        // Build first, so a companion EXISTS to go stale — without this the
        // decline would happen for the trivial reason that nothing was ever
        // built, and the test could not tell the pairing from its absence.
        ExpressionEmitter.SetCalleeParams(BuildFromScope());
        Assert.Contains(PropagationTemp, EmitCallerBody(), StringComparison.Ordinal);

        var risky = Module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Risky");
        var handBuilt = new Dictionary<string, IReadOnlyList<ParamDecl>>(StringComparer.Ordinal)
        {
            ["Risky"] = risky.Params,
        };
        ExpressionEmitter.SetCalleeParams(handBuilt);

        Assert.DoesNotContain(PropagationTemp, EmitCallerBody(), StringComparison.Ordinal);
    }

    /// <summary>With no registry at all a qualified target has nothing to
    /// resolve against, which is the same decline by a different route — the
    /// case an emitter test that never touches the registries hits.</summary>
    [Fact]
    public void NoParameterMap_Declines()
    {
        ExpressionEmitter.ClearRegistries();

        Assert.DoesNotContain(PropagationTemp, EmitCallerBody(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CalendarShiftFault", false)]
    [InlineData("DaylightSavingFault", false)]
    [InlineData("ExternFault", true)]
    public void AQualifiedRuntimeChannel_HasOneIdentityAcrossModules(
        string channel, bool syntheticExternChannel)
    {
        var risky = syntheticExternChannel
            ? "public extern Risky(n: Integer): Integer"
            : $"pure Risky(n: Integer): Integer rejects {channel} {{ return n; }}";
        var prefix = syntheticExternChannel
            ? "extern module Test.Rejects impl \"Test.impl.cs\""
            : "module Test.Rejects";
        var module = TrulicParser.Parse($$"""
            {{prefix}}
            {{risky}}
            pure Caller(n: Integer): Integer rejects {{channel}} {
              let safe = RejectsFunctions.Risky(n);
              return safe;
            }
            """);
        var caller = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Caller");
        var parameters = ExpressionEmitter.BuildCalleeParams(
            module.Declarations.Select(decl => ((AstNode)decl, module)),
            module, [module], null);
        ExpressionEmitter.SetCalleeParams(parameters);

        var body = ExpressionEmitter.EmitBlock(
            caller.Body!, "    ", "long", channel,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Risky"] = channel });

        Assert.Contains(PropagationTemp, body, StringComparison.Ordinal);
    }
}
