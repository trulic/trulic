using System.Globalization;

namespace Trulic.Runtime;

/// <summary>
/// The rejection channel a <c>transitions</c> block owns (#744). A generated
/// transition entry returns <c>Result&lt;Self, TransitionRejection&lt;TState, TError&gt;&gt;</c>:
/// <see cref="NotAllowed"/> when the transition lists no arrow from the current
/// state, and <see cref="Rejected"/> when an arrow's <c>check … rejects</c>
/// refuses the move with a member of the author's error union
/// <typeparamref name="TError"/>. A block that declares no <c>check … rejects</c>
/// uses <see cref="NoRejection"/> for <typeparamref name="TError"/>. Nothing is
/// added to the author's error union.
/// </summary>
/// <typeparam name="TState">The state the block governs.</typeparam>
/// <typeparam name="TError">The author's error union, or <see cref="NoRejection"/>.</typeparam>
public abstract record TransitionRejection<TState, TError>
{
    private TransitionRejection() { }

    /// <summary>True when the transition lists no arrow from the current state.</summary>
    public bool IsNotAllowed => this is NotAllowed;

    /// <summary>The author's rejection, or the default when the transition was not allowed.</summary>
    public TError? RejectedError => this is Rejected rejected ? rejected.Error : default;

    /// <summary>The transition named by <see cref="Command"/> lists no arrow from <see cref="State"/>.</summary>
    public sealed record NotAllowed(TState State, string Command) : TransitionRejection<TState, TError>
    {
        /// <summary>Renders <c>NotAllowed(Draft, Ship)</c>.</summary>
        public override string ToString() =>
            $"NotAllowed({Internal.HostTypeNames.NameOf(State)}, {Command})";
    }

    /// <summary>An arrow's <c>check … rejects</c> refused the move with <see cref="Error"/>.</summary>
    public sealed record Rejected(TError Error) : TransitionRejection<TState, TError>
    {
        /// <summary>Renders the author's rejection.</summary>
        public override string ToString() => InvariantFormat.FormatValue(Error, null, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// The error type of a <see cref="TransitionRejection{TState, TError}"/> whose
/// block declares no <c>check … rejects</c>. It has no value, so such a block
/// rejects only with <see cref="TransitionRejection{TState, TError}.NotAllowed"/>.
/// </summary>
public sealed class NoRejection
{
    private NoRejection() { }
}
