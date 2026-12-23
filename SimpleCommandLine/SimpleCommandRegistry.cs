// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;

namespace SimpleCommandLine;

/// <summary>
/// Stores immutable command registrations and preserved options metadata for creating parsers.
/// </summary>
/// <remarks>Arc.Unit registers one instance per unit. Parsers have separate parse state; their command instances may be shared by DI.</remarks>
public sealed class SimpleCommandRegistry
{
    internal SimpleCommandRegistry(Dictionary<Type, SimpleCommandRegistration> commands, Dictionary<Type, PreservedType> optionsTypes)
    {
        // Snapshots of the builder's registrations. They are never modified, so concurrent reads are safe.
        this.commands = new(commands);
        this.optionsTypes = new(optionsTypes);
    }

    /// <summary>
    /// Creates a parser for the specified registered commands, preserving their order.
    /// </summary>
    /// <param name="commandTypes">The command types, usually supplied by Arc.Unit's command lists.</param>
    /// <param name="parserOptions">The parser options, or null for <see cref="SimpleParserOptions.Standard"/>. Supply a service provider when needed.</param>
    /// <returns>A new parser with independent options and parse state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="commandTypes"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A type is not registered, or the selected commands or options are invalid.</exception>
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
