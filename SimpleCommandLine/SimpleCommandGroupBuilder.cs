// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;

namespace SimpleCommandLine;

/// <summary>
/// Registers the child commands of a command group in Arc.Unit, in dependency injection, and for the parser.
/// </summary>
/// <remarks>
/// Get this object with <see cref="UnitCommandExtensions.GetSimpleCommandGroup{TParentCommand}"/>, and use it only in <c>UnitBuilder.Configure</c>.
/// </remarks>
public sealed class SimpleCommandGroupBuilder
{
    internal SimpleCommandGroupBuilder(SimpleCommandConfiguration configuration, CommandGroup group)
    {
        this.configuration = configuration;
        this.group = group;
    }

    /// <summary>
    /// Registers a child command without options.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the group.</returns>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered with an options type.</exception>
    public bool AddCommand<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand
    {
        this.configuration.Builder.AddCommand<TCommand>();
        return this.AddCommandType(typeof(TCommand), lifetime);
    }

    /// <summary>
    /// Registers a child command and its options type.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <typeparam name="TOptions">The options type of the command. Register its nested options types with <see cref="UnitCommandExtensions.AddOptionsType{TOptions}"/>.</typeparam>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the group.</returns>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered without options or with a different options type.</exception>
    public bool AddCommand<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand<TOptions>
        where TOptions : new()
    {
        this.configuration.Builder.AddCommand<TCommand, TOptions>();
        return this.AddCommandType(typeof(TCommand), lifetime);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Arc.Unit CommandGroup.AddCommand stores the type and registers a DI ServiceDescriptor. Public constructors are preserved; command execution uses registered typed delegates.")]
    private bool AddCommandType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, ServiceLifetime lifetime)
        => this.group.AddCommand(type, lifetime);

    private readonly SimpleCommandConfiguration configuration;
    private readonly CommandGroup group;
}
