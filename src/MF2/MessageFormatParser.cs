using MF2.DataModel;
using MF2.Syntax;

namespace MF2;

/// <summary>
/// Public entry point for parsing MessageFormat 2.0 source into the data model.
/// Parsing is a single pass over the source followed by data-model validation;
/// both stages report precise source locations via <see cref="Mf2Exception"/>.
/// </summary>
public static class MessageFormatParser
{
    /// <summary>
    /// Parses and validates an MF2 message.
    /// </summary>
    /// <param name="source">The message source text.</param>
    /// <returns>The parsed <see cref="Message"/> data model.</returns>
    /// <exception cref="Mf2SyntaxException">The source is not well-formed.</exception>
    /// <exception cref="Mf2DataModelException">The source is well-formed but not valid.</exception>
    public static Message Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var message = new Parser(source).Parse();
        Validator.Validate(message, source);
        return message;
    }

    /// <summary>Non-throwing parse: returns false (and the error) instead of throwing
    /// on ill-formed or invalid input.</summary>
    public static bool TryParse(string source, out Message? message, out Mf2Exception? error)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            message = Parse(source);
            error = null;
            return true;
        }
        catch (Mf2Exception ex)
        {
            message = null;
            error = ex;
            return false;
        }
    }
}
