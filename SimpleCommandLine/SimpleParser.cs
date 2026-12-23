// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Arc;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;

namespace SimpleCommandLine;

/// <summary>
/// Parses command-line options and dispatches commands, help, or version output.
/// </summary>
/// <remarks>
/// Use <see cref="SimpleParserBuilder"/> for trimming and NativeAOT. A parser holds mutable parse state;
/// finish each command execution before reusing it and use separate parsers for concurrent operations.
/// </remarks>
public class SimpleParser : ISimpleParser
{
    /// <summary>
    /// The command/option name which displays a help message.
    /// </summary>
    public const string HelpName = "help";

    /// <summary>
    /// The alias of <see cref="HelpName"/>, available when <see cref="SimpleParserOptions.GenerateAliases"/> is enabled.
    /// </summary>
    public const string HelpAlias = "h";

    /// <summary>
    /// The command/option name which displays the version.
    /// </summary>
    public const string VersionName = "version";

    /// <summary>
    /// The character which separates a command line into multiple command lines.
    /// </summary>
    public const char CommandSeparator = '|';

    /// <summary>
    /// The character which separates arguments (like whitespace, but it does not produce a separator token).
    /// </summary>
    public const char ArgumentSeparator = ',';

    /// <summary>
    /// The string representation of <see cref="CommandSeparator"/>.
    /// </summary>
    public const string CommandSeparatorString = "|";

    /// <summary>
    /// The name of the environment variable which holds the command name (see <see cref="SimpleParserOptions.ReadCommandFromEnvironment"/>).
    /// </summary>
    public const string CommandEnvironmentVariableName = "Command";

    /// <summary>
    /// Gets the default argument delimiter (a triple quote).
    /// </summary>
    public static ReadOnlySpan<char> DefaultArgumentDelimiter => "\"\"\"";

    internal const string IndentString = "  ";
    internal const string IndentString2 = "    ";
    internal const int DefaultWindowWidth = 80;
    internal const int MaxWindowWidth = 1024;
    internal const char OpenBrace = '{'; // '['
    internal const char CloseBrace = '}'; // ']'
    internal const char Quote = '\"';
    internal const string TripleQuotes = "\"\"\"";
    internal const char SingleQuote = '\'';
    internal const char OptionPrefix = '-';
    internal const char DelimiterChar = (char)0x1E; // Record separator

