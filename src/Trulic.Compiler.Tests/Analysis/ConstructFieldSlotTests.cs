using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>The fields of a construct of an imported generic shape, instantiated across modules: a reader that
/// binds a field reads the instance bound where it was resolved, never a type node respelled and bound again
/// in the module that reads it.</summary>
public class ConstructFieldSlotTests
{
    [Fact]
    public void An_instantiated_field_keeps_the_library_types_it_names_and_their_places()
    {
        var library = TrulicParser.Parse("""
            module SlotLib

            shape Foreign { Code: Integer }
            shape Pair<A, B> { First: A, Second: B }
            shape Box<T> { Entries: Pair<T, Foreign> }
            """);
        var app = TrulicParser.Parse("""
            module SlotApp

            import SlotLib { Box }

            shape Local { Note: String }
            shape Foreign { Other: String }

            pure Make(box: Box<Local>): Box<Local>
            {
              return box;
            }
            """);
        var analysis = ModuleAnalysis.Build(app, [app, library]);
        var written = Written("Box<Local>", app);
        var declared = ((ShapeDeclarationSyntax)library.Declarations.Single(d => d is ShapeDeclarationSyntax { Name: "Box" })).Fields.Single();
        var declaredType = declared.Type!;

        // The declared field is handed out as written, never respelled.
        var field = Assert.Single(analysis.ConstructFields(written)!);
        Assert.Equal(declaredType, field.Type.Syntax);

        var (slotField, slot) = Assert.Single(analysis.ConstructFieldSlots(written)!);
        Assert.Equal(declared, slotField.Syntax);
        var entries = Assert.IsType<ScopeType.Bound>(slot).Type;
        Assert.Equal(new BoundTypeIdentity.Declared("SlotLib", "Pair"), entries.Identity);
        Assert.Equal(declaredType.Location, entries.Location);
        Assert.Collection(entries.TypeArguments,
            local =>
            {
                Assert.Equal(new BoundTypeIdentity.Declared("SlotApp", "Local"), local.Identity);
                Assert.Equal(declaredType.TypeArgs[0].Location, local.Location);
            },
            foreign =>
            {
                Assert.Equal(new BoundTypeIdentity.Declared("SlotLib", "Foreign"), foreign.Identity);
                Assert.Equal(declaredType.TypeArgs[1].Location, foreign.Location);
            });
    }

    [Fact]
    public void An_instantiated_field_spelled_as_declared_reads_the_callers_type_not_the_parameter()
    {
        var library = TrulicParser.Parse("""
            module ParamLib

            shape Box<T> { Items: List<T> }
            """);
        var app = TrulicParser.Parse("""
            module ParamApp

            import ParamLib { Box }

            type T: Integer

            pure Make(box: Box<T>): Box<T>
            {
              return box;
            }
            """);
        var analysis = ModuleAnalysis.Build(app, [app, library]);

        var (_, slot) = Assert.Single(analysis.ConstructFieldSlots(Written("Box<T>", app))!);
        var items = Assert.IsType<ScopeType.Bound>(slot).Type;
        Assert.Equal(new BoundTypeIdentity.BuiltIn("List"), items.Identity);
        var element = Assert.Single(items.TypeArguments);
        Assert.Equal(new BoundTypeIdentity.Declared("ParamApp", "T"), element.Identity);
    }

    /// <summary>The type <paramref name="spelled"/> as the return type of <c>Make</c> in <paramref name="module"/>
    /// writes it.</summary>
    private static TypeReferenceSyntax Written(string spelled, ModuleDecl module)
    {
        var make = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Make");
        Assert.Equal(spelled, make.ReturnType!.Format());
        return make.ReturnType;
    }
}
