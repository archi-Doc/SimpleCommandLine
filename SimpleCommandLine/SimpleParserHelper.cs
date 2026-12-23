// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Arc;

#pragma warning disable SA1124 // Do not use regions

namespace SimpleCommandLine;

/// <summary>
/// Splits, normalizes, and inspects command-line text and argument arrays.
/// </summary>
public static class SimpleParserHelper
{
    #region FieldAndProperty

    private const int InitialStackSize = 32;
    private const int SeparatorMark = -1; // Marks a range as the separator string.

    private static readonly IFormatProvider DefaultFormatProvider = CultureInfo.InvariantCulture;
    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;
    private static string? commandlineArguments;

    /// <summary>
    /// Gets the converters used to parse an argument into a primitive type.<br/>
    /// A converter returns <see langword="null"/> when the argument cannot be converted (no exception is thrown).
    /// </summary>
    internal static Dictionary<Type, Func<ReadOnlySpan<char>, object?>> TypeConverters { get; } = new(16)
    {
        { typeof(bool), static x => bool.TryParse(x, out var v) ? (v ? BoxedTrue : BoxedFalse) : null },
        { typeof(sbyte), static x => sbyte.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(byte), static x => byte.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(short), static x => short.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(ushort), static x => ushort.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(int), static x => int.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(uint), static x => uint.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(long), static x => long.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(ulong), static x => ulong.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(float), static x => float.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(double), static x => double.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(decimal), static x => decimal.TryParse(x, DefaultFormatProvider, out var v) ? v : null },
        { typeof(char), static x => x.Length > 0 ? x[0] : null },
    };

    #endregion

    /// <summary>
    /// Joins a collection of strings with space separators.
    /// </summary>
    /// <remarks>Does not quote or escape values; the result may not preserve argument boundaries when parsed again.</remarks>
    /// <param name="values">The collection of strings to join.</param>
    /// <returns>A single string containing all values joined with spaces.</returns>
    public static string JoinWithSpace(this IEnumerable<string> values)
    {
        return string.Join(' ', values);
    }

    /// <summary>
    /// Trims whitespace and removes the surrounding braces or quotes from the input string.
    /// </summary>
    /// <param name="input">The input string.</param>
    /// <returns>The trimmed string, unwrapped if it is enclosed in braces or in unescaped quotes.</returns>
    /// <remarks>Also trims whitespace inside braces and single or double quotes; triple-quoted content is preserved.</remarks>
    public static string TrimQuotesAndBraces(this string input)
    {
        var span = TrimQuotesAndBraces(input.AsSpan());
        return span.Length == input.Length ? input : span.ToString();
    }

    /// <summary>
    /// Trims whitespace and removes the surrounding braces or quotes from the input span.
    /// </summary>
    /// <param name="input">The input span.</param>
    /// <returns>The trimmed span, unwrapped if it is enclosed in braces or in unescaped quotes.</returns>
    /// <remarks>Also trims whitespace inside braces and single or double quotes; triple-quoted content is preserved.</remarks>
    public static ReadOnlySpan<char> TrimQuotesAndBraces(this ReadOnlySpan<char> input)
    {
        var span = input.Trim();
        if (span.Length < 2)
        {
            return span;
        }

        if (span[0] == SimpleParser.OpenBrace && span[^1] == SimpleParser.CloseBrace)
        {// {A B}
            return span.Slice(1, span.Length - 2).Trim(); // Removes spaces again to avoid misdetection as indentation.
        }

        return TrimQuotes(span);
    }

    /// <summary>
    /// Trims whitespace and removes the surrounding triple quotes, double quotes or single quotes from the input string.<br/>
    /// Single or double quotes are kept if the content contains an unescaped quote of the same kind.
    /// </summary>
    /// <param name="input">The input string.</param>
    /// <returns>The trimmed and unquoted string.</returns>
    /// <remarks>Whitespace inside single or double quotes is trimmed; triple-quoted content is preserved.</remarks>
    public static string TrimQuotes(this string input)
    {
        var span = TrimQuotes(input.AsSpan());
        return span.Length == input.Length ? input : span.ToString();
    }

