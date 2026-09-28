using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TagEmitterTests
{
    private static string EmitTag(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<TagDecl>().First();
        return TagEmitter.Emit(decl);
    }

    [Fact]
    public void SimpleTag_GeneratesSealedAttributeClass()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Public
            """);

        Assert.Contains("sealed class PublicAttribute : global::System.Attribute", code);
    }

    [Fact]
    public void TagWithPropagates_GeneratesPropagatesProperty()
    {
        var code = EmitTag("""
            module Test.Tags
            tag PII propagates
            """);

        Assert.Contains("sealed class PIIAttribute : global::System.Attribute", code);
        Assert.Contains("public bool Propagates => true", code);
    }

    [Fact]
    public void TagWithFields_GeneratesConstructorParametersAndProperties()
    {
        var code = EmitTag("""
            module Test.Tags
            tag DataOwner {
              Team: String
              Contact: String
            }
            """);

        Assert.Contains("DataOwnerAttribute", code);
        Assert.Contains("string team", code);
        Assert.Contains("string contact", code);
        Assert.Contains("public string Team { get; }", code);
        Assert.Contains("public string Contact { get; }", code);
    }

    [Fact]
    public void TagWithBlocks_GeneratesAttributeUsageAnnotation()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Secret propagates blocks [Logging]
            """);

        Assert.Contains("[global::System.AttributeUsageAttribute(", code);
        Assert.Contains("AllowMultiple = false", code);
    }

    [Fact]
    public void TagWithBlocks_GeneratesBlocksProperty()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Secret propagates blocks [Logging]
            """);

        Assert.Contains("public string[] Blocks", code);
        Assert.Contains("\"Logging\"", code);
    }

    [Fact]
    public void TagWithMultipleBlocks_GeneratesAllChannelNames()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Restricted propagates blocks [Logging, Audit]
            """);

        Assert.Contains("\"Logging\"", code);
        Assert.Contains("\"Audit\"", code);
    }

    [Fact]
    public void TagWithoutBlocks_NoBlocksProperty()
    {
        var code = EmitTag("""
            module Test.Tags
            tag PII propagates
            """);

        Assert.DoesNotContain("Blocks", code);
    }

    [Fact]
    public void SimpleTag_DefaultAttributeTargets()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Public
            """);

        // #417: the generated tag attribute is valid on properties (record
        // fields), parameters (function/transition params), and classes
        // (type-level tags).
        Assert.Contains(
            "[global::System.AttributeUsageAttribute(global::System.AttributeTargets.Property | global::System.AttributeTargets.Parameter | global::System.AttributeTargets.Class, AllowMultiple = false)]",
            code);
    }

    [Fact]
    public void TagWithoutPropagates_NoPropagatesProperty()
    {
        var code = EmitTag("""
            module Test.Tags
            tag Public
            """);

        Assert.DoesNotContain("Propagates", code);
    }

    [Fact]
    public void TagWithFieldsNoPropagates_NoPropagatesProperty()
    {
        var code = EmitTag("""
            module Test.Tags
            tag DataOwner {
              Team: String
            }
            """);

        Assert.DoesNotContain("Propagates", code);
    }
}
