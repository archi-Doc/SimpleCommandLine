// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace SimpleCommandLine;

/// <summary>
/// Marks a class as a command, and sets its name, alias, and description.
/// </summary>
/// <remarks>
/// The class must implement <see cref="ISimpleCommand{TOptions}"/> or <see cref="ISimpleCommand"/>.
/// Register it with <see cref="SimpleParserBuilder.AddCommand{TCommand, TOptions}()"/> or <see cref="SimpleParserBuilder.AddCommand{TCommand}()"/>.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [SimpleCommand("greet", Alias = "g", Description = "Print a greeting.")]
/// public class GreetCommand : ISimpleCommand<GreetOptions>
/// {
///     public Task Execute(GreetOptions options, string[] args, CancellationToken cancellationToken)
///     {
///         Console.WriteLine($"Hello, {options.Name}!");
///         return Task.CompletedTask;
///     }
/// }
/// ]]></code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public class SimpleCommandAttribute : Attribute
{
    /// <summary>
    /// Gets the command name. Case is ignored.
    /// </summary>
    /// <remarks>Use a name without spaces or a leading hyphen, such as <c>remove-file</c>. A command named <c>help</c> or <c>version</c> takes precedence over the built-in one.</remarks>
    public string CommandName { get; }

    /// <summary>
    /// Gets or sets another name for the command. Case is ignored. The default is an empty string, which means no alias.
    /// </summary>
    /// <remarks>A command name takes precedence over the same alias. Help accepts <c>alias help</c>, but not <c>help alias</c>.</remarks>
    public string Alias { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether this is the default command. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The default command runs if the input does not start with a command name or alias. The first argument is then read as an option or a value.<br/>
    /// The first command with this property or with an empty name becomes the default command. If there is none, the first registered command does.<br/>
    /// If <see cref="SimpleParserOptions.RequireCommandName"/> is <see langword="true"/>, there is no default command.
    /// </remarks>
    public bool IsDefault { get; set; }

    /// <summary>
    /// Gets or sets the description shown in help. The default is an empty string.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the command passes its arguments to child commands. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Set this to <see langword="true"/> for a class derived from <see cref="SimpleCommandGroup{TSelf}"/>, or for a command that passes its <c>args</c> to another <see cref="SimpleParser"/>.
    /// The command then receives <c>help</c> and unknown option names in <c>args</c>, even if <see cref="SimpleParserOptions.RejectUnknownOptionNames"/> is <see langword="true"/>. The main parser does not check the arguments of child commands.
    /// </remarks>
    public bool IsCommandGroup { get; set; } = false;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleCommandAttribute"/> class.
    /// </summary>
    /// <param name="commandName">The command name. Surrounding whitespace is removed. A command with an empty name is a default command, and cannot be selected by name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="commandName"/> is null.</exception>
    public SimpleCommandAttribute(string commandName)
    {
        ArgumentNullException.ThrowIfNull(commandName);
        this.CommandName = commandName.Trim();
    }
}