    /// <summary>
    /// Trims whitespace and removes the surrounding triple quotes, double quotes or single quotes from the input span.<br/>
    /// Single or double quotes are kept if the content contains an unescaped quote of the same kind.
    /// </summary>
    /// <param name="input">The input span.</param>
    /// <returns>The trimmed and unquoted span.</returns>
    /// <remarks>Whitespace inside single or double quotes is trimmed; triple-quoted content is preserved.</remarks>
    public static ReadOnlySpan<char> TrimQuotes(this ReadOnlySpan<char> input)
    {
        var span = input.Trim();
        if (span.Length < 2)
        {
            return span;
        }

        if (span.Length >= 6 && span.StartsWith(SimpleParser.TripleQuotes) && span.EndsWith(SimpleParser.TripleQuotes))
        {
            return span.Slice(3, span.Length - 6);
        }

        var quote = span[0];
        if (quote is not (SimpleParser.Quote or SimpleParser.SingleQuote) || span[^1] != quote)
        {
            return span;
        }

        // "A B", 'A B'
        for (var i = 1; i < span.Length - 1; i++)
        {// Check escaped quote
            if (span[i] == quote && span[i - 1] != '\\')
            {
                return span;
            }
        }

        return span.Slice(1, span.Length - 2).Trim(); // Removes spaces again to avoid misdetection as indentation.
    }

    /// <summary>
    /// Removes the surrounding double quotes from the text (whitespace is not trimmed).
    /// </summary>
    /// <param name="text">The text to unwrap.</param>
    /// <returns>The unwrapped text, the original text if it is not double-quoted, or <see langword="null"/> if the input is <see langword="null"/>.</returns>
    public static string? UnwrapDoubleQuotes(string? text)
    {
        if (text is null)
        {
            return null;
        }

        if (text.Length >= 2 && text[0] == SimpleParser.Quote && text[^1] == SimpleParser.Quote)
        {
            return text[1..^1];
        }
        else
        {
            return text;
        }
    }

    /// <summary>
    /// Gets the first whitespace-delimited word without interpreting quotes, braces, or separators.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <returns>The first word, or <see cref="string.Empty"/> if the input is blank or the word starts with <c>-</c>.</returns>
    public static string PeekCommandName(ReadOnlySpan<char> commandLine)
    {
        if (commandLine.Length == 0)
        {
            return string.Empty;
        }

        var span = commandLine;
        var start = 0;
        var end = 0;
        while (span.Length > start && char.IsWhiteSpace(span[start]))
        {// Skip space
            start++;
        }

        if (start >= span.Length ||
            span[start] == SimpleParser.OptionPrefix)
        {
            return string.Empty;
        }

        // start < span.Length;
        end = start + 1; // end <= span.Length
        while (span.Length > end && !char.IsWhiteSpace(span[end]))
        {// Skip non-space
            end++;
        }

        return span[start..end].ToString();
    }

    /// <summary>
    /// Gets the arguments of the current process (the executable path is removed).<br/>
    /// The result is cached after the first call.
    /// </summary>
    /// <returns>The arguments, or <see cref="string.Empty"/> if there is none.</returns>
    public static string GetCommandLineArguments()
    {
        return commandlineArguments is not null
            ? commandlineArguments
            : (commandlineArguments = ExtractArguments(Environment.CommandLine));
    }

    /// <summary>
    /// Removes the leading executable path (quoted or whitespace-delimited) and trims the remaining arguments.
    /// </summary>
    /// <param name="commandLine">The command line (<see cref="Environment.CommandLine"/> style).</param>
    /// <returns>The arguments, or <see cref="string.Empty"/> if there is none.</returns>
    public static string ExtractArguments(string commandLine)
    {
        var span = commandLine.AsSpan().TrimStart();
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        if (span[0] != '"')
        {// Path arguments
            var end = 0;
            while (end < span.Length && !char.IsWhiteSpace(span[end]))
            {
                end++;
            }

            return span.Slice(end).Trim().ToString();
        }

        var quotePosition = span.Slice(1).IndexOf('"');
        if (quotePosition < 0)
        {// "Path
            return string.Empty;
        }

        return span.Slice(quotePosition + 2).Trim().ToString();
    }

