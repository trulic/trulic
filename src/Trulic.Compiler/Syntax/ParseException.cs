namespace Trulic.Compiler.Syntax;

/// <summary>
/// Exception thrown when parsing fails through the throwing entry points
/// (<see cref="TrulicParser.Parse"/> and the single-construct parse methods).
/// Carries the first diagnostic's message and source location.
/// </summary>
public class ParseException : Exception
{
    public int Line { get; }
    public int Column { get; }

    public ParseException(string message, int line = 0, int column = 0) : base(message)
    {
        Line = line;
        Column = column;
    }
}
