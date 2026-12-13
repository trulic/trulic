using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class CheckOwners
{
    public static string CheckTarget(string module, string name) => CallGraph.CheckNodeKey(module, name);

    public static string Target(ModuleDecl module, FunctionDecl function) =>
        function.IsCheckOwnerProjection ? CheckTarget(module.Name, function.Name) : module.Name + "." + function.Name;

    public static string DeclarationTarget(string target) => target.StartsWith("check:", System.StringComparison.Ordinal) ? target.Substring(6) : target;

    public static string LocalTarget(string target) =>
        (target.StartsWith("check:", System.StringComparison.Ordinal) ? "check:" : "") + target.Substring(target.LastIndexOf('.') + 1);

    public static IEnumerable<FunctionDecl> Functions(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDecl function) { yield return function; continue; }
            var checks = declaration switch
            {
                TypeAliasDecl alias => alias.Checks,
                ShapeDecl shape => shape.Checks,
                EntityDecl entity => entity.Checks,
                _ => null,
            };
            if (checks is not { Count: > 0 }) continue;
            var name = declaration switch { TypeAliasDecl a => a.Name, ShapeDecl s => s.Name, EntityDecl e => e.Name, _ => "" };
            var parameters = declaration switch
            {
                TypeAliasDecl alias => new[] { new ParamDecl("value", alias.BaseType, [], alias.Location) },
                ShapeDecl shape => shape.Fields.Select(f => new ParamDecl(f.Name, f.Type, [], f.Location)).ToArray(),
                EntityDecl entity => entity.Fields.Select(f => new ParamDecl(f.Name, f.Type, [], f.Location)).ToArray(),
                _ => [],
            };
            yield return new FunctionDecl(FunctionKind.Pure, name, parameters, TypeRef.Simple("Boolean"), null,
                [], checks, declaration is TypeAliasDecl own ? own.VerifyBlocks : [], new Block([], null, declaration.Location), null, [], declaration.Location)
                { IsCheckOwnerProjection = true, Visibility = declaration switch { TypeAliasDecl a => a.Visibility, ShapeDecl s => s.Visibility, EntityDecl e => e.Visibility, _ => Visibility.Public } };
        }
    }
}