    /// <summary>
    /// Creates an alias from a command name by concatenating the initials of the hyphen-separated words<br/>
    /// (for example, 'remove-file' becomes 'rf').
    /// </summary>
    /// <param name="commandName">The command name.</param>
    /// <returns>The alias.</returns>
    public static string CreateAliasFromCommandName(string commandName)
    {
        var span = commandName.AsSpan();
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        char[]? rented = null;
        var destination = span.Length <= InitialStackSize
            ? stackalloc char[InitialStackSize]
            : (rented = ArrayPool<char>.Shared.Rent(span.Length)).AsSpan();

        var count = 0;
        while (!span.IsEmpty)
        {// Split by '-', trim and pick the first character of each word.
            ReadOnlySpan<char> word;
            var index = span.IndexOf('-');
            if (index < 0)
            {
                word = span;
                span = default;
            }
            else
            {
                word = span.Slice(0, index);
                span = span.Slice(index + 1);
            }

            word = word.Trim();
            if (!word.IsEmpty)
            {
                destination[count++] = word[0];
            }
        }

        var alias = count == 0 ? string.Empty : new string(destination.Slice(0, count));
        if (rented is not null)
        {
            ArrayPool<char>.Shared.Return(rented);
        }

        return alias;
    }

    /// <summary>
    /// Appends an environment variable's value as one literal array element.
    /// </summary>
    /// <param name="args">The arguments to append to.</param>
    /// <param name="variableName">The name of the environment variable.</param>
    /// <returns>The variable's value, or <see cref="string.Empty"/> if it is unset or cannot be read.</returns>
    public static string AppendEnvironmentVariable(ref string[] args, string variableName)
    {
        try
        {
            var v = Environment.GetEnvironmentVariable(variableName);
            if (v != null)
            {
                Array.Resize(ref args, args.Length + 1);
                args[args.Length - 1] = v;
                return v;
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    /// <summary>
    /// Appends the value of the specified environment variable to the command line, separated by a space.<br/>
    /// The command line is left unchanged if the variable is not set.
    /// </summary>
    /// <param name="commandLine">The command line to append to.</param>
    /// <param name="variableName">The name of the environment variable.</param>
    /// <returns>The variable's value, or <see cref="string.Empty"/> if it is unset or cannot be read.</returns>
    /// <remarks>The appended text is not quoted or escaped and may contain multiple arguments.</remarks>
    public static string AppendEnvironmentVariable(ref string commandLine, string variableName)
    {
        try
        {
            var v = Environment.GetEnvironmentVariable(variableName);
            if (v != null)
            {
                commandLine += " " + v;
                return v;
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    /// <summary>
    /// Removes the first matching option/value pair before a command separator and returns its value.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <param name="optionName">The option name, without the leading '-' (case insensitive).</param>
    /// <param name="value">When this method returns, contains the value of the option; otherwise, <see cref="string.Empty"/>.</param>
    /// <returns><see langword="true"/> if the option and its value are found.</returns>
    /// <remarks>Accepts <c>-name</c>, <c>--name</c>, and negative numeric values. Does not normalize the returned value.</remarks>
    public static bool TryGetAndRemoveOptionValue(ref string[] args, string optionName, out string value)
    {
        value = string.Empty;
        var nameSpan = optionName.AsSpan();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == SimpleParser.CommandSeparatorString)
            {
                break;
            }

            if (!arg.IsOptionName())
            {
                continue;
            }

            if (arg.AsSpan().TrimStart(SimpleParser.OptionPrefix).Equals(nameSpan, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || args[i + 1] == SimpleParser.CommandSeparatorString)
                {// No value
                    return false;
                }
                else if (args[i + 1].IsOptionName())
                {// -argument
                    continue;
                }

                value = args[i + 1];
                var remaining = new string[args.Length - 2];
                args.AsSpan(0, i).CopyTo(remaining);
                args.AsSpan(i + 2).CopyTo(remaining.AsSpan(i));
                args = remaining;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Removes the surrounding braces from the input string.
    /// </summary>
    /// <param name="text">The input string.</param>
    /// <returns>The string without the surrounding braces, or the original string if it is not enclosed in braces.</returns>
    public static string UnwrapBraces(this string text)
    {
        if (text.Length >= 2 && text.StartsWith(SimpleParser.OpenBrace) && text.EndsWith(SimpleParser.CloseBrace))
        {
            return text.Substring(1, text.Length - 2);
        }

        return text;
    }

    /// <summary>
    /// Splits the input string at whitespace, discarding empty entries.<br/>
    /// Quotes and braces are not taken into account (use <see cref="SplitArguments"/> to split a command line).
    /// </summary>
    /// <param name="text">The input string.</param>
    /// <returns>An array of the separated strings.</returns>
    public static string[] SplitAtWhitespace(this string text) => text.Split((char[])null!, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Determines whether the text is an option name (starts with '-').<br/>
    /// A negative number such as "-1" or "-.5" is a value, not an option name.
    /// </summary>
    /// <param name="text">The text to examine.</param>
    /// <returns><see langword="true"/> if the text is an option name.</returns>
    public static bool IsOptionName(this ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] != SimpleParser.OptionPrefix)
        {
            return false;
        }

        if (text.Length == 1)
        {// "-"
            return true;
        }

        var c = text[1];
        return !char.IsAsciiDigit(c) && c != '.';
    }

    /// <summary>
    /// Splits a command line at the separator <see cref="SimpleParser.CommandSeparator"/> ('|') into individual command lines.<br/>
    /// A separator inside quotes, braces, or the configured delimiter is not treated as a separator.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="delimiter">The argument delimiter (<see cref="SimpleParser.DefaultArgumentDelimiter"/> if empty).</param>
    /// <returns>Command lines with tokens joined by spaces; enclosing quotes and braces are retained. Empty segments are preserved; blank input returns an empty array.</returns>
    public static string[] SplitCommandLines(this string commandLine, ReadOnlySpan<char> delimiter = default)
    {
        if (string.IsNullOrEmpty(commandLine))
        {
            return [];
        }

        var ranges = new RangeList(stackalloc int[RangeList.InitialLength]);
        try
        {
            SplitArgumentRanges(commandLine, delimiter.IsEmpty ? SimpleParser.DefaultArgumentDelimiter : delimiter, false, ref ranges);
            if (ranges.Count == 0)
            {
                return [];
            }

            var count = 1;
            for (var i = 0; i < ranges.Count; i++)
            {
                if (ranges.Get(i).Length == SeparatorMark)
                {
                    count++;
                }
            }

            var result = new string[count];
            var start = 0;
            var index = 0;
            for (var i = 0; i < ranges.Count; i++)
            {
                if (ranges.Get(i).Length == SeparatorMark)
                {
                    result[index++] = JoinArguments(commandLine, ranges.AsSpan(start, i - start));
                    start = i + 1;
                }
            }

            result[index] = JoinArguments(commandLine, ranges.AsSpan(start, ranges.Count - start));
            return result;
        }
        finally
        {
            ranges.Dispose();
        }
    }

    /// <summary>
    /// Removes enclosing quotes or the configured delimiter, then processes newlines and escapes as requested.
    /// </summary>
    /// <param name="argument">The argument.</param>
    /// <param name="parserOptions">The parser options which provide the argument delimiter.</param>
    /// <param name="argumentProcessing">Specifies how newlines and escaped quotes are handled.</param>
    /// <returns>The normalized argument (the original instance if nothing has changed).</returns>
    /// <remarks><see cref="ArgumentProcessing.AsIs"/> preserves newlines and escapes, but still removes enclosing quotes or delimiters.</remarks>
    public static string ProcessArgument(string argument, SimpleParserOptions parserOptions, ArgumentProcessing argumentProcessing)
    {
        var span = ProcessArgument(argument.AsSpan(), parserOptions, argumentProcessing, out var normalized);
        return GetString(span, argument, normalized);
    }

    /// <summary>
    /// Splits raw text at whitespace, commas, and command separators while honoring quotes, delimiters, and braces.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="delimiter">The argument delimiter (<see cref="SimpleParser.DefaultArgumentDelimiter"/> if empty).</param>
    /// <returns>Raw tokens with quotes and braces retained; an unenclosed <c>|</c> is a separate token.</returns>
    public static string[] SplitArguments(this ReadOnlySpan<char> commandLine, ReadOnlySpan<char> delimiter = default)
    {
        var ranges = new RangeList(stackalloc int[RangeList.InitialLength]);
        try
        {
            SplitArgumentRanges(commandLine, delimiter.IsEmpty ? SimpleParser.DefaultArgumentDelimiter : delimiter, false, ref ranges);
            if (ranges.Count == 0)
            {
                return [];
            }

            // Materialize the arguments (the exact size is known, so no intermediate list is needed).
            var result = new string[ranges.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var (start, length) = ranges.Get(i);
                result[i] = length == SeparatorMark
                    ? SimpleParser.CommandSeparatorString
                    : commandLine.Slice(start, length).ToString();
            }

            return result;
        }
        finally
        {
            ranges.Dispose();
        }
    }

    /// <summary>
    /// Gets the raw tokens up to the first command separator. The text after the separator is not examined.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="parserOptions">The parser options which provide the argument delimiter.</param>
    /// <param name="ranges">The list to which the range of each token is added.</param>
    internal static void SplitFirstCommand(ReadOnlySpan<char> commandLine, SimpleParserOptions parserOptions, ref RangeList ranges)
        => SplitArgumentRanges(commandLine, parserOptions.ArgumentDelimiter, true, ref ranges);

    /// <summary>
    /// Removes enclosing quotes or the configured delimiter, then processes newlines and escapes as requested.
    /// </summary>
    /// <param name="argument">The argument.</param>
    /// <param name="parserOptions">The parser options which provide the argument delimiter.</param>
    /// <param name="argumentProcessing">Specifies how newlines and escaped quotes are handled.</param>
    /// <param name="normalized">The created string if newlines or escapes were processed; otherwise, <see langword="null"/>.</param>
    /// <returns>The normalized argument, which is a part of <paramref name="argument"/> unless <paramref name="normalized"/> is created.</returns>
    internal static ReadOnlySpan<char> ProcessArgument(ReadOnlySpan<char> argument, SimpleParserOptions parserOptions, ArgumentProcessing argumentProcessing, out string? normalized)
    {
        normalized = null;
        var span = argument;

        // Unwrap ', ", """
        if (span.Length >= parserOptions.TwoDelimitersLength && span.StartsWith(parserOptions.ArgumentDelimiter) && span.EndsWith(parserOptions.ArgumentDelimiter))
        {
            var delimiterLength = parserOptions.ArgumentDelimiter.Length;
            span = span.Slice(delimiterLength, span.Length - delimiterLength - delimiterLength);
        }
        else if (span.Length >= 2 && span[0] is SimpleParser.Quote or SimpleParser.SingleQuote && span[^1] == span[0])
        {
            span = span.Slice(1, span.Length - 2);
        }

        if (argumentProcessing is not (ArgumentProcessing.ReplaceNewlinesWithSpace or ArgumentProcessing.RemoveNewlines) ||
            span.IndexOfAny('\r', '\n', '\\') < 0)
        {// Nothing to process
            return span;
        }

        var replaceNewlines = argumentProcessing == ArgumentProcessing.ReplaceNewlinesWithSpace;
        var length = CopyNormalized(span, default, replaceNewlines);
        if (length == span.Length && !(replaceNewlines && span.Contains('\n')))
        {// A backslash which does not escape a quote
            return span;
        }

        return normalized = replaceNewlines
            ? string.Create(length, span, static (destination, source) => CopyNormalized(source, destination, true))
            : string.Create(length, span, static (destination, source) => CopyNormalized(source, destination, false));
    }

    /// <summary>
    /// Gets the string of an argument, reusing an existing instance if possible.
    /// </summary>
    /// <param name="argument">The argument returned by <see cref="ProcessArgument(ReadOnlySpan{char}, SimpleParserOptions, ArgumentProcessing, out string?)"/>.</param>
    /// <param name="source">The string which contains the original argument, or <see langword="null"/> if there is none.</param>
    /// <param name="normalized">The normalized string, or <see langword="null"/> if it was not created.</param>
    /// <returns>The string of the argument.</returns>
    internal static string GetString(ReadOnlySpan<char> argument, string? source, string? normalized)
        => normalized ?? (source is not null && source.Length == argument.Length ? source : argument.ToString());

    /// <summary>
    /// Removes or replaces newlines and unescapes quotes.
    /// </summary>
    /// <param name="source">The text to process.</param>
    /// <param name="destination">The destination, or empty to calculate the length only.</param>
    /// <param name="replaceNewlines"><see langword="true"/> to replace <c>\n</c> with a space; <see langword="false"/> to remove it.</param>
    /// <returns>The length of the processed text.</returns>
    private static int CopyNormalized(ReadOnlySpan<char> source, Span<char> destination, bool replaceNewlines)
    {
        var length = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\r' || (c == '\n' && !replaceNewlines))
            {// Remove \r, \n
                continue;
            }
            else if (c == '\n')
            {// \n -> Space
                c = ' ';
            }
            else if (c == '\\' && i + 1 < source.Length && source[i + 1] is SimpleParser.Quote or SimpleParser.SingleQuote)
            {// Unescape \' \"
                c = source[++i];
            }

            if (!destination.IsEmpty)
            {
                destination[length] = c;
            }

            length++;
        }

        return length;
    }

    private static void SplitArgumentRanges(ReadOnlySpan<char> commandLine, ReadOnlySpan<char> delimiter, bool firstCommandOnly, ref RangeList ranges)
    {
        var delimiterStart = delimiter.IsEmpty ? -1 : delimiter[0]; // -1 matches no character.
        var start = 0; // The start of the current token (a token without enclosure contains no whitespace).
        var position = 0;
        while (position < commandLine.Length)
        {
            var currentChar = commandLine[position];
            int end;
            if (currentChar == delimiterStart && commandLine.Slice(position).StartsWith(delimiter))
            {// Delimiter takes precedence over commas, pipes, and braces.
                end = FindDelimiterEnd(commandLine, position + delimiter.Length, delimiter);
            }
            else
            {
                switch (currentChar)
                {
                    case SimpleParser.Quote or SimpleParser.SingleQuote when position == 0 || commandLine[position - 1] != '\\':
                        // " (not \") or ' (not \')
                        end = FindQuoteEnd(commandLine, position + 1, currentChar);
                        break;

                    case SimpleParser.OpenBrace:
                        end = FindBraceEnd(commandLine, position + 1, delimiter);
                        break;

                    case SimpleParser.CloseBrace:
                        // An unmatched brace starts a new token.
                        ranges.AddNotEmpty(start, position);
                        start = position++;
                        continue;

                    case SimpleParser.CommandSeparator:
                        ranges.AddNotEmpty(start, position);
                        if (firstCommandOnly)
                        {
                            return;
                        }

                        ranges.Add(0, SeparatorMark);
                        start = ++position;
                        continue;

                    case SimpleParser.ArgumentSeparator:
                        ranges.AddNotEmpty(start, position);
                        start = ++position;
                        continue;

                    default:
                        position++;
                        if (char.IsWhiteSpace(currentChar))
                        {
                            ranges.AddNotEmpty(start, position - 1);
                            start = position;
                        }

                        continue;
                }
            }

            // An enclosed token is separated from the adjacent text even without whitespace.
            ranges.AddNotEmpty(start, position);
            AddTrimmed(ref ranges, commandLine, position, end);
            start = position = end;
        }

        ranges.AddNotEmpty(start, position);

        static void AddTrimmed(ref RangeList ranges, ReadOnlySpan<char> commandLine, int start, int end)
        {// An unclosed token may end with whitespace.
            while (start < end && char.IsWhiteSpace(commandLine[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(commandLine[end - 1]))
            {
                end--;
            }

            ranges.AddNotEmpty(start, end);
        }
    }

    /// <summary>
    /// Finds the end of the text enclosed in delimiters.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="position">The position after the opening delimiter.</param>
    /// <param name="delimiter">The delimiter.</param>
    /// <returns>The position after the closing delimiter, or the end of the command line if it is not closed.</returns>
    private static int FindDelimiterEnd(ReadOnlySpan<char> commandLine, int position, ReadOnlySpan<char> delimiter)
    {
        var index = commandLine.Slice(position).IndexOf(delimiter);
        return index < 0 ? commandLine.Length : position + index + delimiter.Length;
    }

    /// <summary>
    /// Finds the end of the text enclosed in quotes.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="position">The position after the opening quote.</param>
    /// <param name="quote">The quote character.</param>
    /// <returns>The position after the closing quote, or the end of the command line if it is not closed.</returns>
    private static int FindQuoteEnd(ReadOnlySpan<char> commandLine, int position, char quote)
    {
        while (true)
        {
            var index = commandLine.Slice(position).IndexOf(quote);
            if (index < 0)
            {
                return commandLine.Length;
            }

            position += index + 1;
            if (commandLine[position - 2] != '\\')
            {// Not \" or \'
                return position;
            }
        }
    }

    /// <summary>
    /// Finds the end of the text enclosed in braces, which may contain braces, quotes, and delimiters.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="position">The position after the opening brace.</param>
    /// <param name="delimiter">The delimiter, or empty if it is disabled.</param>
    /// <returns>The position after the closing brace, or the end of the command line if it is not closed.</returns>
    private static int FindBraceEnd(ReadOnlySpan<char> commandLine, int position, ReadOnlySpan<char> delimiter)
    {
        var delimiterStart = delimiter.IsEmpty ? -1 : delimiter[0]; // -1 matches no character.
        var depth = 1;
        while (position < commandLine.Length)
        {
            var currentChar = commandLine[position];
            if (currentChar == delimiterStart && commandLine.Slice(position).StartsWith(delimiter))
            {// { """A
                position = FindDelimiterEnd(commandLine, position + delimiter.Length, delimiter);
                continue;
            }

            position++;
            switch (currentChar)
            {
                case SimpleParser.OpenBrace:
                    depth++;
                    break;

                case SimpleParser.CloseBrace:
                    if (--depth == 0)
                    {
                        return position;
                    }

                    break;

                case SimpleParser.Quote or SimpleParser.SingleQuote when commandLine[position - 2] != '\\':
                    // {-test "A"}
                    position = FindQuoteEnd(commandLine, position, currentChar);
                    break;
            }
        }

        return position;
    }

    private static string JoinArguments(ReadOnlySpan<char> commandLine, ReadOnlySpan<int> ranges)
    {
        if (ranges.IsEmpty)
        {
            return string.Empty;
        }

        var length = (ranges.Length / 2) - 1;
        for (var i = 1; i < ranges.Length; i += 2)
        {
            length += ranges[i];
        }

        return string.Create(length, new CommandLineSegment(commandLine, ranges), static (destination, segment) =>
        {
            var position = 0;
            for (var i = 0; i < segment.Ranges.Length; i += 2)
            {
                if (i != 0)
                {
                    destination[position++] = ' ';
                }

                var argument = segment.CommandLine.Slice(segment.Ranges[i], segment.Ranges[i + 1]);
                argument.CopyTo(destination.Slice(position));
                position += argument.Length;
            }
        });
    }

    /// <summary>
    /// A list of (start, length) ranges backed by a stack-allocated buffer.<br/>
    /// It rents a buffer when the number of arguments exceeds the initial capacity.
    /// </summary>
    internal ref struct RangeList
    {
        /// <summary>
        /// The length of the initial buffer (16 ranges).
        /// </summary>
        public const int InitialLength = 32;

        public RangeList(Span<int> initialBuffer)
        {
            this.buffer = initialBuffer;
        }

        /// <summary>
        /// Gets the number of ranges.
        /// </summary>
        public readonly int Count => this.count >> 1;

        public readonly (int Start, int Length) Get(int index) => (this.buffer[index << 1], this.buffer[(index << 1) + 1]);

        public readonly ReadOnlySpan<int> AsSpan() => this.buffer.Slice(0, this.count);

        public readonly ReadOnlySpan<int> AsSpan(int start, int count) => this.buffer.Slice(start * 2, count * 2);

        public void AddNotEmpty(int start, int end)
        {
            if (start < end)
            {
                this.Add(start, end - start);
            }
        }

        public void Add(int start, int length)
        {
            if (this.count == this.buffer.Length)
            {
                this.Grow();
            }

            this.buffer[this.count++] = start;
            this.buffer[this.count++] = length;
        }

        public readonly void Dispose()
        {
            if (this.rented is not null)
            {
                ArrayPool<int>.Shared.Return(this.rented);
            }
        }

        private void Grow()
        {
            var array = ArrayPool<int>.Shared.Rent(this.buffer.Length * 2);
            this.buffer.CopyTo(array);
            this.Dispose();
            this.rented = array;
            this.buffer = array;
        }

        private Span<int> buffer;
        private int[]? rented;
        private int count;
    }

    private readonly ref struct CommandLineSegment(ReadOnlySpan<char> commandLine, ReadOnlySpan<int> ranges)
    {
        public ReadOnlySpan<char> CommandLine { get; } = commandLine;

        public ReadOnlySpan<int> Ranges { get; } = ranges;
    }
}
