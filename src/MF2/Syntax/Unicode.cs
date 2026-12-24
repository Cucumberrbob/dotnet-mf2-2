using System;

namespace MF2.Syntax;

/// <summary>
/// Unicode classification helpers implementing the MF2 grammar's <c>name</c>, <c>ws</c>
/// and <c>bidi</c> productions precisely, including astral code points (surrogate pairs).
/// </summary>
internal static class Unicode
{
    /// <summary>
    /// True for the full Unicode <c>WSpace</c> set that the grammar excludes from
    /// <c>name-start</c>. This is deliberately wider than the grammar's <c>ws</c>
    /// production: e.g. U+2003 EM SPACE is excluded from names but is <em>not</em>
    /// structural whitespace and is ordinary text inside a pattern.
    /// </summary>
    public static bool IsWhitespace(int cp)
        => cp is 0x20 or 0x09 or 0x0A or 0x0D
        || cp == 0x1680
        || (cp >= 0x2000 && cp <= 0x200A)
        || cp is 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000;

    /// <summary>
    /// True for the grammar's <c>ws</c> production exactly:
    /// SP, HTAB, LF, CR and U+3000 IDEOGRAPHIC SPACE. Used for the
    /// optional (<c>o</c>) and required (<c>s</c>) whitespace productions.
    /// </summary>
    public static bool IsGrammarWhitespace(int cp)
        => cp is 0x20 or 0x09 or 0x0A or 0x0D or 0x3000;

    /// <summary>
    /// True for the grammar's <c>bidi</c> production exactly:
    /// U+061C, U+200E, U+200F and U+2066–U+2069. (The embedding controls
    /// U+202A–U+202E are excluded from names but are not <c>bidi</c> tokens.)
    /// </summary>
    public static bool IsGrammarBidi(int cp)
        => cp is 0x061C or 0x200E or 0x200F
        || (cp >= 0x2066 && cp <= 0x2069);

    /// <summary>
    /// True for bidi controls excluded from <c>name-start</c>: the grammar
    /// <c>bidi</c> marks plus the embedding/override controls U+202A–U+202E.
    /// </summary>
    public static bool IsBidi(int cp)
        => IsGrammarBidi(cp)
        || (cp >= 0x202A && cp <= 0x202E);

    /// <summary>True for Unicode non-characters (excluded from identifiers).</summary>
    public static bool IsNonCharacter(int cp)
        => (cp >= 0xFDD0 && cp <= 0xFDEF)
        || (cp & 0xFFFE) == 0xFFFE;

    /// <summary>True for a UTF-16 surrogate code unit.</summary>
    public static bool IsSurrogate(int cp) => cp >= 0xD800 && cp <= 0xDFFF;

    /// <summary>True for a code point that may begin an MF2 <c>name</c> (a <c>name-start</c>).</summary>
    public static bool IsNameStart(int cp)
    {
        if (cp < 0x80)
            return (cp >= 'A' && cp <= 'Z') || (cp >= 'a' && cp <= 'z') || cp is (int)'+' or (int)'_';
        if (cp <= 0x9F || cp == 0xA0 || cp > 0x10FFFF) return false;
        if (IsBidi(cp) || IsWhitespace(cp) || IsSurrogate(cp) || IsNonCharacter(cp)) return false;
        // Every other code point >= 0xA1 is a valid name-start per the grammar's ranges.
        return true;
    }

    /// <summary>True for a code point that may continue a <c>name</c> (a <c>name-char</c>).</summary>
    public static bool IsNameChar(int cp)
    {
        if (cp < 0x80)
            return IsNameStart(cp) || (cp >= '0' && cp <= '9') || cp is (int)'-' or (int)'.';
        // Above the ASCII range, name-char == name-start (no non-ASCII digits / '-' / '.' are allowed).
        return IsNameStart(cp);
    }

    /// <summary>Appends a code point (handling surrogate pairs) to a <see cref="System.Text.StringBuilder"/>.</summary>
    public static void AppendCodePoint(System.Text.StringBuilder sb, int cp)
    {
        if (cp <= 0xFFFF)
        {
            sb.Append((char)cp);
        }
        else
        {
            // Manual surrogate-pair emission avoids the allocation in ConvertFromUtf32.
            cp -= 0x10000;
            sb.Append((char)(0xD800 + (cp >> 10)));
            sb.Append((char)(0xDC00 + (cp & 0x3FF)));
        }
    }
}
