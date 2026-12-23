// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using Tinyhand;

namespace SimpleCommandLine;

/// <summary>
/// Creates options instances with Tinyhand.
/// </summary>
/// <remarks>All references to Tinyhand are isolated here, so that the assembly is not loaded at startup unless it is required.</remarks>
internal static class TinyhandOptions
{
    /// <summary>
    /// Gets the Tinyhand type identifier.
    /// </summary>
    /// <param name="type">The options type.</param>
    /// <returns>The type identifier, whether the type is registered or not.</returns>
    public static uint GetTypeIdentifier(Type type) => TinyhandTypeIdentifier.GetTypeIdentifier(type);

    /// <summary>
    /// Determines whether the type is registered with Tinyhand.
    /// </summary>
    /// <param name="type">The options type.</param>
    /// <returns><see langword="true"/> if the type is registered.</returns>
    /// <remarks>The type is compared because an identifier is calculated from the type name, which is not unique across assemblies.</remarks>
    public static bool IsRegistered(Type type) => TinyhandTypeIdentifier.IsRegistered(type);

    /// <summary>
    /// Parses or deserializes the text.
    /// </summary>
    /// <param name="type">The options type.</param>
    /// <param name="text">The text.</param>
    /// <returns>The instance, or <see langword="null"/> if the type is not registered or the text is not valid.</returns>
    public static object? TryParse(Type type, ReadOnlySpan<char> text)
        => IsRegistered(type) ? TinyhandTypeIdentifier.TryParseOrDeserializeFromString(GetTypeIdentifier(type), text, SerializerOptions) : null;

    /// <summary>
    /// Reconstructs an instance with the default values.
    /// </summary>
    /// <param name="type">The options type.</param>
    /// <returns>The instance, or <see langword="null"/> if the type is not registered or reconstruction fails.</returns>
    public static object? TryReconstruct(Type type)
        => IsRegistered(type) ? TinyhandTypeIdentifier.TryReconstruct(GetTypeIdentifier(type)) : null;

    private static readonly TinyhandSerializerOptions SerializerOptions = TinyhandSerializerOptions.ConvertToStrictString;
}
