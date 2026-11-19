using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #417: governance tags on function/transition parameters must emit the same
/// C# attributes as the equivalent shape-field tags, so a host enforcing (e.g.)
/// PII handling can reflect over parameter-level governance exactly as it does
/// over shape fields. <c>FunctionEmitter.BuildParameterList</c>
/// and <c>TransitionEmitter</c> must both read <c>ParamDecl.Tags</c>: a
/// <c>@PII</c>-tagged parameter that loses the tag in the emitted signature while a
/// <c>@PII</c>-tagged field carries it leaves the "surface in host artifacts"
/// contract only half-met (the tag in the doc JSON but not the C#).
/// <para>
/// These tests use only the module-level emitters so they exercise the same
/// path the real pipeline does (with a populated <see cref="EmitContext"/>).
/// </para>
/// </summary>
public class ParameterGovernanceTagTests
{
    private static ModuleDecl Parse(string src) => TrulicParser.Parse(src);

    private static string EmitFunction(ModuleDecl module)
    {
        var decl = module.Declarations.OfType<FunctionDecl>().First();
        return FunctionEmitter.Emit(decl, context: EmitContext.Build([module]));
    }

    private static string EmitShape(ModuleDecl module)
    {
        var decl = module.Declarations.OfType<ShapeDecl>().First();
        // First-declaration-wins, matching CSharpEmitter's tagLookup, so a
        // duplicate-tag fixture cannot make the test itself throw.
        var tagDecls = module.Declarations.OfType<TagDecl>()
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
        return ShapeEmitter.Emit(decl, tagDecls: tagDecls);
    }

    // The exact attribute prefix a `@PII` field emits (PII is `propagates`), and
    // the parameter form derived from it by swapping only the attribute target.
    // Pinning both bytes-for-byte is the guarantee field and parameter
    // governance stay identical.
    private const string FieldPiiAttrs =
        "[property: global::Trulic.Runtime.TrulicTagAttribute(\"PII\", Propagates = true)] [property: PII]";
    private static readonly string ParamPiiAttrs =
        FieldPiiAttrs.Replace("property:", "param:", StringComparison.Ordinal);

    [Fact]
    public void TaggedParameter_EmitsTagAttribute()
    {
        var code = EmitFunction(Parse("""
            module Test.Gov

            tag PII propagates

            pure Extract(email: @PII String): String {
              return email;
            }
            """));

        // Before #417 the parameter emitted as a bare `string email` with no
        // attribute; it must now carry both the runtime-inspection TrulicTag and
        // the typed per-tag attribute.
        Assert.Contains(ParamPiiAttrs, code, StringComparison.Ordinal);
        Assert.Contains($"{ParamPiiAttrs} string email", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ParameterTagAttributes_AreByteConsistentWithFieldTagAttributes()
    {
        // Same tag, same declaration, one shape field and one function param.
        var module = Parse("""
            module Test.Gov

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            pure Extract(email: @PII String): String {
              return email;
            }
            """);

        var shapeCode = EmitShape(module);
        var funcCode = EmitFunction(module);

        // The field carries `[property: ...]`; the parameter carries the same
        // payload under `[param: ...]`. The two differ only in the attribute
        // target keyword.
        Assert.Contains(FieldPiiAttrs, shapeCode, StringComparison.Ordinal);
        Assert.Contains(ParamPiiAttrs, funcCode, StringComparison.Ordinal);
        Assert.Equal(
            FieldPiiAttrs.Replace("property:", "param:", StringComparison.Ordinal),
            ParamPiiAttrs);
    }

    [Fact]
    public void TaggedParameter_WithBlocks_EmitsBlocksMetadata()
    {
        var code = EmitFunction(Parse("""
            module Test.Gov

            tag Secret propagates blocks [Logging]

            pure Load(token: @Secret String): String {
              return token;
            }
            """));

        Assert.Contains(
            "[param: global::Trulic.Runtime.TrulicTagAttribute(\"Secret\", Propagates = true, Blocks = new[] { \"Logging\" })] [param: Secret]",
            code, StringComparison.Ordinal);
    }

    [Fact]
    public void TaggedParameter_UnknownTag_EmitsNameOnly()
    {
        // A tag not declared in the visible set (no metadata) still surfaces its
        // name on the parameter, matching the field behaviour.
        var code = EmitFunction(Parse("""
            module Test.Gov

            pure Send(payload: @External String): String {
              return payload;
            }
            """));

        Assert.Contains("[param: global::Trulic.Runtime.TrulicTagAttribute(\"External\")] [param: External]", code, StringComparison.Ordinal);
    }

    [Fact]
    public void UntaggedParameter_EmitsNoAttribute()
    {
        var code = EmitFunction(Parse("""
            module Test.Gov

            pure Echo(value: String): String {
              return value;
            }
            """));

        Assert.DoesNotContain("[param:", code, StringComparison.Ordinal);
        Assert.Contains("string value", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TaggedTransitionParameter_EmitsTagAttribute()
    {
        var module = Parse("""
            module Test.Gov

            tag PII propagates

            union Status {
              Draft
              Sent
            }

            shape Message {
              Id: String
              Status: Status

              transitions on Status {
                Send(recipient: @PII String) {
                  Draft => Sent
                }
              }
            }
            """);

        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        // The emission's analysis types the block, as CSharpEmitter sets it.
        CommonEmitter.SetTypeAnalysis(Trulic.Compiler.Analysis.ModuleAnalysis.Build(module));
        string code;
        try
        {
            code = TransitionEmitter.Emit(shape, EmitContext.Build([module]));
        }
        finally
        {
            CommonEmitter.ClearEmissionContext();
        }

        Assert.Contains(ParamPiiAttrs, code, StringComparison.Ordinal);
        Assert.Contains($"{ParamPiiAttrs} string recipient", code, StringComparison.Ordinal);
    }
}
