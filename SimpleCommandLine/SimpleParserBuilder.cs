// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace SimpleCommandLine;

/// <summary>
/// Registers commands and creates parsers. Start here to use the library.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Register each command with <c>AddCommand</c>. The first one becomes the default command, unless another one is marked with <see cref="SimpleCommandAttribute.IsDefault"/>.</description></item>
/// <item><description>Register each nested options type with <see cref="AddOptionsType{TOptions}"/>. The options type of a command is registered by <c>AddCommand</c>.</description></item>
/// <item><description>All registered types are preserved for trimming and NativeAOT.</description></item>
/// <item><description>A builder can create any number of parsers. Later registration does not change existing parsers.</description></item>
/// <item><description>Do not use a builder from several threads at the same time.</description></item>
/// </list>
/// With Arc.Unit, register commands with <see cref="UnitCommandExtensions"/> instead.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var parser = new SimpleParserBuilder()
///     .AddCommand<GreetCommand, GreetOptions>() // GreetCommand implements ISimpleCommand<GreetOptions>.
///     .AddCommand<ListCommand>()                // ListCommand implements ISimpleCommand.
///     .Build();
///
/// await parser.ParseAndExecute(args);
/// ]]></code>
/// </example>
public sealed class SimpleParserBuilder
{
    /// <summary>
    /// Registers a command without options.
    /// </summary>
    /// <typeparam name="TCommand">
    /// The command class, marked with <see cref="SimpleCommandAttribute"/>.
    /// It needs a public parameterless constructor, unless <see cref="SimpleParserOptions.ServiceProvider"/> creates it.
    /// </typeparam>
    /// <returns>This builder.</returns>
    /// <remarks>Registering the same command again has no effect.</remarks>
    /// <exception cref="InvalidOperationException">The command is already registered with an options type.</exception>
    public SimpleParserBuilder AddCommand<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>()
        where TCommand : ISimpleCommand
    {
        if (this.IsRegistered(typeof(TCommand), null))
        {
            return this;
        }

        this.AddRegistration(new SimpleCommandRegistration(
            typeof(TCommand),
            null,
            static (command, options, args, cancellationToken) => ((ISimpleCommand)command).Execute(args, cancellationToken)));
        return this;
    }

    /// <summary>
    /// Registers a command and its options type.
    /// </summary>
    /// <typeparam name="TCommand">
    /// The command class, marked with <see cref="SimpleCommandAttribute"/>.
    /// It needs a public parameterless constructor, unless <see cref="SimpleParserOptions.ServiceProvider"/> creates it.
    /// </typeparam>
    /// <typeparam name="TOptions">The options type of the command. Mark its members with <see cref="SimpleOptionAttribute"/>.</typeparam>
    /// <returns>This builder.</returns>
    /// <remarks>
    /// If an option has another options type, register that type with <see cref="AddOptionsType{TOptions}"/>. Registering the same command again has no effect.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The command is already registered without options or with a different options type.</exception>
    public SimpleParserBuilder AddCommand<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>()
        where TCommand : ISimpleCommand<TOptions>
        where TOptions : new()
    {
        if (this.IsRegistered(typeof(TCommand), typeof(TOptions)))
        {
            return this;
        }

        this.AddOptionsType<TOptions>();
        this.AddRegistration(new SimpleCommandRegistration(
            typeof(TCommand),
            typeof(TOptions),
            static (command, options, args, cancellationToken) => ((ISimpleCommand<TOptions>)command).Execute((TOptions)options!, args, cancellationToken)));
        return this;
    }

    /// <summary>
    /// Registers an options type that is used as the type of an option (nested options).
    /// </summary>
    /// <typeparam name="TOptions">The nested options type.</typeparam>
    /// <returns>This builder.</returns>
    /// <remarks>
    /// Call this method for every nested type, including types nested in other nested types. Otherwise, <see cref="Build(SimpleParserOptions)"/> throws an exception.<br/>
    /// All text in the value must belong to an option of the nested type. Unknown option names and extra values are errors: <c>-server example.com</c> has no option name, and is only valid if the nested type has a required option.<br/>
    /// Do not call it for types such as <see cref="DateTime"/> or <see cref="Guid"/>. Their values cannot be converted, so parsing fails. Use a string option instead.<br/>
    /// Collections such as <c>List&lt;int&gt;</c> and types marked with <c>[TinyhandObject]</c> also accept Tinyhand text, such as <c>-ids "{1, 2, 3}"</c>. Comments in it are errors, but Tinyhand ignores unknown member names.
    /// </remarks>
    /// <example>
    /// <code><![CDATA[
    /// public class EndpointOptions
    /// {
    ///     [SimpleOption("port")]
    ///     public int Port { get; set; } = 80;
    /// }
    ///
    /// public class ConnectOptions
    /// {
    ///     [SimpleOption("server")] // connect -server "{-port 8080}"
    ///     public EndpointOptions Server { get; set; } = new();
    /// }
    ///
    /// var parser = new SimpleParserBuilder()
    ///     .AddCommand<ConnectCommand, ConnectOptions>()
    ///     .AddOptionsType<EndpointOptions>()
    ///     .Build();
    /// ]]></code>
    /// </example>
    public SimpleParserBuilder AddOptionsType<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>()
    {
        this.PreserveOptionsType(typeof(TOptions));
        return this;
    }

