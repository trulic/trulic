using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

/// <summary>The function the SMT encoder reads for a <see cref="CheckOwner"/>. The encoder encodes a
/// <see cref="FunctionDecl"/>, so it reads a checked type as the pure predicate over the type's inputs with the
/// type's checks and an empty body. This is the only place where a check owner becomes syntax. It goes when the
/// encoder walks the typed IR (#1651).</summary>
internal static class EncodedOwner
{
    internal static FunctionDecl Of(CheckOwner owner) => owner.Function
        ?? new FunctionDecl(FunctionKind.Pure, owner.Name,
            owner.Inputs.Select(input => new ParamDecl(input.Name, input.Type, [], input.Location)).ToArray(),
            TypeRef.Simple("Boolean"), null, [], owner.Checks, owner.VerifyBlocks, new Block([], null, owner.Location), null, [],
            owner.Location)
        { Visibility = owner.Visibility };
}
