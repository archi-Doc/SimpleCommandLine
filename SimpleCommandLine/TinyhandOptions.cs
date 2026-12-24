// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Arc;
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
    /// <param name="acceptIgnoredText"><see langword="true"/> to accept the text even if Tinyhand ignores a part of it.</param>
    /// <returns>The instance, or <see langword="null"/> if the type is not registered or the text is not valid.</returns>
    public static object? TryParse([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type, ReadOnlySpan<char> text, bool acceptIgnoredText)
    {
        if (!IsRegistered(type))
        {
            return null;
        }

        var value = TinyhandTypeIdentifier.TryParseOrDeserializeFromString(GetTypeIdentifier(type), text, SerializerOptions);
        return value is null || acceptIgnoredText || IsParsedByType(type, text) || !HasIgnoredText(text) ? value : null;
    }

    /// <summary>
    /// Reconstructs an instance with the default values.
    /// </summary>
    /// <param name="type">The options type.</param>
    /// <returns>The instance, or <see langword="null"/> if the type is not registered or reconstruction fails.</returns>
    public static object? TryReconstruct(Type type)
        => IsRegistered(type) ? TinyhandTypeIdentifier.TryReconstruct(GetTypeIdentifier(type)) : null;

    /// <summary>
    /// Determines whether the text is parsed by the type itself, so that it does not follow the syntax of Tinyhand.
    /// </summary>
    /// <param name="type">The registered type.</param>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> if the type is string-convertible and the text is not enclosed in braces.</returns>
    private static bool IsParsedByType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type, ReadOnlySpan<char> text)
    {
        if (text.Length >= 2 && text[0] == SimpleParser.OpenBrace && text[^1] == SimpleParser.CloseBrace)
        {
            return false;
        }

        foreach (var x in type.GetInterfaces())
        {
            if (x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IStringConvertible<>) && x.GenericTypeArguments[0] == type)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether Tinyhand ignores a part of the text: a comment (<c>#</c>, <c>//</c>, <c>/*</c>), a modifier, or an element after the value.
    /// </summary>
    /// <param name="text">The text which was successfully deserialized.</param>
    /// <returns><see langword="true"/> if a part of the text is not included in the value.</returns>
    private static bool HasIgnoredText(ReadOnlySpan<char> text)
    {
        const int StackBufferLength = 256;

        byte[]? rented = null;
        var maxByteCount = Encoding.UTF8.GetMaxByteCount(text.Length);
        var utf8 = maxByteCount <= StackBufferLength ? stackalloc byte[StackBufferLength] : (rented = ArrayPool<byte>.Shared.Rent(maxByteCount));
        try
        {
            var reader = new TinyhandUtf8Reader(utf8.Slice(0, Encoding.UTF8.GetBytes(text, utf8)), true);
            var depth = 0;
            var topLevelCount = 0;
            while (reader.Read())
            {
                switch (reader.AtomType)
                {
                    case TinyhandAtomType.Comment or TinyhandAtomType.Modifier:
                        return true;

                    case TinyhandAtomType.Separator or TinyhandAtomType.LineFeed:
                        break;

                    case TinyhandAtomType.EndGroup:
                        depth--;
                        break;

                    default:
                        if (depth == 0 && ++topLevelCount > 1)
                        {// {1, 2} 3
                            return true;
                        }

                        if (reader.AtomType == TinyhandAtomType.StartGroup)
                        {
                            depth++;
                        }

                        break;
                }
            }

            return false;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static readonly TinyhandSerializerOptions SerializerOptions = TinyhandSerializerOptions.ConvertToStrictString;
}
