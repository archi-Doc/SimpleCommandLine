// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;

namespace SimpleCommandLine;

/// <summary>
/// Contains the commands and options types registered in a unit, and creates parsers from them.
/// </summary>
/// <remarks>
/// The generic methods of <see cref="UnitCommandExtensions"/> fill the registry, and the unit provides it as a singleton service.
/// Inject it into a class derived from <see cref="SimpleCommandGroup{TSelf}"/>. To create a parser for a unit, use <see cref="UnitCommandExtensions.CreateSimpleParser(Arc.Unit.UnitContext, SimpleParserOptions)"/>.
/// </remarks>
public sealed class SimpleCommandRegistry
{
    internal SimpleCommandRegistry(Dictionary<Type, SimpleCommandRegistration> commands, Dictionary<Type, PreservedType> optionsTypes)
    {
        // Snapshots of the builder's registrations. They are never modified, so concurrent reads are safe.
        this.commands = new(commands);
        this.optionsTypes = new(optionsTypes);
    }

    /// <summary>
    /// Creates a parser for the specified commands.
    /// </summary>
    /// <param name="commandTypes">
    /// The command classes. All of them must be registered.
    /// The first one becomes the default command, unless another one is marked with <see cref="SimpleCommandAttribute.IsDefault"/>.
    /// </param>
    /// <param name="parserOptions">
    /// The settings, or null for <see cref="SimpleParserOptions.Standard"/>.
    /// The service provider of the unit is not used automatically; set <see cref="SimpleParserOptions.ServiceProvider"/>.
    /// </param>
    /// <returns>A new parser with its own state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="commandTypes"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A command or a nested options type is not registered, or a declaration is invalid.</exception>
    public SimpleParser CreateParser(IEnumerable<Type> commandTypes, SimpleParserOptions? parserOptions = null)
    {
        ArgumentNullException.ThrowIfNull(commandTypes);
        return new SimpleParser(this.GetRegistrations(commandTypes), parserOptions, this.ResolveType);
    }

    private IEnumerable<SimpleCommandRegistration> GetRegistrations(IEnumerable<Type> commandTypes)
    {
        foreach (var type in commandTypes)
        {
            yield return this.commands.TryGetValue(type, out var registration)
                ? registration
                : throw new InvalidOperationException($"Command type '{type}' is not registered. Use SimpleParserBuilder.AddCommand or the generic IUnitConfigurationContext.AddCommand/AddSubcommand methods during configuration.");
        }
    }

    private PreservedType ResolveType(Type type)
        => this.optionsTypes.TryGetValue(type, out var preserved)
            ? preserved
            : throw new InvalidOperationException($"Options type '{type}' is not registered. Call SimpleParserBuilder.AddOptionsType<{type.Name}>() or IUnitConfigurationContext.AddOptionsType<{type.Name}>() during configuration.");

    private readonly Dictionary<Type, SimpleCommandRegistration> commands;
    private readonly Dictionary<Type, PreservedType> optionsTypes;
}
