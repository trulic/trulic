using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>What the statements of a body share as they are written: the result their returns build.</summary>
internal sealed partial class ExpressionEmitSession
{
    /// <summary>What the returns of one body build: the success and error types of its result, the functions whose
    /// rejections propagate through it, and the temporaries it has numbered.</summary>
    internal sealed class StatementFrame(
        string? returnType, string? errorType, IReadOnlyDictionary<string, string>? rejectingFunctions, int firstTemp = 0)
    {
        public string? ReturnType { get; } = returnType;

        public string? ErrorType { get; } = errorType;

        public IReadOnlyDictionary<string, string>? RejectingFunctions { get; } = rejectingFunctions;

        /// <summary>The number the next temporary of the body takes.</summary>
        public int Temps { get; set; } = firstTemp;
    }

    private static InvalidOperationException Unpaired(AstNode written, CoreNode core) =>
        new($"the {written.GetType().Name} at {written.Location} lowers to {core.GetType().Name}");

    /// <summary><paramref name="core"/> without the conversion or the landing of the slot it fills.</summary>
    private static CoreExpr Unwrapped(CoreExpr core) => core switch
    {
        CoreConversion conversion => Unwrapped(conversion.Operand),
        CoreLanding landing => Unwrapped(landing.Operand),
        _ => core,
    };

}
