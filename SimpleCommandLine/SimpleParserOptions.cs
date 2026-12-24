// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace SimpleCommandLine;

/// <summary>
/// Contains the settings of a parser.
/// </summary>
/// <remarks>
/// There is no public constructor. Change <see cref="Standard"/> with a <c>with</c> expression, and pass the result to <see cref="SimpleParserBuilder.Build(SimpleParserOptions)"/>.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var parser = new SimpleParserBuilder()
///     .AddCommand<GreetCommand, GreetOptions>()
///     .Build(SimpleParserOptions.Standard with
///     {
///         RequireCommandName = true,
///         RejectUnknownOptionNames = true,
///     });
/// ]]></code>
/// </example>
public record SimpleParserOptions
{
    /// <summary>
    /// Gets the default settings.
    /// </summary>
    public static SimpleParserOptions Standard { get; } = new SimpleParserOptions();

    /// <summary>
    /// Gets the default settings with <see cref="RequireCommandName"/> set to <see langword="true"/>.
    /// </summary>
    public static SimpleParserOptions CommandNameRequired { get; } = Standard with { RequireCommandName = true };

    /// <summary>
    /// Gets the default settings with <see cref="RejectUnknownOptionNames"/> set to <see langword="true"/>.
    /// </summary>
    public static SimpleParserOptions UnknownOptionNamesRejected { get; } = Standard with { RejectUnknownOptionNames = true };

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleParserOptions"/> class. This constructor is for derived records; use <see cref="Standard"/> instead.
    /// </summary>
    protected internal SimpleParserOptions()
    {
    }

    /// <summary>
    /// Gets the service provider that creates command objects. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// If the provider is null or does not return the command, the public parameterless constructor of the command is used.<br/>
    /// If the provider returns an <see cref="Arc.Unit.IConsoleService"/>, the parser writes to it instead of <see cref="Console.Out"/>.
    /// </remarks>
    public IServiceProvider? ServiceProvider { get; init; }

    /// <summary>
    /// Gets a value indicating whether the input must start with a command name or alias. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// If <see langword="true"/>, there is no default command, and a missing or unknown command name is an error.
    /// If <see langword="false"/>, the default command runs in these cases (see <see cref="SimpleCommandAttribute.IsDefault"/>).
    /// </remarks>
    public bool RequireCommandName { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether an unknown option name is an error. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// If <see langword="false"/>, unknown option names are passed to the command in <c>args</c>. Extra values are always passed in <c>args</c>, and are never an error.<br/>
    /// Commands with <see cref="SimpleCommandAttribute.IsCommandGroup"/> receive unknown option names in either case.<br/>
    /// In the value of a nested options type, unknown option names and extra values are always errors.
    /// </remarks>
    public bool RejectUnknownOptionNames { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether help contains the usage line. The default is <see langword="true"/>.
    /// </summary>
    public bool DisplayUsage { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the help for all commands shows only the command names in one line. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>The help for one command is not affected. The usage line is still shown, unless <see cref="DisplayUsage"/> is <see langword="false"/>.</remarks>
    public bool DisplayCommandListAsHelp { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether the names of required options can be omitted. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// If <see langword="true"/>, a value without an option name is assigned to the first required option that is not set yet: <c>greet Ada</c> means <c>greet -name Ada</c>.
    /// If <see langword="false"/>, such a value is passed to the command in <c>args</c>.
    /// </remarks>
    public bool AllowPositionalRequiredOptions { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether commands without an alias get one automatically. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// An alias consists of the first characters of the words in the command name: <c>remove-file</c> becomes <c>rf</c>. It is not created if a command name or another alias is the same.<br/>
    /// This setting also enables <c>h</c> and <c>-h</c> for help.
    /// </remarks>
    public bool GenerateAliases { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether the environment variable <c>Command</c> can select the command. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// The variable is used if the input does not start with a command name or alias, and does not request help or the version.
    /// Set this to <see langword="false"/> if the variable may exist for another purpose.
    /// </remarks>
    public bool ReadCommandFromEnvironment { get; init; } = true;

    /// <summary>
    /// Gets the delimiter that encloses a value containing quotes in a command-line string. The default is three double quotes: <c>"""a "b" c"""</c>.
    /// </summary>
    /// <remarks>
    /// An empty string disables the delimiter. Do not use whitespace in it. Single and double quotes always work as well.
    /// </remarks>
    public string ArgumentDelimiter
    {
        get
        {
            return this.argumentDelimiter;
        }

        init
        {
            this.argumentDelimiter = value ?? string.Empty;

            // int.MaxValue disables the delimiter check (the length comparison never succeeds).
            this.twoDelimitersLength = this.argumentDelimiter.Length == 0 ? int.MaxValue : this.argumentDelimiter.Length * 2;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the parser writes nothing. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>This applies to help, errors, the version, and command lists. Output of commands is not affected.</remarks>
    public bool SuppressConsoleOutput { get; init; } = false;

    /// <summary>
    /// Gets twice the length of <see cref="ArgumentDelimiter"/> (the minimum length of an enclosed argument).
    /// </summary>
    internal int TwoDelimitersLength => this.twoDelimitersLength;

    private string argumentDelimiter = SimpleParser.TripleQuotes;
    private int twoDelimitersLength = SimpleParser.TripleQuotes.Length * 2;
}