    /// <summary>
    /// Creates a parser for the registered commands.
    /// </summary>
    /// <param name="parserOptions">The settings, or null for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <returns>A new parser with its own state.</returns>
    /// <exception cref="InvalidOperationException">
    /// A declaration is invalid. For example, a command class has no <see cref="SimpleCommandAttribute"/>, a name is used twice,
    /// a nested options type is not registered, or a type has no public parameterless constructor.
    /// </exception>
    public SimpleParser Build(SimpleParserOptions? parserOptions = null)
        => this.Build(parserOptions, this.commands.Keys);

    /// <summary>
    /// Parses a command-line string into an options object, without a command.
    /// </summary>
    /// <typeparam name="TOptions">The options type. It does not need to be registered, but its nested options types do.</typeparam>
    /// <param name="commandLine">The options, without a command name. See <see cref="SimpleParser.Parse(string)"/> for the rules.</param>
    /// <param name="options">The options object, or the default value if the method returns <see langword="false"/>.</param>
    /// <param name="instanceToUpdate">
    /// An object to update, or null to create a new one. For a structure, its default value also creates a new one.
    /// Omitted options keep their values, but required options must be supplied again.
    /// </param>
    /// <returns><see langword="true"/> if all required options have values; <see langword="false"/> if a value is missing or the object cannot be created.</returns>
    /// <remarks>
    /// Unknown option names, extra values, and invalid values are ignored, also in nested options, and <see cref="SimpleParserOptions.Standard"/> is used.
    /// To report such errors or to show help, use a command and <see cref="SimpleParser.Parse(string)"/>.<br/>
    /// If the method returns <see langword="false"/>, <paramref name="instanceToUpdate"/> may be partly updated.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The options type is invalid, or a nested options type is not registered.</exception>
    public bool TryParseOptions<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(
        string commandLine, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
    {
        this.AddOptionsType<TOptions>();
        return SimpleParser.TryParseOptionsCore(null, commandLine, out options, instanceToUpdate, this.resolveType ??= this.ResolveType, ref this.optionSet);
    }

    /// <summary>
    /// Parses an array of arguments, such as the <c>args</c> of <c>Main</c>, into an options object, without a command.
    /// </summary>
    /// <typeparam name="TOptions">The options type. It does not need to be registered, but its nested options types do.</typeparam>
    /// <param name="args">The options, without a command name. See <see cref="SimpleParser.Parse(string[])"/> for the rules.</param>
    /// <param name="options">The options object, or the default value if the method returns <see langword="false"/>.</param>
    /// <param name="instanceToUpdate">
    /// An object to update, or null to create a new one. For a structure, its default value also creates a new one.
    /// Omitted options keep their values, but required options must be supplied again.
    /// </param>
    /// <returns><see langword="true"/> if all required options have values; <see langword="false"/> if a value is missing or the object cannot be created.</returns>
    /// <remarks>
    /// Unknown option names, extra values, and invalid values are ignored, also in nested options, and <see cref="SimpleParserOptions.Standard"/> is used.
    /// To report such errors or to show help, use a command and <see cref="SimpleParser.Parse(string[])"/>.<br/>
    /// If the method returns <see langword="false"/>, <paramref name="instanceToUpdate"/> may be partly updated.
    /// </remarks>
    /// <example>
    /// <code><![CDATA[
    /// var builder = new SimpleParserBuilder();
    /// if (builder.TryParseOptions<GreetOptions>(args, out var options))
    /// {
    ///     Console.WriteLine(options.Name);
    /// }
    /// ]]></code>
    /// </example>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The options type is invalid, or a nested options type is not registered.</exception>
    public bool TryParseOptions<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(
        string[] args, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        this.AddOptionsType<TOptions>();
        return SimpleParser.TryParseOptionsCore(args, null, out options, instanceToUpdate, this.resolveType ??= this.ResolveType, ref this.optionSet);
    }

    internal SimpleParser Build(SimpleParserOptions? parserOptions, IEnumerable<Type> commandTypes)
        => this.CreateRegistry().CreateParser(commandTypes, parserOptions);

    internal SimpleCommandRegistry CreateRegistry() => this.registry ??= new(this.commands, this.optionsTypes);

    private PreservedType ResolveType(Type type)
        => this.optionsTypes.TryGetValue(type, out var preserved)
            ? preserved
            : throw new InvalidOperationException($"Options type '{type}' is not registered. Call SimpleParserBuilder.AddOptionsType<{type.Name}>() before building the parser.");

    private void PreserveOptionsType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type; // A nullable structure
        if (this.optionsTypes.ContainsKey(type))
        {
            return;
        }

        this.optionsTypes.Add(type, new PreservedType(type));
        this.registry = null;

        if (type.BaseType is { } baseType && baseType != typeof(object))
        {
            this.PreserveOptionsType(baseType);
        }
    }

    private bool IsRegistered(Type commandType, Type? optionsType)
    {
        if (!this.commands.TryGetValue(commandType, out var registration))
        {
            return false;
        }

        if (registration.OptionsType != optionsType)
        {
            throw new InvalidOperationException($"Command type '{commandType}' is already registered with a different options type.");
        }

        return true;
    }

    private void AddRegistration(SimpleCommandRegistration registration)
    {
        this.commands.Add(registration.CommandType, registration);
        this.registry = null;
    }

    private readonly Dictionary<Type, SimpleCommandRegistration> commands = new();
    private readonly Dictionary<Type, PreservedType> optionsTypes = new();
    private SimpleCommandRegistry? registry;
    private Func<Type, PreservedType>? resolveType;
    private SimpleParser.OptionSet? optionSet; // Reused by TryParseOptions
}
