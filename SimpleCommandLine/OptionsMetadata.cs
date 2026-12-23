// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SimpleCommandLine;

/// <summary>
/// Holds the constructor and the annotated members of an options type.
/// </summary>
/// <remarks>Reflection is relatively expensive, so the metadata is cached by type and shared by all parsers.</remarks>
internal sealed class OptionsMetadata
{
    private OptionsMetadata([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type optionsType)
    {
        this.constructor = optionsType.GetConstructor(Type.EmptyTypes);
        this.isAbstract = optionsType.IsAbstract;
        this.Members = GetMembers(optionsType);
        if (this.constructor is null && optionsType.IsValueType && this.Members.Length > 0)
        {// The implicit constructor of a structure is not found by reflection. A structure without options, such as DateOnly, is not an options type.
            this.structureType = optionsType;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the options type has a public parameterless constructor, including the implicit one of a structure.
    /// </summary>
    public bool HasConstructor => this.constructor is not null || this.structureType is not null;

    /// <summary>
    /// Gets the members annotated with <see cref="SimpleOptionAttribute"/> (base type -> derived type) and their attributes.
    /// </summary>
    public (OptionMember Member, SimpleOptionAttribute Attribute)[] Members { get; }

    /// <summary>
    /// Gets the metadata of the options type.
    /// </summary>
    /// <param name="optionsType">The options type.</param>
    /// <returns>The shared metadata.</returns>
    public static OptionsMetadata Get([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type optionsType)
        => Cache.TryGetValue(optionsType, out var metadata) ? metadata : Cache.GetOrAdd(optionsType, new OptionsMetadata(optionsType));

    /// <summary>
    /// Creates an instance with the parameterless constructor.
    /// </summary>
    /// <returns>A new instance, or <see langword="null"/> if the constructor is unavailable or fails.</returns>
    public object? CreateInstance()
    {
        if (this.structureType is not null)
        {
            return RuntimeHelpers.GetUninitializedObject(this.structureType);
        }
        else if (this.constructor is null || this.isAbstract)
        {
            return null;
        }

        try
        {
            return (this.constructorInvoker ??= ConstructorInvoker.Create(this.constructor)).Invoke();
        }
        catch
        {
            return null;
        }
    }

    private static (OptionMember Member, SimpleOptionAttribute Attribute)[] GetMembers([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type optionsType)
    {
        const BindingFlags DeclaredMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var list = new List<(OptionMember Member, SimpleOptionAttribute Attribute)>();
        if (optionsType.BaseType is { } baseType && baseType != typeof(object))
        {
            list.AddRange(Get(baseType).Members);
        }

        foreach (var property in optionsType.GetProperties(DeclaredMembers))
        {
            if (property.GetCustomAttribute<SimpleOptionAttribute>(true) is not { } attribute)
            {
                continue;
            }

            if ((property.GetGetMethod(true) ?? property.GetSetMethod(true)) is { IsVirtual: true })
            {
                var index = list.FindIndex(x => x.Member.Property is { } inherited && Overrides(property, inherited));
                if (index >= 0)
                {
                    // Keep positional required options in base declaration order while using the override's metadata.
                    // The base declaration has every accessor (an override may omit one) and dispatches virtually.
                    list[index] = (list[index].Member, attribute);
                    continue;
                }
            }

            list.Add((new OptionMember(optionsType, property), attribute));
        }

        foreach (var field in optionsType.GetFields(DeclaredMembers))
        {
            if (field.GetCustomAttribute<SimpleOptionAttribute>(true) is { } attribute)
            {
                list.Add((new OptionMember(field), attribute));
            }
        }

        return list.ToArray();

        static bool Overrides(PropertyInfo property, PropertyInfo inherited)
            => OverridesAccessor(property.GetGetMethod(true), inherited.GetGetMethod(true)) ||
                OverridesAccessor(property.GetSetMethod(true), inherited.GetSetMethod(true));

        static bool OverridesAccessor(MethodInfo? accessor, MethodInfo? inherited)
            => accessor is { IsVirtual: true } && inherited is not null && accessor.GetBaseDefinition() == inherited.GetBaseDefinition();
    }

    private static readonly ConditionalWeakTable<Type, OptionsMetadata> Cache = new(); // Does not keep a collectible type alive.

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    private readonly Type? structureType;
    private readonly ConstructorInfo? constructor;
    private readonly bool isAbstract;
    private ConstructorInvoker? constructorInvoker;
}
