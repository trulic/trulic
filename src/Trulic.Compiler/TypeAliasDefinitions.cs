using System.Collections.Generic;

namespace Trulic.Compiler
{
    /// <summary>
    /// Provides a single source of truth for Trulic type mappings to C# types.
    /// Used by both code generation and runtime to ensure consistency.
    /// </summary>
    public static class TypeAliasDefinitions
    {
        /// <summary>
        /// Gets the complete list of type alias using directives for code generation.
        /// These must match the global usings in Trulic.Runtime.Primitives.cs
        /// </summary>
        public static IEnumerable<string> GetTypeAliasUsings()
        {
            // Core primitives (System Backend - Default)
            yield return "using TrulicInteger = System.Int64;";
            yield return "using TrulicDecimal = System.Decimal;";
            yield return "using TrulicByte = System.Byte;";
            yield return "using TrulicBoolean = System.Boolean;";
            yield return "using TrulicString = System.String;";
            
            // Date/Time types (System Backend - Default)
            yield return "using TrulicDate = System.DateOnly;";
            yield return "using TrulicTime = System.TimeOnly;";
            yield return "using TrulicDateTime = System.DateTimeOffset;";
            yield return "using TrulicZonedDate = System.DateTimeOffset;";
            yield return "using TrulicDuration = System.TimeSpan;";
            
            // Identity types
            yield return "using TrulicUuid = System.Guid;";
            yield return "using TrulicSeed = Trulic.Runtime.TrulicSeed;";
            
            // Physical unit types (backed by UnitsNet when available)
            yield return "using TrulicWeight = Trulic.Runtime.TrulicWeight;";
            yield return "using TrulicLength = Trulic.Runtime.TrulicLength;";
            yield return "using TrulicVolume = Trulic.Runtime.TrulicVolume;";
        }
    }
}
