// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;

namespace SimpleCommandLine;

/// <summary>
/// Provides the base class of a command that runs child commands registered in Arc.Unit, such as <c>db list</c>.
/// </summary>
/// <typeparam name="TSelf">The derived class itself.</typeparam>
/// <remarks>
/// <list type="bullet">
/// <item><description>Add <see cref="SimpleCommandAttribute"/> to the derived class, and set <see cref="SimpleCommandAttribute.IsCommandGroup"/> to <see langword="true"/>.</description></item>
/// <item><description>Register the group with <c>context.AddCommand&lt;TSelf&gt;()</c>, and its child commands with <see cref="UnitCommandExtensions.GetSimpleCommandGroup{TParentCommand}"/>.</description></item>
/// <item><description>By default, the group requires a command name, rejects unknown option names, and shows only the command names as help. Pass <c>parserOptions</c> to the constructor to change this.</description></item>
/// <item><description>The group writes the errors of child commands, but does not set an exit code.</description></item>
/// <item><description>Do not run a group again until the previous execution has finished.</description></item>
/// </list>
/// Without Arc.Unit, implement <see cref="ISimpleCommand"/> with <see cref="SimpleCommandAttribute.IsCommandGroup"/>, and pass <c>args</c> to another <see cref="SimpleParser"/>.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [SimpleCommand("db", Description = "Database commands.", IsCommandGroup = true)]
/// public class DbCommand : SimpleCommandGroup<DbCommand>
/// {
///     public DbCommand(SimpleCommandRegistry registry, UnitContext context)
///         : base(registry, context, "list") // "db" without arguments runs "db list".
///     {
///     }
/// }
///
/// // In UnitBuilder.Configure:
/// context.AddCommand<DbCommand>();
/// context.GetSimpleCommandGroup<DbCommand>().AddCommand<DbListCommand>();
/// ]]></code>
/// </example>
public abstract class SimpleCommandGroup<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSelf> : ISimpleCommand
    where TSelf : SimpleCommandGroup<TSelf>
{
    /// <summary>
    /// Registers this group in Arc.Unit only, and returns the Arc.Unit group for its child commands. New code should use <see cref="UnitCommandExtensions"/> instead.
    /// </summary>
    /// <param name="context">The context passed to <c>UnitBuilder.Configure</c>.</param>
    /// <param name="parentCommandType">The class of the parent group, or null to add this group to the separate list of subcommands.</param>
    /// <param name="lifetime">The service lifetime of this group.</param>
    /// <returns>The Arc.Unit group that holds the child commands.</returns>
    /// <remarks>
    /// The commands are not added to <see cref="SimpleCommandRegistry"/>. Use the constructor without a registry, which is not suitable for trimming and NativeAOT, or the constructor with a <see cref="SimpleParserBuilder"/>.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Arc.Unit GetCommandGroup uses the type only as a dictionary key. AddCommand registers a DI ServiceDescriptor; its required public constructors are preserved.")]
    [UnconditionalSuppressMessage("Trimming", "IL2087", Justification = "Arc.Unit GetCommandGroup uses the type as a key and AddCommand registers a DI ServiceDescriptor. Only public constructors are required; command dispatch is handled separately by SimpleParserBuilder.")]
    public static CommandGroup RegisterAndGetChildGroup(IUnitConfigurationContext context, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type? parentCommandType = null, ServiceLifetime lifetime = ServiceLifetime.Scoped)
    {
        var commandType = typeof(TSelf);

        // Add a command type to the parent.
        CommandGroup group;
        if (parentCommandType != null)
        {
            group = context.GetCommandGroup(parentCommandType);
        }
        else
        {
            group = context.GetSubcommandGroup();
        }

        group.AddCommand(commandType, lifetime);

        // Get the command group.
        group = context.GetCommandGroup(commandType);
        return group;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleCommandGroup{TSelf}"/> class that uses runtime reflection. This is not suitable for trimming and NativeAOT.
    /// </summary>
    /// <param name="context">The context of the unit. Inject it.</param>
    /// <param name="defaultCommandLine">The command line to run if the group receives no arguments, such as <c>"list"</c>. If it is null, the parser processes the empty input.</param>
    /// <param name="parserOptions">
    /// The settings of the parser for the child commands, or null for the defaults of a group (see <see cref="SimpleCommandGroup{TSelf}"/>).
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// </param>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public SimpleCommandGroup(UnitContext context, string? defaultCommandLine = null, SimpleParserOptions? parserOptions = null)
        : this(context, defaultCommandLine, parserOptions, static (types, options) => new SimpleParser(types, options))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleCommandGroup{TSelf}"/> class with a builder that contains all child commands.
    /// </summary>
    /// <param name="parserBuilder">The builder. Register all child commands and their nested options types in it.</param>
    /// <param name="context">The context of the unit. Inject it.</param>
    /// <param name="defaultCommandLine">The command line to run if the group receives no arguments, such as <c>"list"</c>. If it is null, the parser processes the empty input.</param>
    /// <param name="parserOptions">
    /// The settings of the parser for the child commands, or null for the defaults of a group (see <see cref="SimpleCommandGroup{TSelf}"/>).
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// </param>
    public SimpleCommandGroup(SimpleParserBuilder parserBuilder, UnitContext context, string? defaultCommandLine = null, SimpleParserOptions? parserOptions = null)
        : this(context, defaultCommandLine, parserOptions, (types, options) => parserBuilder.Build(options, types))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleCommandGroup{TSelf}"/> class with the commands registered in the unit. This is the recommended constructor.
    /// </summary>
    /// <param name="registry">The registry of the unit. Inject it.</param>
    /// <param name="context">The context of the unit. Inject it.</param>
    /// <param name="defaultCommandLine">The command line to run if the group receives no arguments, such as <c>"list"</c>. If it is null, the parser processes the empty input.</param>
    /// <param name="parserOptions">
    /// The settings of the parser for the child commands, or null for the defaults of a group (see <see cref="SimpleCommandGroup{TSelf}"/>).
    /// If <see cref="SimpleParserOptions.ServiceProvider"/> is null, the service provider of the unit is used.
    /// To create child commands in a scope, inject an <see cref="IServiceProvider"/> and set it there.
    /// </param>
    public SimpleCommandGroup(SimpleCommandRegistry registry, UnitContext context, string? defaultCommandLine = null, SimpleParserOptions? parserOptions = null)
        : this(context, defaultCommandLine, parserOptions, (types, options) => registry.CreateParser(types, options))
    {
    }

    private SimpleCommandGroup(UnitContext context, string? defaultCommandLine, SimpleParserOptions? parserOptions, Func<IEnumerable<Type>, SimpleParserOptions, SimpleParser> createParser)
    {
        this.createParser = createParser;
        this.commandTypes = context.GetCommandTypes(typeof(TSelf));

        if (parserOptions != null)
        {
            this.ParserOptions = parserOptions.ServiceProvider is not null ? parserOptions : parserOptions with { ServiceProvider = context.ServiceProvider };
        }
        else
        {
            this.ParserOptions = SimpleParserOptions.Standard with
            {
                ServiceProvider = context.ServiceProvider,
                RequireCommandName = true,
                RejectUnknownOptionNames = true,
                DisplayUsage = false,
                DisplayCommandListAsHelp = true,
            };
        }

        this.defaultCommandLine = defaultCommandLine;
    }

    /// <summary>
    /// Runs a child command, or the default command line if there are no arguments.
    /// </summary>
    /// <param name="args">The name of the child command and its arguments.</param>
    /// <param name="cancellationToken">The token passed to the child command.</param>
    /// <returns>A task that completes when the child command has finished.</returns>
    public Task Execute(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 && this.defaultCommandLine != null)
        {// Default command line
            return this.Parser.ParseAndExecute(this.defaultCommandLine, cancellationToken);
        }

        return this.Parser.ParseAndExecute(args, cancellationToken);
    }

    /// <summary>
    /// Gets the settings of the parser for the child commands.
    /// </summary>
    public SimpleParserOptions ParserOptions { get; }

    /// <summary>
    /// Gets the parser for the child commands. It is created on first access, and then reused.
    /// </summary>
    public SimpleParser Parser
    {
        get
        {
            this.parser ??= this.createParser(this.commandTypes, this.ParserOptions);
            return this.parser;
        }
    }

    private readonly Type[] commandTypes;
    private readonly Func<IEnumerable<Type>, SimpleParserOptions, SimpleParser> createParser;
    private readonly string? defaultCommandLine;
    private SimpleParser? parser;
}
