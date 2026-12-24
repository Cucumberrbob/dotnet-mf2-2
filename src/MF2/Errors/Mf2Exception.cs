using System;

namespace MF2;

/// <summary>
/// Base class for all MessageFormat 2.0 processing errors. Carries the precise
/// source location (offset, line, column) of the failure so callers can surface
/// actionable diagnostics.
/// </summary>
public abstract class Mf2Exception : Exception
{
    /// <summary>The kind of error, per the MF2 specification.</summary>
    public Mf2ErrorType ErrorType { get; }

    /// <summary>Zero-based offset of the failure within <see cref="Source"/>.</summary>
    public int Offset { get; }

    /// <summary>Zero-based line of the failure.</summary>
    public int Line { get; }

    /// <summary>Zero-based column of the failure.</summary>
    public int Column { get; }

    /// <summary>The full source message the parser was processing.</summary>
    public new string Source { get; }

    protected Mf2Exception(Mf2ErrorType errorType, string source, int offset, string message)
        : base(message)
    {
        ErrorType = errorType;
        Source = source ?? string.Empty;
        Offset = offset < 0 ? 0 : (offset > Source.Length ? Source.Length : offset);
        (Line, Column) = ComputeLineColumn(Source, Offset);
    }

    /// <summary>True when this is a well-formedness (grammar) error.</summary>
    public virtual bool IsSyntaxError => ErrorType == Mf2ErrorType.SyntaxError;

    /// <summary>The kebab-case conformance name for this error type.</summary>
    public string ConformanceName => ErrorType.ConformanceName();

    private static (int Line, int Column) ComputeLineColumn(string source, int offset)
    {
        var line = 0;
        var col = 0;
        var limit = Math.Min(offset, source.Length);
        for (var i = 0; i < limit; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                col = 0;
            }
            else
            {
                col++;
            }
        }
        return (line, col);
    }

    public override string ToString()
        => $"{GetType().Name}: {Message} (at line {Line + 1}, column {Column + 1}; offset {Offset}; {ConformanceName})";
}

/// <summary>Raised when the input is not well-formed (a grammar violation).</summary>
public sealed class Mf2SyntaxException : Mf2Exception
{
    public Mf2SyntaxException(string source, int offset, string message)
        : base(Mf2ErrorType.SyntaxError, source, offset, message) { }
}

/// <summary>
/// Raised when a message is well-formed but violates a structural (data-model)
/// requirement of the specification.
/// </summary>
public sealed class Mf2DataModelException : Mf2Exception
{
    public Mf2DataModelException(Mf2ErrorType errorType, string source, int offset, string message)
        : base(errorType, source, offset, message)
    {
        if (errorType is Mf2ErrorType.SyntaxError)
            throw new ArgumentException("Data model errors must not use SyntaxError", nameof(errorType));
    }

    public override bool IsSyntaxError => false;
}
