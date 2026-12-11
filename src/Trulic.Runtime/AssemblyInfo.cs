using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Trulic.Compiler.Tests")]
// The Core-IR evaluator (ADR-0049) builds values of declared types that state their emitted type names through
// IEvaluatedValue, and the verification executor reads those names where it reads a CLR type's.
[assembly: InternalsVisibleTo("Trulic.Compiler")]
[assembly: InternalsVisibleTo("Trulic.Verification.Execution")]