    /// <summary>
    /// Parses the arguments into an options class, without registering any command.<br/>
    /// Each array element is one argument; spaces, empty values and literal quotes are preserved.
    /// </summary>
    /// <typeparam name="TOptions">The type of the options class.</typeparam>
    /// <param name="args">The arguments.</param>
    /// <param name="options">When this method returns, contains the parsed options.</param>
    /// <param name="instanceToUpdate">The instance to set the values on. Use <see langword="null"/> (<see langword="default"/> for a structure) to create a new instance.</param>
    /// <returns><see langword="true"/> if an instance is available and required values are supplied; otherwise, <see langword="false"/>.</returns>
    /// <remarks>Unknown names and invalid optional values are ignored. An existing instance may be partially updated on failure.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static bool TryParseOptions<TOptions>(string[] args, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        return TryParseOptionsCore(args, null, out options, instanceToUpdate, PreservedType.FromReflection, ref OptionSetCache<TOptions>.OptionSet);
    }

    /// <summary>
    /// Parses the command line into an options class, without registering any command.
    /// </summary>
    /// <typeparam name="TOptions">The type of the options class.</typeparam>
    /// <param name="commandLine">The command line.</param>
    /// <param name="options">When this method returns, contains the parsed options.</param>
    /// <param name="instanceToUpdate">The instance to set the values on. Use <see langword="null"/> (<see langword="default"/> for a structure) to create a new instance.</param>
    /// <returns>
    /// <see langword="true"/> if the options are created. Unknown option names and values that cannot be converted
    /// are ignored; a missing required value or an instance creation failure results in <see langword="false"/>.
    /// </returns>
    /// <remarks>Required values must be supplied on each call. An existing instance may be partially updated on failure.</remarks>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static bool TryParseOptions<TOptions>(string commandLine, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
        => TryParseOptionsCore(null, commandLine, out options, instanceToUpdate, PreservedType.FromReflection, ref OptionSetCache<TOptions>.OptionSet);

    /// <summary>
    /// Holds a registered command's metadata, options, and cached execution instance.
    /// </summary>
    public class Command
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Command"/> class.
        /// </summary>
        /// <param name="parser">The parser which owns this command.</param>
        /// <param name="commandType">The command type. It must implement <see cref="ISimpleCommand"/> or <see cref="ISimpleCommand{TOptions}"/>.</param>
        /// <param name="attribute">The <see cref="SimpleCommandAttribute"/> of the command type.</param>
        /// <exception cref="InvalidOperationException">The command type is not a valid command.</exception>
        [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
        public Command(SimpleParser parser, Type commandType, SimpleCommandAttribute attribute)
            : this(parser, SimpleCommandRegistration.FromReflection(commandType), attribute)
        {
        }

        internal Command(SimpleParser parser, SimpleCommandRegistration registration, SimpleCommandAttribute attribute)
        {
            this.Parser = parser;
            this.registration = registration;
            this.CommandName = attribute.CommandName;
            this.Alias = attribute.Alias?.Trim() ?? string.Empty;
            this.IsDefault = attribute.IsDefault || this.CommandName.Length == 0;
            this.Description = attribute.Description;
            this.IsCommandGroup = attribute.IsCommandGroup;

            if (this.Parser.ParserOptions.ServiceProvider is null && !registration.HasConstructor)
            {
                throw new InvalidOperationException($"Default constructor (parameterless constructor) is required for type '{registration.CommandType}'.");
            }

            this.OptionSet = new OptionSet(this.Parser, registration.OptionsType);
        }

        /// <summary>
        /// Executes the command with the options and the remaining arguments of the last parse.
        /// </summary>
        /// <param name="cancellationToken">A token used to cancel the command execution.</param>
        /// <returns>A task that represents the command execution.</returns>
        public Task Execute(CancellationToken cancellationToken)
        {
            var args = this.OptionSet.RemainingArguments ?? [];
            return this.registration.Execute(this.CommandInstance, this.OptionSet.Instance, args, cancellationToken) ?? Task.CompletedTask;
        }

        /// <summary>
        /// Gets the parser which owns this command.
        /// </summary>
        public SimpleParser Parser { get; }

        /// <summary>
        /// Gets the type of the command class.
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public Type CommandType => this.registration.CommandType;

        /// <summary>
        /// Gets the implemented interface: <see cref="ISimpleCommand"/> or the generic definition of <see cref="ISimpleCommand{TOptions}"/>.
        /// </summary>
        public Type CommandInterface => this.registration.CommandInterface;

        /// <summary>
        /// Gets the type of the options class, or <see langword="null"/> if the command has no options.
        /// </summary>
        public Type? OptionsType => this.registration.OptionsType;

        /// <summary>
        /// Gets the name of the command.
        /// </summary>
        public string CommandName { get; }

        /// <summary>
        /// Gets the explicit or generated alias, or <see cref="string.Empty"/> if none was registered.
        /// </summary>
        public string Alias { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether this is the selected default command; false when a command name is required.
        /// </summary>
        public bool IsDefault { get; internal set; }

        /// <summary>
        /// Gets or sets the description shown in a help message.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets a value indicating whether this command is a command group (it accepts unknown option names and forwards help to its own parser).
        /// </summary>
        public bool IsCommandGroup { get; }

        /// <summary>
        /// Gets the options of this command.
        /// </summary>
        public OptionSet OptionSet { get; }

        /// <summary>
        /// Gets the cached command instance, resolving it from the service provider or its parameterless constructor on first access.
        /// </summary>
        /// <remarks>The instance is reused by this parser, including when its DI registration is transient.</remarks>
        /// <exception cref="InvalidOperationException">The provider does not resolve the command and no parameterless constructor is available.</exception>
        public object CommandInstance => this.commandInstance ??=
            this.Parser.ParserOptions.ServiceProvider?.GetService(this.CommandType) ??
            this.registration.CreateInstance() ??
            throw new InvalidOperationException($"Command type '{this.CommandType}' was not resolved by the service provider and has no parameterless constructor.");

        /// <summary>
        /// Appends the name, the description and the options of this command to a help message.
        /// </summary>
        /// <param name="sb">The destination.</param>
        internal void AppendCommand(StringBuilder sb)
        {
            sb.AppendLine($"{this.CommandName} {this.Description}");

            this.OptionSet.AppendOption(sb, false);
        }

        private readonly SimpleCommandRegistration registration;
        private object? commandInstance;
    }

    /// <summary>
    /// Holds an options type's members, parsed instance, and remaining arguments.
    /// </summary>
    public class OptionSet
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="OptionSet"/> class.
        /// </summary>
        /// <param name="parser">The parser which collects error messages.</param>
        /// <param name="optionsType">The type of the options class. Use <see langword="null"/> for a command without options.</param>
        /// <param name="parent">The option set which contains this nested one, used to detect a circular dependency.</param>
        /// <exception cref="InvalidOperationException">The options type is not valid (circular dependency, duplicate option name, and so on).</exception>
        internal OptionSet(ISimpleParser parser, Type? optionsType, OptionSet? parent = null)
        {
            this.Parser = parser;
            this.parent = parent;
            this.ShortNameToOption = new(StringComparer.OrdinalIgnoreCase);
            if (optionsType is null)
            {
                this.LongNameToOption = new(StringComparer.OrdinalIgnoreCase);
                this.Options = new();
            }
            else
            {
                optionsType = Nullable.GetUnderlyingType(optionsType) ?? optionsType; // A nullable structure
                if (parent is not null)
                {
                    ThrowIfCircular(optionsType, parent);
                }

                this.OptionsType = parser.ResolveType(optionsType).Type;
                this.metadata = OptionsMetadata.Get(this.OptionsType);
                if (!this.metadata.HasConstructor && !TinyhandOptions.IsRegistered(this.OptionsType))
                {
                    throw new InvalidOperationException($"Default constructor (parameterless constructor) is required for type '{this.OptionsType}'.");
                }

                var members = this.metadata.Members;
                this.LongNameToOption = new(members.Length, StringComparer.OrdinalIgnoreCase);
                this.Options = new(members.Length);
                foreach (var (member, attribute) in members)
                {
                    var option = new Option(this, member, attribute);
                    this.Options.Add(option);

                    if (!this.LongNameToOption.TryAdd(option.LongName, option))
                    {
                        ThrowDuplicateName("Long option name", option.LongName, this.OptionsType);
                    }

                    if (option.ShortName is not null && !this.ShortNameToOption.TryAdd(option.ShortName, option))
                    {
                        ThrowDuplicateName("Short option name", option.ShortName, this.OptionsType);
                    }

                    this.hasRequiredOption |= option.IsRequired;
                    this.hasEnvironmentOption |= option.ReadFromEnvironment;
                    this.hasNestedOption |= option.NestedOptionSet is not null;
                }
            }

            this.longNameLookup = this.LongNameToOption.GetAlternateLookup<ReadOnlySpan<char>>();
            this.shortNameLookup = this.ShortNameToOption.GetAlternateLookup<ReadOnlySpan<char>>();

            static void ThrowIfCircular(Type optionsType, OptionSet parent)
            {
                var names = new List<string>();
                var circular = false;
                for (var x = parent; x is not null; x = x.parent)
                {
                    names.Add(x.OptionsType!.Name);
                    circular |= x.OptionsType == optionsType;
                }

                if (circular)
                {
                    throw new InvalidOperationException($"Circular dependency of option classes is detected ({string.Join(SimpleParser.OptionPrefix, names)}).");
                }
            }
        }

        /// <summary>
        /// Parses the arguments and sets the values of <see cref="Instance"/>.<br/>
        /// Arguments which are not consumed as an option are stored in <see cref="RemainingArguments"/>.
        /// </summary>
        /// <param name="args">Raw tokens, such as those returned by <see cref="SimpleParserHelper.SplitArguments"/>.</param>
        /// <param name="startIndex">The index at which parsing starts, from zero through the array length.</param>
        /// <param name="acceptUnknownOptionName">
        /// <see langword="true"/> to ignore an unknown option name even when <see cref="SimpleParserOptions.RejectUnknownOptionNames"/> is enabled.
        /// </param>
        /// <returns><see langword="true"/> if the arguments are successfully parsed.</returns>
        /// <remarks>
        /// Normalizes token values and updates the existing options instance; unspecified values are retained.
        /// For already processed arguments, use <see cref="SimpleParser.Parse(string[])"/> instead.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> is outside the array bounds.</exception>
        public bool Parse(string[] args, int startIndex, bool acceptUnknownOptionName)
        {
            ArgumentNullException.ThrowIfNull(args);
            ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(startIndex, args.Length);
            return this.ParseCore(new(args, true), startIndex, acceptUnknownOptionName);
        }

        /// <summary>
        /// Splits the command line and parses the tokens up to the first command separator.
        /// </summary>
        /// <param name="commandLine">The command line.</param>
        /// <param name="acceptUnknownOptionName"><see langword="true"/> to ignore an unknown option name.</param>
        /// <returns><see langword="true"/> if the arguments are successfully parsed.</returns>
        internal bool ParseCore(ReadOnlySpan<char> commandLine, bool acceptUnknownOptionName)
        {
            var ranges = new SimpleParserHelper.RangeList(stackalloc int[SimpleParserHelper.RangeList.InitialLength]);
            try
            {
                SimpleParserHelper.SplitFirstCommand(commandLine, this.Parser.ParserOptions, ref ranges);
                return this.ParseCore(new(commandLine, ranges.AsSpan()), 0, acceptUnknownOptionName);
            }
            finally
            {
                ranges.Dispose();
            }
        }

        internal bool ParseCore(in ArgumentList args, int startIndex, bool acceptUnknownOptionName)
        {
            this.ResetState();
            this.remainingIndexes?.Clear();
            var instance = this.Instance;
            if (instance is null && this.OptionsType is not null)
            {
                this.Parser.AddErrorMessage($"Could not create options of Type '{this.OptionsType}'.");
                this.FatalError = true;
                return false;
            }

            var errorFlag = false;
            var nextRequiredOption = 0;
            var options = this.Options;
            for (var n = startIndex; n < args.Length; n++)
            {
                var argument = args[n];
                if (argument.IsOptionName())
                {// -option
                    var name = argument.TrimStart(SimpleParser.OptionPrefix);
                    if (!this.longNameLookup.TryGetValue(name, out var option) &&
                        !this.shortNameLookup.TryGetValue(name, out option))
                    {// Option not found
                        (this.remainingIndexes ??= new()).Add(n);
                        if (!acceptUnknownOptionName && this.Parser.ParserOptions.RejectUnknownOptionNames)
                        {
                            this.AddUnknownOptionError(name);
                            errorFlag = true;
                        }
                    }
                    else if (n + 1 >= args.Length || args[n + 1].IsOptionName() || IsCommandSeparator(args[n + 1]))
                    {// The value for the option is required.
                        this.Parser.AddErrorMessage($"No corresponding value found for option '{option.LongName}'");
                        errorFlag = true;
                    }
                    else
                    {// Option found
                        n++;
                        if (option.ParseCore(args[n], args.GetSource(n), instance, acceptUnknownOptionName, args.IsRaw))
                        {
                            option.IsValueSet = true;
                        }
                        else
                        {// Parse error
                            this.AddConversionError(option, args[n], argument);
                            errorFlag = true;
                        }
                    }
                }
                else if (IsCommandSeparator(argument))
                {// '|' CommandSeparator
                    break;
                }
                else if (this.hasRequiredOption &&
                    this.Parser.ParserOptions.AllowPositionalRequiredOptions &&
                    FindUnsetRequiredOption(options, ref nextRequiredOption) is { } option)
                {
                    if (option.ParseCore(argument, args.GetSource(n), instance, acceptUnknownOptionName, args.IsRaw))
                    {
                        option.IsValueSet = true;
                    }
                    else
                    {// Parse error
                        this.AddConversionError(option, argument, default);
                        errorFlag = true;
                    }
                }
                else
                {
                    (this.remainingIndexes ??= new()).Add(n);
                }
            }

            if (this.hasEnvironmentOption)
            {
                errorFlag |= !this.ReadFromEnvironment(options, acceptUnknownOptionName);
            }

            if (this.hasRequiredOption)
            {
                foreach (var x in options)
                {
                    if (x.IsRequired && !x.IsValueSet)
                    {// Value required.
                        this.Parser.AddErrorMessage($"Value is required for option '{x.LongName}' <{this.OptionsType!.Name}>");
                        this.FatalError = true;
                    }
                }
            }

            if (this.hasNestedOption)
            {
                this.InitializeNestedOptions(instance!, true);
            }

            if (errorFlag || this.FatalError)
            {
                return false;
            }

            this.RemainingArguments = this.CreateRemainingArguments(args);
            return true;

            static bool IsCommandSeparator(ReadOnlySpan<char> argument)
                => argument.Length == 1 && argument[0] == SimpleParser.CommandSeparator;

            static Option? FindUnsetRequiredOption(List<Option> options, ref int index)
            {
                for (; index < options.Count; index++)
                {
                    var x = options[index];
                    if (x.IsRequired && !x.IsValueSet)
                    {
                        return x;
                    }
                }

                return null;
            }
        }

        /// <summary>
        /// Creates a nested instance from the argument, using Tinyhand first if the type is registered.
        /// </summary>
        /// <param name="argument">The nested command line, usually enclosed in braces.</param>
        /// <param name="acceptUnknownOptionName"><see langword="true"/> to ignore an unknown option name.</param>
        /// <returns>The nested instance, or <see langword="null"/> if the argument is invalid (the previous instance is retained).</returns>
        internal object? ParseNested(ReadOnlySpan<char> argument, bool acceptUnknownOptionName)
        {
            // Each occurrence supplies a fresh nested value; never reuse a previous parse result.
            var previous = this.instance;
            this.instance = null;
            if (TinyhandOptions.TryParse(this.OptionsType!, argument) is { } value)
            {
                this.SetInstance(value);
                return value;
            }

            if (argument.Length >= 2 && argument[0] == SimpleParser.OpenBrace && argument[^1] == SimpleParser.CloseBrace)
            {
                argument = argument.Slice(1, argument.Length - 2);
            }

            if (this.ParseCore(argument, acceptUnknownOptionName))
            {
                return this.instance;
            }

            // Discard the partial value so that the nested instance stays in sync with the member.
            this.SetInstance(previous);
            return null;
        }

        /// <summary>
        /// Gets the type of the options class, or <see langword="null"/> if the command has no options.
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
        public Type? OptionsType { get; }

        /// <summary>
        /// Gets the Tinyhand type identifier used for serialization and reconstruction.
        /// </summary>
        public uint OptionsTypeIdentifier => this.OptionsType is null ? 0 : TinyhandOptions.GetTypeIdentifier(this.OptionsType);

        /// <summary>
        /// Gets options in base-to-derived reflection order, with overrides replacing their base member.
        /// </summary>
        public List<Option> Options { get; }

        /// <summary>
        /// Gets the options keyed by their long name (case insensitive).
        /// </summary>
        public Dictionary<string, Option> LongNameToOption { get; }

        /// <summary>
        /// Gets the options keyed by their short name (case insensitive).
        /// </summary>
        public Dictionary<string, Option> ShortNameToOption { get; }

        /// <summary>
        /// Gets the parsed instance, creating it on first access, or null if no options type or instance is available.
        /// </summary>
        public object? Instance => this.instance ??= this.CreateInstance();

        /// <summary>
        /// Gets a separate cached instance for help defaults, or null if no options type or instance is available.
        /// </summary>
        public object? DefaultInstance => this.defaultInstance ??= this.CreateInstance();

        /// <summary>
        /// Gets the unconsumed arguments, or <see langword="null"/> before parsing or after the latest parse fails.
        /// </summary>
        public string[]? RemainingArguments { get; private set; }

        /// <summary>
        /// Gets the parser which collects error messages.
        /// </summary>
        internal ISimpleParser Parser { get; }

        /// <summary>
        /// Gets a value indicating whether a required value is missing or the options instance could not be created.
        /// </summary>
        internal bool FatalError { get; private set; }

        /// <summary>
        /// Appends the description of each option to a help message.
        /// </summary>
        /// <param name="sb">The destination.</param>
        /// <param name="addName"><see langword="true"/> to prepend the name of the options type.</param>
        internal void AppendOption(StringBuilder sb, bool addName)
        {
            if (addName)
            {
                sb.AppendLine($"{{{this.OptionsType!.Name}}}");
            }

            var options = this.Options;
            if (options.Count == 0)
            {
                sb.AppendLine();
                return;
            }

            var maxWidth = 0;
            foreach (var x in options)
            {
                if (x.OptionText.Length > maxWidth)
                {
                    maxWidth = x.OptionText.Length;
                }
            }

            foreach (var x in options)
            {
                var padding = maxWidth - x.OptionText.Length;
                sb.Append(SimpleParser.IndentString);
                sb.Append(x.OptionText);
                sb.Append(' ', padding);

                sb.Append(SimpleParser.IndentString2);
                sb.Append(x.Description);

                if (x.IsRequired)
                {
                    if (x.DefaultValueText is not null)
                    {
                        sb.Append($" (Required: {x.DefaultValueText})");
                    }
                    else
                    {
                        sb.Append(" (Required)");
                    }
                }
                else if (x.DefaultValueText is not null)
                {
                    if (x.DeclaredType == typeof(string))
                    {
                        sb.Append($" (Default: \"{x.DefaultValueText}\")");
                    }
                    else
                    {
                        sb.Append($" (Default: {x.DefaultValueText})");
                    }
                }
                else
                {
                    var value = x.GetValue(this.DefaultInstance);
                    if (value == null)
                    {
                        sb.Append(" (Optional)");
                    }
                    else if (x.NestedOptionSet is null)
                    {
                        if (value is string)
                        {
                            sb.Append($" (Default: \"{value}\")");
                        }
                        else
                        {// Values are parsed with the invariant culture, so display them the same way.
                            sb.Append(CultureInfo.InvariantCulture, $" (Default: {value})");
                        }
                    }
                }

                sb.AppendLine();

                if (x.NestedOptionSet != null)
                {
                    this.Parser.AddOptionSetUsage(x.NestedOptionSet);
                }
            }

            sb.AppendLine();
        }

        /// <summary>
        /// Discards the previous options instance. A fresh instance is created by the next parse or access.
        /// </summary>
        internal void ResetInstance() => this.instance = null;

        /// <summary>
        /// Clears the results of the previous parse, including the nested instances. <see cref="Instance"/> is retained.
        /// </summary>
        internal void ResetState()
        {
            this.FatalError = false;
            this.RemainingArguments = null;
            foreach (var x in this.Options)
            {
                x.IsValueSet = false;
                if (x.NestedOptionSet is { } nested)
                {
                    nested.instance = null;
                    nested.ResetState();
                }
            }
        }

        /// <summary>
        /// Creates an options instance, falling back to Tinyhand reconstruction if construction fails or is unavailable.
        /// </summary>
        /// <returns>A new instance, or <see langword="null"/> if the instance could not be created.</returns>
        private object? CreateInstance()
            => this.metadata is null ? null : this.metadata.CreateInstance() ?? TinyhandOptions.TryReconstruct(this.OptionsType!);

        /// <summary>
        /// Replaces the instance with one which was not created by the option parser, and synchronizes the nested option sets.
        /// </summary>
        /// <param name="instance">The instance, or <see langword="null"/> if there is none.</param>
        private void SetInstance(object? instance)
        {
            this.ResetState();
            this.instance = instance;
            if (this.hasNestedOption && instance is not null)
            {
                this.InitializeNestedOptions(instance, false);
            }
        }

        /// <summary>
        /// Retains the instances of the nested options which are not specified, including the options nested in them.
        /// </summary>
        /// <param name="instance">The options instance which holds the nested instances.</param>
        /// <param name="createMissing"><see langword="true"/> to create an instance if the member is null.</param>
        /// <returns><see langword="true"/> if a member of the instance is updated.</returns>
        private bool InitializeNestedOptions(object instance, bool createMissing)
        {
            var updated = false;
            foreach (var x in this.Options)
            {
                if (x.IsValueSet || x.NestedOptionSet is not { } nested)
                {
                    continue;
                }

                nested.instance = x.GetValue(instance);
                var setValue = false;
                if (nested.instance is null)
                {
                    if (!createMissing || nested.Instance is null)
                    {
                        continue;
                    }

                    setValue = true;
                }

                var value = nested.instance!;
                x.IsValueSet = true;
                if (nested.hasNestedOption && nested.InitializeNestedOptions(value, createMissing))
                {// A structure is a boxed copy, so it must be written back.
                    setValue |= value is ValueType;
                }

                if (setValue)
                {
                    x.SetValue(instance, value);
                    updated = true;
                }
            }

            return updated;
        }

        private string[] CreateRemainingArguments(in ArgumentList args)
        {
            if (this.remainingIndexes is not { Count: > 0 })
            {
                return [];
            }

            var indexes = this.remainingIndexes;
            var remaining = new string[indexes.Count];
            for (var i = 0; i < remaining.Length; i++)
            {
                var argument = args[indexes[i]];
                string? normalized = null;
                if (args.IsRaw && !argument.StartsWith(SimpleParser.OpenBrace))
                {// A brace-enclosed value contains a nested command line, whose escapes belong to its own parser.
                    argument = SimpleParserHelper.ProcessArgument(argument, this.Parser.ParserOptions, ArgumentProcessing.ReplaceNewlinesWithSpace, out normalized);
                }

                remaining[i] = SimpleParserHelper.GetString(argument, args.GetSource(indexes[i]), normalized);
            }

            return remaining;
        }

        // Error messages are created in separate methods to keep the parsing loop small.
        private void AddUnknownOptionError(ReadOnlySpan<char> name)
            => this.Parser.AddErrorMessage(this.OptionsType is null
                ? $"Option '{name}' is invalid"
                : $"Option '{name}' is not found in Type: {this.OptionsType}");

        private void AddConversionError(Option option, ReadOnlySpan<char> value, ReadOnlySpan<char> optionName)
            => this.Parser.AddErrorMessage(optionName.IsEmpty
                ? $"Could not convert '{value}' to Type '{option.TypeName}' ({option.LongName})"
                : $"Could not convert '{value}' to Type '{option.TypeName}' ({optionName} {value})");

        private bool ReadFromEnvironment(List<Option> options, bool acceptUnknownOptionName)
        {
            var success = true;
            foreach (var x in options)
            {
                if (x.IsValueSet || !x.ReadFromEnvironment)
                {
                    continue;
                }

                var env = x.ShortName is null ? null : Environment.GetEnvironmentVariable(x.ShortName);
                env ??= Environment.GetEnvironmentVariable(x.LongName);
                if (env is null)
                {
                    continue;
                }

                if (x.Parse(env, this.Instance, acceptUnknownOptionName))
                {
                    x.IsValueSet = true;
                }
                else
                {
                    this.Parser.AddErrorMessage($"Could not convert the environment value for option '{x.LongName}' to Type '{x.TypeName}'.");
                    success = false;
                }
            }

            return success;
        }

#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
#pragma warning disable SA1401
        internal object? instance;
#pragma warning restore SA1401
#pragma warning restore SA1307 // Accessible fields should begin with upper-case letter

        private readonly OptionSet? parent;
        private readonly OptionsMetadata? metadata;
        private readonly Dictionary<string, Option>.AlternateLookup<ReadOnlySpan<char>> longNameLookup;
        private readonly Dictionary<string, Option>.AlternateLookup<ReadOnlySpan<char>> shortNameLookup;
        private readonly bool hasRequiredOption;
        private readonly bool hasEnvironmentOption;
        private readonly bool hasNestedOption;
        private List<int>? remainingIndexes; // The arguments which are not consumed as an option.
        private object? defaultInstance;
    }

    /// <summary>
    /// Describes an option's target member, value conversion, and help metadata.
    /// </summary>
    public class Option
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Option"/> class.
        /// </summary>
        /// <param name="optionSet">The option set which contains this option.</param>
        /// <param name="member">The field or property annotated with <see cref="SimpleOptionAttribute"/>.</param>
        /// <param name="attribute">The <see cref="SimpleOptionAttribute"/> of the member.</param>
        /// <exception cref="InvalidOperationException">The member is not a settable field or property.</exception>
        internal Option(OptionSet optionSet, OptionMember member, SimpleOptionAttribute attribute)
        {
            if (member.IsIndexer)
            {
                throw new InvalidOperationException($"{optionSet.OptionsType!.Name}.{member.Name} is an indexer and cannot be an option.");
            }
            else if (!member.CanWrite)
            {
                throw new InvalidOperationException($"{optionSet.OptionsType!.Name}.{member.Name} is a getter-only property and inaccessible.");
            }

            this.member = member;
            this.parserOptions = optionSet.Parser.ParserOptions;
            if (member.IsNested)
            {// Option class
                this.NestedOptionSet = new OptionSet(optionSet.Parser, member.DeclaredType, optionSet);
            }

            this.LongName = attribute.LongName.Trim();
            this.ShortName = string.IsNullOrWhiteSpace(attribute.ShortName) ? null : attribute.ShortName.Trim();
            this.Description = attribute.Description;
            this.IsRequired = attribute.IsRequired;
            this.ReadFromEnvironment = attribute.ReadFromEnvironment;
            this.DefaultValueText = attribute.DefaultValueText;
            this.ArgumentProcessing = attribute.ArgumentProcessing;
        }

        /// <summary>
        /// Normalizes a raw argument, converts it, and assigns it to the specified options instance.
        /// </summary>
        /// <param name="argument">The raw value, including any enclosing quotes or delimiter.</param>
        /// <param name="instance">The instance of the options class to set the value on.</param>
        /// <param name="acceptUnknownOptionName">
        /// <see langword="true"/> to ignore an unknown option name while parsing a nested options class.
        /// </param>
        /// <returns><see langword="true"/> if the value is assigned; false if the instance is null or conversion fails.</returns>
        /// <remarks>This low-level call does not update <see cref="IsValueSet"/>. Member-access exceptions propagate to the caller.</remarks>
        public bool Parse(string argument, object? instance, bool acceptUnknownOptionName)
            => this.ParseCore(argument, argument, instance, acceptUnknownOptionName, true);

        internal bool ParseCore(ReadOnlySpan<char> argument, string? source, object? instance, bool acceptUnknownOptionName, bool isRaw)
        {
            if (instance is null)
            {
                return false;
            }

            string? normalized = null;
            if (isRaw && (this.NestedOptionSet is null || !argument.StartsWith(SimpleParser.OpenBrace)))
            {
                argument = SimpleParserHelper.ProcessArgument(argument, this.parserOptions, this.ArgumentProcessing, out normalized);
            }

            object? value;
            if (this.NestedOptionSet is not null)
            {// Option class
                value = this.NestedOptionSet.ParseNested(argument, acceptUnknownOptionName);
            }
            else if (this.member.Converter is not null)
            {// Primitive types and enum
                value = this.member.Converter(argument);
            }
            else
            {// String
                value = SimpleParserHelper.GetString(argument, source, normalized);
            }

            if (value is null)
            {
                return false;
            }

            this.SetValue(instance, value);
            return true;
        }

        /// <summary>
        /// Assigns the value through a public or non-public setter, or directly to the target field.
        /// </summary>
        /// <param name="instance">The instance of the options class.</param>
        /// <param name="value">The value to set.</param>
        internal void SetValue(object instance, object value) => this.member.SetValue(instance, value);

        /// <summary>
        /// Gets the property this option maps to, or <see langword="null"/> if it maps to a field.
        /// </summary>
        public PropertyInfo? PropertyInfo => this.member.Property;

        /// <summary>
        /// Gets the field this option maps to (the backing field when <see cref="PropertyInfo"/> is an auto-property),
        /// or <see langword="null"/> if there is none.
        /// </summary>
        public FieldInfo? FieldInfo => this.member.Field;

        /// <summary>
        /// Gets the long option name.
        /// </summary>
        public string LongName { get; }

        /// <summary>
        /// Gets the short option name, or <see langword="null"/> if there is none.
        /// </summary>
        public string? ShortName { get; }

        /// <summary>
        /// Gets or sets the description shown in a help message.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets help-only default text; this does not change the parsed value.
        /// </summary>
        /// <remarks>Null uses the member's default value for optional options. Required options display this text as a hint.</remarks>
        public string? DefaultValueText { get; set; }

        /// <summary>
        /// Gets the name and type of this option as shown in a help message (for example, <c>-count, -c &lt;Int32&gt;</c>).
        /// </summary>
        public string OptionText => this.optionText ??= this.CreateOptionText();

        /// <summary>
        /// Gets a value indicating whether a value is required for this option.
        /// </summary>
        public bool IsRequired { get; }

        /// <summary>
        /// Gets a value indicating whether the value is read from the environment variable
        /// named after <see cref="ShortName"/> or <see cref="LongName"/> when no input value was successfully parsed.
        /// </summary>
        /// <remarks>The short name takes precedence. An invalid input value still causes command parsing to fail.</remarks>
        public bool ReadFromEnvironment { get; }

        /// <summary>
        /// Gets how raw argument values are normalized; pre-split array values are kept verbatim.
        /// </summary>
        public ArgumentProcessing ArgumentProcessing { get; }

        /// <summary>
        /// Gets a value indicating whether parsing supplied a value or retained a nested options instance.
        /// </summary>
        public bool IsValueSet { get; internal set; }

        /// <summary>
        /// Gets the declared type of the field or property (<see cref="Nullable{T}"/> included).
        /// </summary>
        public Type DeclaredType => this.member.DeclaredType;

        /// <summary>
        /// Gets the nested option set for a nonscalar option; otherwise, <see langword="null"/>.
        /// </summary>
        public OptionSet? NestedOptionSet { get; }

        /// <summary>
        /// Gets the type name shown in help and error messages.
        /// </summary>
        internal string TypeName => this.member.TypeName;

        /// <summary>
        /// Gets the current value of the member.
        /// </summary>
        /// <param name="instance">The instance of the options class.</param>
        /// <returns>The value, or <see langword="null"/> if it cannot be read.</returns>
        internal object? GetValue(object? instance) => instance is null ? null : this.member.GetValue(instance);

        private string CreateOptionText()
        {
            var names = this.ShortName is null ? $"-{this.LongName}" : $"-{this.LongName}, -{this.ShortName}";
            return this.NestedOptionSet is null ? $"{names} <{this.TypeName}>" : $"{names} {{{this.TypeName}}}";
        }

        private readonly OptionMember member;
        private readonly SimpleParserOptions parserOptions;
        private string? optionText;
    }

    /// <summary>
    /// Holds the option set of the static <c>TryParseOptions</c> methods while it is not in use.
    /// </summary>
    /// <typeparam name="TOptions">The type of the options class.</typeparam>
    private static class OptionSetCache<TOptions>
    {
#pragma warning disable SA1401 // Fields should be private
        internal static OptionSet? OptionSet;
#pragma warning restore SA1401 // Fields should be private
    }

    private sealed class HollowParser : ISimpleParser
    {
        public HollowParser(SimpleParserOptions parserOptions, Func<Type, PreservedType> resolveType)
        {
            this.ParserOptions = parserOptions;
            this.resolveType = resolveType;
        }

        public SimpleParserOptions ParserOptions { get; }

        public PreservedType ResolveType(Type type) => this.resolveType(type);

        public void AddErrorMessage(string message)
        {
        }

        public void AddOptionSetUsage(OptionSet optionSet)
        {
        }

        private readonly Func<Type, PreservedType> resolveType;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleParser"/> class using runtime command discovery.
    /// </summary>
    /// <param name="commandTypes">The command types. Each must have a <see cref="SimpleCommandAttribute"/>.</param>
    /// <param name="parserOptions">The parser options. Use <see langword="null"/> for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <exception cref="InvalidOperationException">A command type is not valid, or a command name or alias is duplicated.</exception>
    /// <remarks>
    /// The first command marked as default or with an empty name is selected; otherwise, the first registered command is used.
    /// <see cref="SimpleParserOptions.RequireCommandName"/> disables the default. Use <see cref="SimpleParserBuilder"/> for trimming or NativeAOT.
    /// </remarks>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public SimpleParser(IEnumerable<Type> commandTypes, SimpleParserOptions? parserOptions = null)
        : this(SimpleCommandRegistration.FromReflection(commandTypes), parserOptions, PreservedType.FromReflection)
    {
    }

    internal SimpleParser(IEnumerable<SimpleCommandRegistration> registrations, SimpleParserOptions? parserOptions, Func<Type, PreservedType> resolveType)
    {
        this.resolveType = resolveType;
        this.ParserOptions = parserOptions ?? SimpleParserOptions.Standard;
        if (this.ParserOptions.ServiceProvider is { } serviceProvider)
        {
            this.SetConsoleService(serviceProvider);
        }

        Command? firstOrDefault = null;
        this.NameToCommand = new(StringComparer.OrdinalIgnoreCase);
        this.AliasToCommand = new(StringComparer.OrdinalIgnoreCase);
        this.ErrorMessage = new();
        this.OptionSetUsage = new();
        this.nameLookup = this.NameToCommand.GetAlternateLookup<ReadOnlySpan<char>>();
        this.aliasLookup = this.AliasToCommand.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var registration in registrations)
        {
            var attribute = registration.Attribute;
            if (this.NameToCommand.TryGetValue(attribute.CommandName, out var command))
            {
                if (registration.CommandType != command.CommandType)
                {
                    ThrowDuplicateName("Command name", attribute.CommandName, registration.CommandType);
                }

                continue;
            }

            command = new(this, registration, attribute);
            this.NameToCommand.Add(command.CommandName, command);

            // Regards the first command as the default command.
            if (firstOrDefault is null || (!firstOrDefault.IsDefault && command.IsDefault))
            {
                firstOrDefault = command;
            }

            if (command.Alias.Length > 0 && !this.AliasToCommand.TryAdd(command.Alias, command))
            {
                ThrowDuplicateName("Alias", command.Alias, registration.CommandType);
            }
        }

        // Auto-alias
        if (this.ParserOptions.GenerateAliases)
        {
            foreach (var x in this.NameToCommand.Values)
            {
                if (x.Alias.Length == 0)
                {
                    var alias = SimpleParserHelper.CreateAliasFromCommandName(x.CommandName);
                    if (alias.Length > 0 && !this.NameToCommand.ContainsKey(alias) && this.AliasToCommand.TryAdd(alias, x))
                    {
                        x.Alias = alias;
                    }
                }
            }
        }

        if (this.ParserOptions.RequireCommandName)
        {// No default command
            firstOrDefault = null;
        }

        this.DefaultCommandName = firstOrDefault?.CommandName;
        foreach (var command in this.NameToCommand.Values)
        {
            command.IsDefault = command == firstOrDefault;
        }
    }

    /// <summary>
    /// Parses the arguments and executes the specified command asynchronously.<br/>
    /// A help or version message is displayed instead when it is requested or the arguments are invalid.
    /// </summary>
    /// <param name="commandTypes">The command types. Each must have a <see cref="SimpleCommandAttribute"/>.</param>
    /// <param name="commandLine">The command line specifying the command and its options.</param>
    /// <param name="parserOptions">The parser options. Use <see langword="null"/> for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the command execution.</param>
    /// <returns>A task that represents the command execution.</returns>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static Task ParseAndExecute(IEnumerable<Type> commandTypes, string commandLine, SimpleParserOptions? parserOptions = null, CancellationToken cancellationToken = default)
    {
        var p = new SimpleParser(commandTypes, parserOptions);
        p.Parse(commandLine);
        return p.Execute(cancellationToken);
    }

    /// <summary>
    /// Parses the arguments and executes the specified command asynchronously.<br/>
    /// Each array element is one argument; spaces, empty values and literal quotes are preserved.
    /// </summary>
    /// <param name="commandTypes">The command types. Each must have a <see cref="SimpleCommandAttribute"/>.</param>
    /// <param name="args">The arguments specifying the command and its options.</param>
    /// <param name="parserOptions">The parser options. Use <see langword="null"/> for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the command execution.</param>
    /// <returns>A task that represents the command execution.</returns>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static Task ParseAndExecute(IEnumerable<Type> commandTypes, string[] args, SimpleParserOptions? parserOptions = null, CancellationToken cancellationToken = default)
    {
        var p = new SimpleParser(commandTypes, parserOptions);
        p.Parse(args);
        return p.Execute(cancellationToken);
    }

    /// <summary>
    /// Parses the arguments and stores the result in <see cref="CurrentCommand"/>.<br/>
    /// Each array element is one argument; spaces, empty values and literal quotes are preserved.
    /// </summary>
    /// <param name="args">The arguments specifying the command and its options.</param>
    /// <returns><see langword="true"/> for a valid command, help, or version request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>Clears the previous result. A standalone <c>|</c> ends parsing; recognized options still require a value.</remarks>
    public bool Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        this.originalCommandLine = null;
        this.originalArguments = args;
        return this.ParseCore(new(args, false));
    }

    /// <summary>
    /// Parses the arguments and stores the result in <see cref="CurrentCommand"/>.<br/>
    /// When help or version is requested, <see cref="HelpCommandName"/> or <see cref="IsVersionRequested"/> is set instead.
    /// </summary>
    /// <param name="commandLine">The command line specifying the command and its options.</param>
    /// <returns><see langword="true"/> for a valid command, help, or version request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>Clears the previous result. Conversion errors request help; user constructors or property accessors may throw.</remarks>
    public bool Parse(string commandLine)
    {
        this.originalCommandLine = commandLine ?? string.Empty;
        this.originalArguments = [];
        var ranges = new SimpleParserHelper.RangeList(stackalloc int[SimpleParserHelper.RangeList.InitialLength]);
        try
        {
            SimpleParserHelper.SplitFirstCommand(commandLine, this.ParserOptions, ref ranges);
            return this.ParseCore(new(commandLine, ranges.AsSpan()));
        }
        finally
        {
            ranges.Dispose();
        }
    }

    /// <summary>
    /// Executes the latest parsed command or writes the requested help, error, or version output.
    /// </summary>
    /// <param name="cancellationToken">The token forwarded to the command; the command is responsible for observing it.</param>
    /// <returns>A task that represents the command execution.</returns>
    /// <remarks>Does nothing before the first parse. The stored result is not consumed, so repeated calls execute it again.</remarks>
    public Task Execute(CancellationToken cancellationToken = default)
    {
        if (this.HelpCommandName != null)
        {
            this.ShowHelp(this.HelpCommandName);
        }
        else if (this.IsVersionRequested)
        {
            this.ShowVersion();
        }
        else if (this.CurrentCommand != null)
        {
            return this.CurrentCommand.Execute(cancellationToken);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Parses a command line, then executes the command or writes help, errors, or version output.
    /// </summary>
    /// <param name="commandLine">The command line specifying the command and its options.</param>
    /// <param name="cancellationToken">A token used to cancel the command execution.</param>
    /// <returns>A task that represents the command execution.</returns>
    public Task ParseAndExecute(string commandLine, CancellationToken cancellationToken = default)
    {
        this.Parse(commandLine);
        return this.Execute(cancellationToken);
    }

    /// <summary>
    /// Parses the arguments and executes the specified command asynchronously.<br/>
    /// Each array element is one argument; spaces, empty values and literal quotes are preserved.
    /// </summary>
    /// <param name="args">The arguments specifying the command and its options.</param>
    /// <param name="cancellationToken">A token used to cancel the command execution.</param>
    /// <returns>A task that represents the command execution.</returns>
    public Task ParseAndExecute(string[] args, CancellationToken cancellationToken = default)
    {
        this.Parse(args);
        return this.Execute(cancellationToken);
    }

    /// <summary>
    /// Looks up a registered command by its full name; aliases are not searched.
    /// </summary>
    /// <param name="commandName">The name of the command to retrieve (case insensitive).</param>
    /// <param name="command">When this method returns, contains the command associated with the specified name, if it is found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the command is found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetCommand(string commandName, [MaybeNullWhen(false)] out Command command)
        => this.NameToCommand.TryGetValue(commandName, out command);

    /// <summary>
    /// Looks up an option by the full command name and long option name.
    /// </summary>
    /// <param name="commandName">The name of the command to search for (case insensitive).</param>
    /// <param name="longOptionName">The long name of the option to search for within the command (case insensitive).</param>
    /// <param name="option">
    /// When this method returns, contains the <see cref="Option"/> associated with the specified option name,
    /// if the option is found; otherwise, <see langword="null"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the option is found; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetOption(string commandName, string longOptionName, [MaybeNullWhen(false)] out Option option)
    {
        if (this.NameToCommand.TryGetValue(commandName, out var command))
        {
            return command.OptionSet.LongNameToOption.TryGetValue(longOptionName, out option);
        }

        option = default;
        return false;
    }

    /// <summary>
    /// Writes a help message, preceded by the error messages of the last parse if there are any.
    /// </summary>
    /// <param name="commandName">
    /// The name of the command to describe. Use <see cref="string.Empty"/> to target all commands,
    /// or <see langword="null"/> to use <see cref="HelpCommandName"/>. An unknown name also targets all commands.
    /// </param>
    /// <remarks>When output is suppressed, returns without formatting help or creating command and default-options instances.</remarks>
    public void ShowHelp(string? commandName = null)
    {
        if (this.ParserOptions.SuppressConsoleOutput)
        {
            return;
        }

        commandName ??= this.HelpCommandName;
        Command? c = null;
        if (!string.IsNullOrEmpty(commandName))
        {// An empty name targets all commands, even if a command is registered with an empty name.
            this.NameToCommand.TryGetValue(commandName, out c);
        }

        var sb = new StringBuilder();
        this.OptionSetUsage.Clear();
        if (this.ErrorMessage.Count > 0)
        {
            sb.Append("Error: ");
            sb.AppendLine(this.OriginalCommandLine);
            foreach (var x in this.ErrorMessage)
            {
                sb.Append(IndentString);
                sb.AppendLine(x);
            }

            sb.AppendLine();
        }

        if (this.ParserOptions.DisplayUsage)
        {
            AppendUsage(sb, c?.CommandName);
        }

        if (c == null)
        {
            if (this.ParserOptions.DisplayCommandListAsHelp)
            {
                this.AppendList(sb);
                this.WriteLine(sb.ToString());
                return;
            }

            this.AppendCommandList(sb);
            foreach (var x in this.NameToCommand.Values)
            {
                x.AppendCommand(sb);
            }
        }
        else
        {
            // A property may be modified during command instantiation (inside the constructor), so verify that the instance is created beforehand.
            _ = c.CommandInstance;
            c.AppendCommand(sb);
        }

        // AppendOption() may add a nested option class to the list, so the count is evaluated on each iteration.
        for (var i = 0; i < this.OptionSetUsage.Count; i++)
        {
            this.OptionSetUsage[i].AppendOption(sb, true);
        }

        this.WriteLine(sb.ToString());
    }

    /// <summary>
    /// Writes the version of the entry assembly.
    /// </summary>
    /// <param name="prefix">An optional prefix displayed before the version string.</param>
    public void ShowVersion(string? prefix = default)
    {
        if (this.ParserOptions.SuppressConsoleOutput)
        {
            return;
        }

        var st = VersionHelper.VersionString;
        this.WriteLine(string.IsNullOrEmpty(prefix) ? st : $"{prefix} {st}");
    }

    /// <summary>
    /// Writes the command names in columns sized to the console width.<br/>
    /// Alignment assumes single-width characters. Redirected output uses a width of 80 characters.
    /// </summary>
    /// <param name="maxColumnWidth">The maximum column width. Longer names are truncated; zero writes a blank line.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxColumnWidth"/> is negative.</exception>
    public void ShowCommandList(int maxColumnWidth = 19)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxColumnWidth);
        if (this.ParserOptions.SuppressConsoleOutput)
        {
            return;
        }

        var array = this.GetSortedCommandNames();
        if (array.Length == 0)
        {
            this.WriteLine();
            return;
        }

        int windowWidth;
        try
        {
            windowWidth = Console.IsOutputRedirected ? DefaultWindowWidth : Console.WindowWidth;
        }
        catch
        {// The console is redirected or unavailable.
            windowWidth = DefaultWindowWidth;
        }

        windowWidth = windowWidth <= 0 ? DefaultWindowWidth : Math.Min(windowWidth, MaxWindowWidth);
        var max = 0;
        foreach (var x in array)
        {
            if (x.Length > max)
            {
                max = x.Length;
            }
        }

        var columnWidth = Math.Min(Math.Min(max, maxColumnWidth), windowWidth);
        if (columnWidth == 0)
        {
            this.WriteLine();
            return;
        }

        Span<char> buffer = stackalloc char[windowWidth];
        var numberOfColumns = Math.Max(windowWidth / (columnWidth + 1), 1);
        var numberOfRows = array.Length / numberOfColumns;
        var r = array.Length % numberOfColumns;
        if (r == 0)
        {
            r = numberOfColumns;
        }
        else
        {
            numberOfRows++;
        }

        for (var row = 0; row < numberOfRows; row++)
        {
            var span = buffer;
            span.Fill(' ');
            var index = row;
            for (var column = 0; column < numberOfColumns; column++)
            {
                if (row >= (numberOfRows - 1) && (column >= r))
                {
                    break;
                }
                else
                {
                    if (array[index].Length > columnWidth)
                    {
                        array[index].AsSpan(0, columnWidth).CopyTo(span);
                    }
                    else
                    {
                        array[index].AsSpan().CopyTo(span);
                    }
                }

                if (column < r)
                {
                    index += numberOfRows;
                }
                else
                {
                    index += numberOfRows - 1;
                }

                if (span.Length <= columnWidth)
                {
                    break;
                }

                span = span.Slice(columnWidth + 1);
            }

            this.WriteLine(((ReadOnlySpan<char>)buffer).TrimEnd());
        }
    }

    /// <summary>
    /// Gets the options of this parser.
    /// </summary>
    public SimpleParserOptions ParserOptions { get; }

    /// <summary>
    /// Gets the latest raw command line, or array elements joined with spaces for diagnostics.
    /// </summary>
    /// <remarks>Array elements are joined on first access, then the array reference is released. Do not modify the array before that access.</remarks>
    public string OriginalCommandLine
    {
        get
        {
            if (this.originalCommandLine is null)
            {
                this.originalCommandLine = string.Join(' ', this.originalArguments);
                this.originalArguments = [];
            }

            return this.originalCommandLine;
        }
    }

    /// <summary>
    /// Gets the name of the command executed when the command name is not specified,
    /// or <see langword="null"/> if no commands are registered or <see cref="SimpleParserOptions.RequireCommandName"/> is enabled.
    /// </summary>
    public string? DefaultCommandName { get; }

    /// <summary>
    /// Gets the command from the latest parse, or null before parsing, after an error, or for help and version requests.
    /// </summary>
    public Command? CurrentCommand { get; private set; }

    /// <summary>
    /// Gets the name of the command for which a help message will be displayed
    /// (<see cref="string.Empty"/> targets all commands, <see langword="null"/> means no help was requested).
    /// </summary>
    public string? HelpCommandName { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the version command is specified.
    /// </summary>
    public bool IsVersionRequested { get; private set; }

    /// <summary>
    /// Gets the registered commands keyed by their command name (case insensitive).
    /// </summary>
    public Dictionary<string, Command> NameToCommand { get; private set; }

    /// <summary>
    /// Gets the registered commands keyed by their alias (case insensitive).
    /// </summary>
    public Dictionary<string, Command> AliasToCommand { get; private set; }

    /// <summary>
    /// Adds an error message to be displayed by <see cref="ShowHelp(string?)"/>.
    /// </summary>
    /// <param name="message">The error message.</param>
    public void AddErrorMessage(string message) => this.ErrorMessage.Add(message);

    /// <summary>
    /// Gets a value indicating whether an unregistered option name results in an error (see <see cref="SimpleParserOptions.RejectUnknownOptionNames"/>).
    /// </summary>
    public bool RejectUnknownOptionNames => this.ParserOptions.RejectUnknownOptionNames;

    /// <summary>
    /// Registers a nested option set so that its options are described once at the end of a help message.<br/>
    /// The option set is ignored if another one of the same options type is already registered.
    /// </summary>
    /// <param name="optionSet">The nested option set.</param>
    public void AddOptionSetUsage(OptionSet optionSet)
    {
        foreach (var x in this.OptionSetUsage)
        {
            if (x.OptionsType == optionSet.OptionsType)
            {
                return;
            }
        }

        this.OptionSetUsage.Add(optionSet);
    }

    PreservedType ISimpleParser.ResolveType(Type type) => this.resolveType(type);

    private readonly Func<Type, PreservedType> resolveType;
    private readonly Dictionary<string, Command>.AlternateLookup<ReadOnlySpan<char>> nameLookup;
    private readonly Dictionary<string, Command>.AlternateLookup<ReadOnlySpan<char>> aliasLookup;
    private IConsoleService? consoleService;
    private string? originalCommandLine = string.Empty;
    private string[] originalArguments = [];

    private List<string> ErrorMessage { get; }

    private List<OptionSet> OptionSetUsage { get; }

    /// <summary>
    /// Parses an argument array or a command line into an options class, without registering any command.
    /// </summary>
    /// <typeparam name="TOptions">The type of the options class.</typeparam>
    /// <param name="args">The arguments, or <see langword="null"/> to parse <paramref name="commandLine"/>.</param>
    /// <param name="commandLine">The command line, which is used if <paramref name="args"/> is <see langword="null"/>.</param>
    /// <param name="options">When this method returns, contains the parsed options.</param>
    /// <param name="instanceToUpdate">The instance to set the values on, or the default value to create a new instance.</param>
    /// <param name="resolveType">Gets the preserved options type.</param>
    /// <param name="cache">The option set of a previous call. It is taken while parsing, so concurrent and nested calls are safe.</param>
    /// <returns><see langword="true"/> if an instance is available and required values are supplied; otherwise, <see langword="false"/>.</returns>
    internal static bool TryParseOptionsCore<TOptions>(string[]? args, string? commandLine, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate, Func<Type, PreservedType> resolveType, ref OptionSet? cache)
    {
        var optionSet = Interlocked.Exchange(ref cache, null);
        if (optionSet?.OptionsType != typeof(TOptions))
        {
            optionSet = new OptionSet(new HollowParser(SimpleParserOptions.Standard, resolveType), typeof(TOptions));
        }

        // The default value of a structure means that no instance is supplied, as null does for a class.
        if (instanceToUpdate is not null && (!typeof(TOptions).IsValueType || !EqualityComparer<TOptions>.Default.Equals(instanceToUpdate, default!)))
        {
            optionSet.instance = instanceToUpdate;
        }

        if (args is null)
        {
            optionSet.ParseCore(commandLine, true);
        }
        else
        {
            optionSet.ParseCore(new(args, false), 0, true);
        }

        var success = !optionSet.FatalError;
        options = success ? (TOptions)optionSet.Instance! : default;

        // Release the instances before the option set is reused.
        optionSet.ResetInstance();
        optionSet.ResetState();
        Volatile.Write(ref cache, optionSet);
        return success && options is not null;
    }

    /// <summary>
    /// Determines whether the argument matches the specified name, ignoring case and leading '-'.
    /// </summary>
    /// <param name="arg">The argument.</param>
    /// <param name="command">The name to compare with.</param>
    /// <returns><see langword="true"/> if they match.</returns>
    internal static bool OptionEquals(ReadOnlySpan<char> arg, ReadOnlySpan<char> command)
            => arg.TrimStart(SimpleParser.OptionPrefix).Equals(command, StringComparison.OrdinalIgnoreCase);

    [DoesNotReturn]
    private static void ThrowDuplicateName(string kind, string name, Type type)
        => throw new InvalidOperationException($"{kind} '{name}' ({type}) already exists.");

    private static void AppendUsage(StringBuilder sb, string? commandName)
    {
        commandName ??= "<Command>";
        sb.AppendLine($"Usage: {GetEntryName()} {commandName} -option value...");
        sb.AppendLine();

        static string GetEntryName()
        {
            var name = Assembly.GetEntryAssembly()?.GetName().Name;
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }

            return Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? string.Empty;
        }
    }

    // This is separate from the constructor, so that the dependent assemblies are not loaded if there is no service provider.
    private void SetConsoleService(IServiceProvider serviceProvider) => this.consoleService = serviceProvider.GetService<IConsoleService>();

    private bool ParseCore(in ArgumentList arguments)
    {
        this.HelpCommandName = null;
        this.IsVersionRequested = false;
        this.CurrentCommand = null;
        this.ErrorMessage.Clear();

        Command? command = null;
        var start = 0;
        if (arguments.Length >= 1 && !arguments[0].IsOptionName() && this.TryGetCommandOrAlias(arguments[0], out command))
        {// Command name or alias
            start = 1;
        }
        else if (this.TryProcessHelpAndVersion(arguments))
        {// "app.exe help", "app.exe version"
            return true;
        }
        else if (this.ParserOptions.ReadCommandFromEnvironment &&
            Environment.GetEnvironmentVariable(SimpleParser.CommandEnvironmentVariableName) is { } env)
        {// Not found. Try to load the command from environment variables.
            this.TryGetCommandOrAlias(env, out command);
        }

        var commandSpecified = command is not null;
        if (command is null)
        {
            if (this.DefaultCommandName is null)
            {
                this.AddErrorMessage("Specify the command name");
                this.HelpCommandName = string.Empty;
                return false;
            }
            else if (!this.NameToCommand.TryGetValue(this.DefaultCommandName, out command))
            {// The default command was removed from NameToCommand.
                this.AddErrorMessage($"Command '{this.DefaultCommandName}' is not found");
                this.HelpCommandName = string.Empty;
                return false;
            }
        }

        if (start > 0 && !command.IsCommandGroup &&
            arguments.Length > start && OptionEquals(arguments[start], HelpName))
        {
            if (arguments[start].IsOptionName() &&
                (command.OptionSet.LongNameToOption.ContainsKey(HelpName) || command.OptionSet.ShortNameToOption.ContainsKey(HelpName)))
            {// "app.exe command -help"
            }
            else
            {// "app.exe command help"
                this.HelpCommandName = command.CommandName;
                return true;
            }
        }

        command.OptionSet.ResetInstance();
        if (!command.OptionSet.ParseCore(arguments, start, command.IsCommandGroup))
        {
            this.HelpCommandName = commandSpecified ? command.CommandName : string.Empty;
            return false;
        }

        this.CurrentCommand = command;
        return true;
    }

    private bool TryGetCommandOrAlias(ReadOnlySpan<char> name, [MaybeNullWhen(false)] out Command command)
    {
        if (name.IsEmpty)
        {// An empty argument is a value. A command without a name is available only as the default command.
            command = null;
            return false;
        }

        return this.nameLookup.TryGetValue(name, out command) || this.aliasLookup.TryGetValue(name, out command);
    }

    private bool TryProcessHelpAndVersion(in ArgumentList arguments)
    {
        if (arguments.Length == 0)
        {
            return false;
        }

        if (OptionEquals(arguments[0], HelpName) ||
            (this.ParserOptions.GenerateAliases && OptionEquals(arguments[0], HelpAlias)))
        {// Help
            this.HelpCommandName = arguments.Length >= 2 && !arguments[1].IsOptionName() && this.nameLookup.TryGetValue(arguments[1], out var command)
                ? command.CommandName // help command
                : string.Empty;
            return true;
        }
        else if (OptionEquals(arguments[0], VersionName))
        {// Version
            this.IsVersionRequested = true;
            return true;
        }

        return false;
    }

    private void AppendList(StringBuilder sb) => sb.AppendJoin(' ', this.GetSortedCommandNames());

    private string[] GetSortedCommandNames()
    {
        var names = new string[this.NameToCommand.Count];
        this.NameToCommand.Keys.CopyTo(names, 0);
        Array.Sort(names, StringComparer.OrdinalIgnoreCase); // Independent of the current culture.
        return names;
    }

    private void AppendCommandList(StringBuilder sb)
    {
        sb.AppendLine("Commands:");
        foreach (var x in this.NameToCommand)
        {
            sb.Append(IndentString);
            sb.Append(x.Key);
            if (x.Value.IsDefault)
            {
                sb.AppendLine(" (default)");
            }
            else
            {
                sb.AppendLine();
            }
        }

        sb.AppendLine();
    }

    private void WriteLine(ReadOnlySpan<char> message)
    {
        if (this.consoleService is null)
        {
            Console.Out.WriteLine(message);
        }
        else
        {
            this.consoleService.WriteLine(message);
        }
    }

    private void WriteLine(string? message = default)
    {
        if (this.consoleService is null)
        {
            Console.Out.WriteLine(message);
        }
        else
        {
            this.consoleService.WriteLine(message);
        }
    }
}
