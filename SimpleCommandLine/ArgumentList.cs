// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace SimpleCommandLine;

/// <summary>
/// Provides the arguments to parse, backed by an array or by token ranges of a command line.
/// </summary>
/// <remarks>Ranges refer to the command line directly, so a string is created only for a value that requires it.</remarks>
internal readonly ref struct ArgumentList
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ArgumentList"/> struct from an array.
    /// </summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="isRaw"><see langword="true"/> if the arguments are raw tokens; <see langword="false"/> if the values must be kept verbatim.</param>
    public ArgumentList(string[] arguments, bool isRaw)
    {
        this.arguments = arguments;
        this.Length = arguments.Length;
        this.IsRaw = isRaw;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ArgumentList"/> struct from the raw tokens of a command line.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="ranges">The start and the length of each token.</param>
    public ArgumentList(ReadOnlySpan<char> commandLine, ReadOnlySpan<int> ranges)
    {
        this.commandLine = commandLine;
        this.ranges = ranges;
        this.Length = ranges.Length / 2;
        this.IsRaw = true;
    }

    /// <summary>
    /// Gets the number of arguments.
    /// </summary>
    public int Length { get; }

    /// <summary>
    /// Gets a value indicating whether the arguments are raw tokens, which retain enclosing quotes, newlines, and escapes.
    /// </summary>
    public bool IsRaw { get; }

    /// <summary>
    /// Gets the text of the argument.
    /// </summary>
    /// <param name="index">The index of the argument.</param>
    public ReadOnlySpan<char> this[int index]
        => this.arguments is not null
            ? this.arguments[index]
            : this.commandLine.Slice(this.ranges[index * 2], this.ranges[(index * 2) + 1]);

    /// <summary>
    /// Gets the array element of the argument, or <see langword="null"/> if the argument refers to the command line.
    /// </summary>
    /// <param name="index">The index of the argument.</param>
    /// <returns>The existing string, which can be used instead of creating a new one.</returns>
    public string? GetSource(int index) => this.arguments?[index];

    private readonly string[]? arguments;
    private readonly ReadOnlySpan<char> commandLine;
    private readonly ReadOnlySpan<int> ranges;
}
