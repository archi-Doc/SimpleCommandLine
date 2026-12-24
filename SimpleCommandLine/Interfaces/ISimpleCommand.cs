// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading;
using System.Threading.Tasks;

namespace SimpleCommandLine;

/// <summary>
/// Defines a command with options.
/// </summary>
/// <typeparam name="TOptions">
/// The options type: a class, record, or structure with a public parameterless constructor. Mark its members with <see cref="SimpleOptionAttribute"/>.
/// Do not use <c>required</c> members or a positional record.
/// </typeparam>
/// <remarks>
/// Add <see cref="SimpleCommandAttribute"/> to the class, and register it with <see cref="SimpleParserBuilder.AddCommand{TCommand, TOptions}()"/>.
/// For a command without options, implement <see cref="ISimpleCommand"/> instead. Do not implement both.<br/>
/// A parser creates the command object once and reuses it, so its fields keep their values between executions.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [SimpleCommand("greet", Description = "Print a greeting.")]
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
public interface ISimpleCommand<TOptions>
    where TOptions : new()
{
    /// <summary>
    /// Runs the command.
    /// </summary>
    /// <param name="options">The options. This is a new object for each parse.</param>
    /// <param name="args">The arguments that were not used as options, in input order. It is never null.</param>
    /// <param name="cancellationToken">The token passed to the parser. The command is responsible for checking it.</param>
    /// <returns>A task that completes when the command has finished. Its exceptions are passed on to the caller of the parser.</returns>
    Task Execute(TOptions options, string[] args, CancellationToken cancellationToken);
}

/// <summary>
/// Defines a command without options.
/// </summary>
/// <remarks>
/// Add <see cref="SimpleCommandAttribute"/> to the class, and register it with <see cref="SimpleParserBuilder.AddCommand{TCommand}()"/>.
/// For a command with options, implement <see cref="ISimpleCommand{TOptions}"/> instead. Do not implement both.<br/>
/// A parser creates the command object once and reuses it, so its fields keep their values between executions.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [SimpleCommand("list", Description = "List the items.")]
/// public class ListCommand : ISimpleCommand
/// {
///     public Task Execute(string[] args, CancellationToken cancellationToken)
///     {
///         Console.WriteLine("item1, item2");
///         return Task.CompletedTask;
///     }
/// }
/// ]]></code>
/// </example>
public interface ISimpleCommand
{
    /// <summary>
    /// Runs the command.
    /// </summary>
    /// <param name="args">The arguments after the command name, in input order. It is never null.</param>
    /// <param name="cancellationToken">The token passed to the parser. The command is responsible for checking it.</param>
    /// <returns>A task that completes when the command has finished. Its exceptions are passed on to the caller of the parser.</returns>
    Task Execute(string[] args, CancellationToken cancellationToken);
}
