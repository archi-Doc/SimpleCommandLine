// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;

namespace SimpleCommandLine;

/// <summary>
/// Registers commands in Arc.Unit, in dependency injection, and for the parser in one call, and creates parsers from a built unit.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Register everything in <c>UnitBuilder.Configure</c>. Later registration throws <see cref="InvalidOperationException"/>.</description></item>
/// <item><description>Use the generic methods of this class. <c>context.AddCommand(typeof(TCommand))</c> of Arc.Unit does not register the command for the parser.</description></item>
/// <item><description><c>AddCommand</c> belongs to <c>CreateSimpleParser()</c>, <c>AddSubcommand</c> to <c>CreateSimpleSubcommandParser()</c>, and <c>GetSimpleCommandGroup&lt;TParentCommand&gt;()</c> to <c>CreateSimpleParser&lt;TParentCommand&gt;()</c>.</description></item>
/// </list>
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var builder = new UnitBuilder().Configure(context =>
/// {
///     context.AddCommand<GreetCommand, GreetOptions>(); // greet
///     context.AddCommand<DbCommand>(); // db (derived from SimpleCommandGroup<DbCommand>)
///     context.GetSimpleCommandGroup<DbCommand>().AddCommand<DbListCommand>(); // db list
/// });
///
/// var unit = builder.Build();
/// await unit.Context.CreateSimpleParser().ParseAndExecute(args);
/// ]]></code>
/// </example>
public static class UnitCommandExtensions
{
    /// <summary>
    /// Registers a top-level command without options.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the list.</returns>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered with an options type.</exception>
    public static bool AddCommand<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>(
        this IUnitConfigurationContext context, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand
        => GetConfigurationGroup(context, false).AddCommand<TCommand>(lifetime);

    /// <summary>
    /// Registers a top-level command and its options type.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <typeparam name="TOptions">The options type of the command. Register its nested options types with <see cref="AddOptionsType{TOptions}"/>.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the list.</returns>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered without options or with a different options type.</exception>
    public static bool AddCommand<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(
        this IUnitConfigurationContext context, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand<TOptions>
        where TOptions : new()
        => GetConfigurationGroup(context, false).AddCommand<TCommand, TOptions>(lifetime);

    /// <summary>
    /// Registers a command without options in the separate list of subcommands.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the list.</returns>
    /// <remarks>
    /// Only the parser from <see cref="CreateSimpleSubcommandParser"/> uses this list. For child commands such as <c>db list</c>, use <see cref="GetSimpleCommandGroup{TParentCommand}"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered with an options type.</exception>
    public static bool AddSubcommand<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>(
        this IUnitConfigurationContext context, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand
        => GetConfigurationGroup(context, true).AddCommand<TCommand>(lifetime);

    /// <summary>
    /// Registers a command and its options type in the separate list of subcommands.
    /// </summary>
    /// <typeparam name="TCommand">The command class, marked with <see cref="SimpleCommandAttribute"/>. Its constructor can have services as parameters.</typeparam>
    /// <typeparam name="TOptions">The options type of the command. Register its nested options types with <see cref="AddOptionsType{TOptions}"/>.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <param name="lifetime">The service lifetime of the command. It is ignored if the command is already registered as a service.</param>
    /// <returns><see langword="true"/> if the command was added; <see langword="false"/> if it was already in the list.</returns>
    /// <remarks>
    /// Only the parser from <see cref="CreateSimpleSubcommandParser"/> uses this list. For child commands such as <c>db list</c>, use <see cref="GetSimpleCommandGroup{TParentCommand}"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Registration is complete, or the command is already registered without options or with a different options type.</exception>
    public static bool AddSubcommand<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(
        this IUnitConfigurationContext context, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TCommand : ISimpleCommand<TOptions>
        where TOptions : new()
        => GetConfigurationGroup(context, true).AddCommand<TCommand, TOptions>(lifetime);

    /// <summary>
    /// Registers an options type that is used as the type of an option (nested options).
    /// </summary>
    /// <typeparam name="TOptions">The nested options type.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <remarks>
    /// The options type of a command is registered by <c>AddCommand</c>. This method does not add a service to dependency injection.
    /// For an example, see <see cref="SimpleParserBuilder.AddOptionsType{TOptions}"/>.<br/>
    /// Do not use it for types such as <see cref="DateTime"/> or <see cref="Guid"/>. They cannot be converted, and their values would be lost without an error. Use a string option instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Registration is complete.</exception>
    public static void AddOptionsType<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TOptions>(this IUnitConfigurationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.GetCustomContext<SimpleCommandConfiguration>().Builder.AddOptionsType<TOptions>();
    }

    /// <summary>
    /// Gets an object that registers the child commands of a command group.
    /// </summary>
    /// <typeparam name="TParentCommand">The class of the group, usually derived from <see cref="SimpleCommandGroup{TSelf}"/>.</typeparam>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <returns>An object that registers child commands.</returns>
    /// <remarks>
    /// Register the group itself too: with <c>AddCommand</c> for a top-level group, or as a child of another group to nest them.
    /// </remarks>
    /// <example>
    /// <code><![CDATA[
    /// context.AddCommand<DbCommand>(); // db
    /// context.GetSimpleCommandGroup<DbCommand>().AddCommand<DbListCommand>(); // db list
    /// ]]></code>
    /// </example>
    /// <exception cref="InvalidOperationException">Registration is complete.</exception>
    [UnconditionalSuppressMessage("Trimming", "IL2087", Justification = "Arc.Unit GetCommandGroup uses the type only as a dictionary key; no additional members are accessed.")]
    public static SimpleCommandGroupBuilder GetSimpleCommandGroup<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TParentCommand>(this IUnitConfigurationContext context)
        where TParentCommand : ISimpleCommand
    {
        ArgumentNullException.ThrowIfNull(context);
        var configuration = context.GetCustomContext<SimpleCommandConfiguration>();
        _ = configuration.Builder; // Reject late configuration before modifying Arc.Unit's groups.
        return new SimpleCommandGroupBuilder(configuration, context.GetCommandGroup(typeof(TParentCommand)));
    }

    /// <summary>
    /// Creates a parser for the top-level commands, which are registered with <c>AddCommand</c>.
    /// </summary>
    /// <param name="context">The context of the built unit: <c>unit.Context</c>.</param>
    /// <param name="parserOptions">
    /// The settings, or null for <see cref="SimpleParserOptions.Standard"/>.
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// </param>
    /// <returns>A new parser with its own state.</returns>
    /// <remarks>
    /// For scoped services, create a scope and pass <c>SimpleParserOptions.Standard with { ServiceProvider = scope.ServiceProvider }</c>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A command or a nested options type was not registered with the generic methods of this class, or a declaration is invalid.</exception>
    public static SimpleParser CreateSimpleParser(this UnitContext context, SimpleParserOptions? parserOptions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return GetRegistry(context).CreateParser(context.CommandTypes, WithServiceProvider(context, parserOptions));
    }

    /// <summary>
    /// Creates a parser for the child commands of a command group.
    /// </summary>
    /// <typeparam name="TParentCommand">The class of the group.</typeparam>
    /// <param name="context">The context of the built unit: <c>unit.Context</c>.</param>
    /// <param name="parserOptions">
    /// The settings, or null for <see cref="SimpleParserOptions.Standard"/>.
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// </param>
    /// <returns>A new parser with its own state.</returns>
    /// <remarks>
    /// A <see cref="SimpleCommandGroup{TSelf}"/> creates its parser itself. Use this method only to run child commands without the group.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A command or a nested options type was not registered with the generic methods of this class, or a declaration is invalid.</exception>
    public static SimpleParser CreateSimpleParser<TParentCommand>(this UnitContext context, SimpleParserOptions? parserOptions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return GetRegistry(context).CreateParser(context.GetCommandTypes(typeof(TParentCommand)), WithServiceProvider(context, parserOptions));
    }

    /// <summary>
    /// Creates a parser for the separate list of subcommands, which are registered with <c>AddSubcommand</c>.
    /// </summary>
    /// <param name="context">The context of the built unit: <c>unit.Context</c>.</param>
    /// <param name="parserOptions">
    /// The settings, or null for <see cref="SimpleParserOptions.Standard"/>.
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// </param>
    /// <returns>A new parser with its own state.</returns>
    /// <exception cref="InvalidOperationException">A command or a nested options type was not registered with the generic methods of this class, or a declaration is invalid.</exception>
    public static SimpleParser CreateSimpleSubcommandParser(this UnitContext context, SimpleParserOptions? parserOptions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return GetRegistry(context).CreateParser(context.SubcommandTypes, WithServiceProvider(context, parserOptions));
    }

    private static SimpleCommandGroupBuilder GetConfigurationGroup(IUnitConfigurationContext context, bool subcommands)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configuration = context.GetCustomContext<SimpleCommandConfiguration>();
        _ = configuration.Builder;
        return new SimpleCommandGroupBuilder(configuration, subcommands ? context.GetSubcommandGroup() : context.GetTopLevelCommandGroup());
    }

    private static SimpleCommandRegistry GetRegistry(UnitContext context)
        => context.ServiceProvider.GetService<SimpleCommandRegistry>()
            ?? throw new InvalidOperationException("No SimpleCommandLine registry is available. Use the generic context.AddCommand/AddSubcommand methods during UnitBuilder.Configure.");

    private static SimpleParserOptions WithServiceProvider(UnitContext context, SimpleParserOptions? options)
    {
        options ??= SimpleParserOptions.Standard;
        return options.ServiceProvider is not null ? options : options with { ServiceProvider = context.ServiceProvider };
    }
}
