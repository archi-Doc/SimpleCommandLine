// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace SimpleCommandLine;

/// <summary>
/// Provides access to a field or property of an options type and the conversion to its type.
/// </summary>
/// <remarks>The instances are shared by all parsers. The invokers are created on first use because most options are not set in a run.</remarks>
internal sealed class OptionMember
{
    public OptionMember(FieldInfo field)
        : this(field.Name, field.FieldType)
    {
        this.field = field;
        this.CanWrite = true;
    }

    public OptionMember([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type declaringType, PropertyInfo property)
        : this(property.Name, property.PropertyType)
    {
        this.declaringType = declaringType;
        this.Property = property;
        this.IsIndexer = property.GetIndexParameters().Length != 0;
        this.getMethod = property.GetGetMethod(true);
        this.setMethod = property.GetSetMethod(true);
        this.CanWrite = this.setMethod is not null || this.Field is not null;
    }

    private OptionMember(string name, Type declaredType)
    {
        this.Name = name;
        this.DeclaredType = declaredType;

        // Nullable value types (int?, TestEnum?, ...) are handled as their underlying type.
        var underlyingType = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        if (underlyingType.IsEnum)
        {// Enum
            this.Converter = x => Enum.TryParse(underlyingType, x, true, out var value) ? value : null;
        }
        else if (SimpleParserHelper.TypeConverters.TryGetValue(underlyingType, out var converter))
        {// Primitive types
            this.Converter = converter;
        }
        else
        {// String or options type
            this.IsNested = underlyingType != typeof(string);
        }
    }

    /// <summary>
    /// Gets the name of the member.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the declared type of the member (<see cref="Nullable{T}"/> included).
    /// </summary>
    public Type DeclaredType { get; }

    /// <summary>
    /// Gets the type name shown in help and error messages (for example, <c>Int32?</c>).
    /// </summary>
    public string TypeName => Nullable.GetUnderlyingType(this.DeclaredType) is { } underlyingType ? underlyingType.Name + "?" : this.DeclaredType.Name;

    /// <summary>
    /// Gets the property, or <see langword="null"/> if the member is a field.
    /// </summary>
    public PropertyInfo? Property { get; }

    /// <summary>
    /// Gets the field, the backing field of an auto-property, or <see langword="null"/> if there is none.
    /// </summary>
    public FieldInfo? Field => this.field ??= this.declaringType!.GetField($"<{this.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Gets a value indicating whether the member is an indexer.
    /// </summary>
    public bool IsIndexer { get; }

    /// <summary>
    /// Gets a value indicating whether the member has a setter or an accessible field.
    /// </summary>
    public bool CanWrite { get; }

    /// <summary>
    /// Gets a value indicating whether the member is a nested options type.
    /// </summary>
    public bool IsNested { get; }

    /// <summary>
    /// Gets the conversion to a primitive or enum type, which returns <see langword="null"/> on failure.
    /// It is <see langword="null"/> for a string or a nested options type.
    /// </summary>
    public Func<ReadOnlySpan<char>, object?>? Converter { get; }

    /// <summary>
    /// Gets the current value of the member.
    /// </summary>
    /// <param name="instance">The instance of the options class.</param>
    /// <returns>The value, or <see langword="null"/> if it cannot be read.</returns>
    public object? GetValue(object instance)
        => this.getMethod is null
            ? this.Field?.GetValue(instance)
            : (this.getInvoker ??= MethodInvoker.Create(this.getMethod)).Invoke(instance);

    /// <summary>
    /// Assigns the value through a public or non-public setter, or directly to the field.
    /// </summary>
    /// <param name="instance">The instance of the options class.</param>
    /// <param name="value">The value to set.</param>
    public void SetValue(object instance, object value)
    {
        if (this.setMethod is null)
        {
            this.Field!.SetValue(instance, value);
        }
        else
        {
            (this.setInvoker ??= MethodInvoker.Create(this.setMethod)).Invoke(instance, value);
        }
    }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    private readonly Type? declaringType;
    private readonly MethodInfo? getMethod;
    private readonly MethodInfo? setMethod;
    private FieldInfo? field;
    private MethodInvoker? getInvoker;
    private MethodInvoker? setInvoker;
}
