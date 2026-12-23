// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleCommandLine;

/// <summary>
/// Holds the metadata of a command type and the delegate which executes the command.
/// </summary>
/// <remarks>The registrations are shared by parsers. Reflection results are cached on first use.</remarks>
internal sealed class SimpleCommandRegistration
{
    public SimpleCommandRegistration(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type commandType,
        Type? optionsType,
        Func<object, object?, string[], CancellationToken, Task?> execute)
    {
        this.CommandType = commandType;
        this.OptionsType = optionsType;
        this.Execute = execute;
    }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    public Type CommandType { get; }

    public Type? OptionsType { get; }

    public Type CommandInterface => this.OptionsType is null ? typeof(ISimpleCommand) : typeof(ISimpleCommand<>);

    public Func<object, object?, string[], CancellationToken, Task?> Execute { get; }

    /// <summary>
    /// Gets the attribute of the command type.
    /// </summary>
    /// <exception cref="InvalidOperationException">The command type is not annotated.</exception>
    public SimpleCommandAttribute Attribute => this.attribute ??= this.CommandType.GetCustomAttribute<SimpleCommandAttribute>(true) ??
        throw new InvalidOperationException($"Type '{this.CommandType}' must have SimpleCommandAttribute.");

    /// <summary>
    /// Gets a value indicating whether the command type has a public parameterless constructor.
    /// </summary>
    public bool HasConstructor => this.Constructor is not null;

    private ConstructorInfo? Constructor => this.constructor ??= this.CommandType.GetConstructor(Type.EmptyTypes);

    /// <summary>
    /// Creates a command instance with the parameterless constructor.
    /// </summary>
    /// <returns>A new instance, or <see langword="null"/> if there is no such constructor.</returns>
    public object? CreateInstance()
        => this.Constructor is null ? null : (this.constructorInvoker ??= ConstructorInvoker.Create(this.Constructor)).Invoke();

    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    internal static IEnumerable<SimpleCommandRegistration> FromReflection(IEnumerable<Type> commandTypes)
    {
        ArgumentNullException.ThrowIfNull(commandTypes);
        return Enumerate(commandTypes);

        [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
        static IEnumerable<SimpleCommandRegistration> Enumerate(IEnumerable<Type> commandTypes)
        {
            foreach (var x in commandTypes)
            {
                yield return FromReflection(x);
            }
        }
    }

    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    internal static SimpleCommandRegistration FromReflection(Type commandType)
        => ReflectionCache.TryGetValue(commandType, out var registration) ? registration : ReflectionCache.GetOrAdd(commandType, Create(commandType));

    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    private static SimpleCommandRegistration Create(Type commandType)
    {
        Type? commandInterface = null;
        foreach (var candidate in commandType.GetInterfaces())
        {
            if (candidate != typeof(ISimpleCommand) &&
                (!candidate.IsGenericType || candidate.GetGenericTypeDefinition() != typeof(ISimpleCommand<>)))
            {
                continue;
            }

            if (commandInterface is not null)
            {
                throw new InvalidOperationException($"Type {commandType} can implement only single ISimpleCommand interface.");
            }

            commandInterface = candidate;
        }

        if (commandInterface is null)
        {
            throw new InvalidOperationException($"Type \"{commandType}\" must implement ISimpleCommand or ISimpleCommand<TOption>.");
        }

        if (!commandInterface.IsGenericType)
        {
            return new SimpleCommandRegistration(
                commandType,
                null,
                static (command, options, args, cancellationToken) => ((ISimpleCommand)command).Execute(args, cancellationToken));
        }

        // Invoking the interface method also supports explicit and inherited implementations.
        var method = commandInterface.GetMethod(nameof(ISimpleCommand.Execute))!;
        MethodInvoker? invoker = null;
        return new SimpleCommandRegistration(
            commandType,
            commandInterface.GetGenericArguments()[0],
            (command, options, args, cancellationToken) => (Task?)(invoker ??= MethodInvoker.Create(method)).Invoke(command, options, args, cancellationToken));
    }

    private static readonly ConditionalWeakTable<Type, SimpleCommandRegistration> ReflectionCache = new(); // Does not keep a collectible type alive.

    private SimpleCommandAttribute? attribute;
    private ConstructorInfo? constructor;
    private ConstructorInvoker? constructorInvoker;
}
