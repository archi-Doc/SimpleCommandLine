// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace SimpleCommandLine;

/// <summary>
/// Specifies how newlines and escaped quotes in an option value are processed.
/// </summary>
/// <remarks>
/// This applies to values from a command-line string or an environment variable. Values from a <c>string[]</c> are not changed.<br/>
/// Enclosing quotes are always removed. A backslash that is not followed by a quote is always kept, so <c>C:\Temp</c> needs no escape.
/// </remarks>
public enum ArgumentProcessing
{
    /// <summary>
    /// Removes CR, replaces LF with a space, and changes <c>\"</c> to <c>"</c> and <c>\'</c> to <c>'</c>. This is the default.
    /// </summary>
    ReplaceNewlinesWithSpace = 0,

    /// <summary>
    /// Keeps newlines and escaped quotes.
    /// </summary>
    AsIs = 1,

    /// <summary>
    /// Removes CR and LF, and changes <c>\"</c> to <c>"</c> and <c>\'</c> to <c>'</c>.
    /// </summary>
    RemoveNewlines = 3,
}
