using System.Collections.Generic;

namespace Trulic.Runtime;

public abstract record ExternFault
{
    private ExternFault() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// <see cref="Unexpected(string, string, string)"/> factory and <c>match</c>
    /// patterns — uses the declared variant name, matching the generated
    /// union/error layout (#402).
    /// </summary>
    public static class Variants
    {
        public sealed record Unexpected(string Extern, string ExceptionType, string Detail) : ExternFault
        {
            /// <summary>The fields its rendering shows, as a generated variant's
            /// <c>IDeclaredVariant.Payload</c> lists them (§3.1.2).</summary>
            internal IReadOnlyList<KeyValuePair<string, object?>> Payload => new KeyValuePair<string, object?>[]
            {
                new(nameof(Extern), Extern),
                new(nameof(ExceptionType), ExceptionType),
                new(nameof(Detail), Detail),
            };
        }
    }

    public static ExternFault Unexpected(string externName, string exceptionType, string detail) =>
        new Variants.Unexpected(externName, exceptionType, detail);
}
