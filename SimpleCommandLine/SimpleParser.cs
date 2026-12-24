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
/// Parses arguments, runs the selected command, and writes help, errors, and the version.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Create a parser with <see cref="SimpleParserBuilder"/>. The constructor and the static methods of this class use runtime reflection, and are not suitable for trimming and NativeAOT.</description></item>
/// <item><description><see cref="ParseAndExecute(string[], CancellationToken)"/> does everything in one call. To set the exit code, call <see cref="Parse(string[])"/> and <see cref="Execute"/> separately, because the library does not set it.</description></item>
/// <item><description>A parser stores the result of the latest parse, and reuses command objects. Do not parse again until the command has finished, and use a separate parser for each concurrent operation.</description></item>
/// </list>
/// </remarks>
/// <example>
/// <code><![CDATA[
/// var parser = new SimpleParserBuilder()
///     .AddCommand<GreetCommand, GreetOptions>()
///     .Build();
///
/// if (!parser.Parse(args))
/// {
///     await parser.Execute(); // Writes the errors and help.
///     return 1;
/// }
///
/// await parser.Execute(); // Runs the command, or writes help or the version.
/// return Environment.ExitCode; // A command can set Environment.ExitCode.
/// ]]></code>
/// </example>
public class SimpleParser : ISimpleParser
{
    /// <summary>
    /// The name that requests help: <c>help</c>, <c>-help</c>, <c>help command</c>, or <c>command -help</c>.
    /// </summary>
    /// <remarks>After <c>help</c>, an alias or an unknown name shows the help for all commands, and is not an error.</remarks>
    public const string HelpName = "help";

    /// <summary>
    /// The short form of <see cref="HelpName"/>, as the first argument. It is available only if <see cref="SimpleParserOptions.GenerateAliases"/> is <see langword="true"/>.
    /// </summary>
    public const string HelpAlias = "h";

    /// <summary>
    /// The name that requests the version, as the first argument: <c>version</c> or <c>-version</c>.
    /// </summary>
    public const string VersionName = "version";

    /// <summary>
    /// The character that ends a command. The parser ignores the rest of the input; to run several commands, use <see cref="SimpleParserHelper.SplitCommandLines"/>.
    /// </summary>
    public const char CommandSeparator = '|';

    /// <summary>
    /// The character that separates arguments in a command-line string, in addition to whitespace.
    /// </summary>
    public const char ArgumentSeparator = ',';

    /// <summary>
    /// The <see cref="CommandSeparator"/> as a string.
    /// </summary>
    public const string CommandSeparatorString = "|";

    /// <summary>
    /// The name of the environment variable that can select the command (see <see cref="SimpleParserOptions.ReadCommandFromEnvironment"/>).
    /// </summary>
    public const string CommandEnvironmentVariableName = "Command";

    /// <summary>
    /// Gets the default value of <see cref="SimpleParserOptions.ArgumentDelimiter"/>, which is three double quotes.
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
    /// Parses an array of arguments into an options object, without a command, using runtime reflection.
    /// </summary>
    /// <typeparam name="TOptions">The options type. Neither this type nor its nested options types need to be registered.</typeparam>
    /// <param name="args">The options, without a command name. See <see cref="Parse(string[])"/> for the rules.</param>
    /// <param name="options">The options object, or the default value if the method returns <see langword="false"/>.</param>
    /// <param name="instanceToUpdate">
    /// An object to update, or null to create a new one. For a structure, its default value also creates a new one.
    /// Omitted options keep their values, but required options must be supplied again.
    /// </param>
    /// <returns><see langword="true"/> if all required options have values; <see langword="false"/> if a value is missing or the object cannot be created.</returns>
    /// <remarks>
    /// For trimming and NativeAOT, use <see cref="SimpleParserBuilder.TryParseOptions{TOptions}(string[], out TOptions, TOptions)"/>.<br/>
    /// Unknown option names, extra values, and invalid values are ignored, also in nested options. To report them or to show help, use a command and <see cref="Parse(string[])"/>.<br/>
    /// If the method returns <see langword="false"/>, <paramref name="instanceToUpdate"/> may be partly updated.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The options type is invalid.</exception>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static bool TryParseOptions<TOptions>(string[] args, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        return TryParseOptionsCore(args, null, out options, instanceToUpdate, PreservedType.FromReflection, ref OptionSetCache<TOptions>.OptionSet);
    }

    /// <summary>
    /// Parses a command-line string into an options object, without a command, using runtime reflection.
    /// </summary>
    /// <typeparam name="TOptions">The options type. Neither this type nor its nested options types need to be registered.</typeparam>
    /// <param name="commandLine">The options, without a command name. See <see cref="Parse(string)"/> for the rules.</param>
    /// <param name="options">The options object, or the default value if the method returns <see langword="false"/>.</param>
    /// <param name="instanceToUpdate">
    /// An object to update, or null to create a new one. For a structure, its default value also creates a new one.
    /// Omitted options keep their values, but required options must be supplied again.
    /// </param>
    /// <returns><see langword="true"/> if all required options have values; <see langword="false"/> if a value is missing or the object cannot be created.</returns>
    /// <remarks>
    /// For trimming and NativeAOT, use <see cref="SimpleParserBuilder.TryParseOptions{TOptions}(string, out TOptions, TOptions)"/>.<br/>
    /// Unknown option names, extra values, and invalid values are ignored, also in nested options. To report them or to show help, use a command and <see cref="Parse(string)"/>.<br/>
    /// If the method returns <see langword="false"/>, <paramref name="instanceToUpdate"/> may be partly updated.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The options type is invalid.</exception>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static bool TryParseOptions<TOptions>(string commandLine, [MaybeNullWhen(false)] out TOptions options, TOptions? instanceToUpdate = default)
        => TryParseOptionsCore(null, commandLine, out options, instanceToUpdate, PreservedType.FromReflection, ref OptionSetCache<TOptions>.OptionSet);

    /// <summary>
    /// Represents a command of a parser.
    /// </summary>
    /// <remarks>Get it from <see cref="CurrentCommand"/>, <see cref="TryGetCommand"/>, or <see cref="NameToCommand"/>.</remarks>
    /// <example>
    /// <code><![CDATA[
    /// if (parser.Parse("greet Ada -count 2") && parser.CurrentCommand is { } command)
    /// {
    ///     var options = (GreetOptions)command.OptionSet.Instance!; // Name = "Ada", Count = 2
    ///     var remaining = command.OptionSet.RemainingArguments!;   // Empty
    /// }
    /// ]]></code>
    /// </example>
    public class Command
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Command"/> class. Applications do not need this constructor, because a parser creates its commands.
        /// </summary>
        /// <param name="parser">The parser that owns the command. The command is not added to it.</param>
        /// <param name="commandType">The command class. It must implement <see cref="ISimpleCommand"/> or <see cref="ISimpleCommand{TOptions}"/>.</param>
        /// <param name="attribute">The attribute that contains the name and the settings of the command.</param>
        /// <exception cref="InvalidOperationException">The class is not a valid command.</exception>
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
        /// Runs the command with the options and arguments of the latest parse. Usually, call <see cref="SimpleParser.Execute"/>, which also writes help and errors.
        /// </summary>
        /// <param name="cancellationToken">The token passed to the command.</param>
        /// <returns>A task that completes when the command has finished.</returns>
        public Task Execute(CancellationToken cancellationToken)
        {
            var args = this.OptionSet.RemainingArguments ?? [];
            return this.registration.Execute(this.CommandInstance, this.OptionSet.Instance, args, cancellationToken) ?? Task.CompletedTask;
        }

        /// <summary>
        /// Gets the parser that owns this command.
        /// </summary>
        public SimpleParser Parser { get; }

        /// <summary>
        /// Gets the command class.
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public Type CommandType => this.registration.CommandType;

        /// <summary>
        /// Gets the interface of the command: <see cref="ISimpleCommand"/>, or the generic type definition of <see cref="ISimpleCommand{TOptions}"/>.
        /// </summary>
        public Type CommandInterface => this.registration.CommandInterface;

        /// <summary>
        /// Gets the options type, or <see langword="null"/> if the command has no options.
        /// </summary>
        public Type? OptionsType => this.registration.OptionsType;

        /// <summary>
        /// Gets the command name.
        /// </summary>
        public string CommandName { get; }

        /// <summary>
        /// Gets the alias, or an empty string if there is none. It can be generated (see <see cref="SimpleParserOptions.GenerateAliases"/>).
        /// </summary>
        public string Alias { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether this is the default command of the parser.
        /// </summary>
        public bool IsDefault { get; internal set; }

        /// <summary>
        /// Gets or sets the description shown in help.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets a value indicating whether the command passes its arguments to child commands (see <see cref="SimpleCommandAttribute.IsCommandGroup"/>).
        /// </summary>
        public bool IsCommandGroup { get; }

        /// <summary>
        /// Gets the options of the command, which contain the result of the latest parse.
        /// </summary>
        public OptionSet OptionSet { get; }

        /// <summary>
        /// Gets the command object. It is created on first access, and then reused by this parser.
        /// </summary>
        /// <remarks>The object comes from <see cref="SimpleParserOptions.ServiceProvider"/>, or from the public parameterless constructor if the provider is null or does not return it.</remarks>
        /// <exception cref="InvalidOperationException">The service provider does not return the command, and there is no public parameterless constructor.</exception>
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
    /// Contains the options of a command or of a nested options type, and the result of the latest parse.
    /// </summary>
    /// <remarks>Get it from <see cref="Command.OptionSet"/> or <see cref="Option.NestedOptionSet"/>.</remarks>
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
        /// Parses raw tokens and updates <see cref="Instance"/>. This is a low-level method; usually, call <see cref="SimpleParser.Parse(string)"/> or <see cref="SimpleParser.Parse(string[])"/>.
        /// </summary>
        /// <param name="args">Raw tokens, such as the result of <see cref="SimpleParserHelper.SplitArguments"/>. Enclosing quotes are removed from the values.</param>
        /// <param name="startIndex">The index of the first token to parse, from zero to the length of the array.</param>
        /// <param name="acceptUnknownOptionName">
        /// <see langword="true"/> to accept unknown option names even if <see cref="SimpleParserOptions.RejectUnknownOptionNames"/> is <see langword="true"/>,
        /// and to ignore text in nested options that does not belong to an option.
        /// </param>
        /// <returns><see langword="true"/> if the tokens are valid; otherwise, <see langword="false"/>.</returns>
        /// <remarks>The current object is updated: omitted options keep their values, but required options must be supplied again.</remarks>
        /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> is negative or greater than the length of the array.</exception>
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

        /// <summary>
        /// Parses the arguments up to the first command separator.
        /// </summary>
        /// <param name="args">The arguments.</param>
        /// <param name="startIndex">The index of the first argument to parse.</param>
        /// <param name="acceptUnknownOptionName"><see langword="true"/> to ignore an unknown option name, also in the nested options.</param>
        /// <param name="isCommandGroup"><see langword="true"/> to leave an unknown option name for the child commands.</param>
        /// <returns><see langword="true"/> if the arguments are successfully parsed.</returns>
        internal bool ParseCore(in ArgumentList args, int startIndex, bool acceptUnknownOptionName, bool isCommandGroup = false)
        {
            this.ResetState();
            this.remainingIndexes?.Clear();

            // The remaining arguments of a command are passed to it, but those of a nested options type would be lost.
            var rejectRemaining = this.parent is not null && !acceptUnknownOptionName;
            if (rejectRemaining && this.Options.Count == 0 && startIndex < args.Length)
            {// Only Tinyhand can read a type without options, and the text is not valid. The caller reports the error.
                return false;
            }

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
                        if (rejectRemaining ||
                            (!acceptUnknownOptionName && !isCommandGroup && this.Parser.ParserOptions.RejectUnknownOptionNames))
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
                    if (rejectRemaining)
                    {
                        this.AddRemainingValueError(argument);
                        errorFlag = true;
                    }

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
                    if (rejectRemaining)
                    {
                        errorFlag = true;
                        if (n == startIndex || !args[n - 1].IsOptionName())
                        {// The value of an unknown option is not reported again.
                            this.AddRemainingValueError(argument);
                        }
                    }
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
        /// Creates a nested instance from the argument. If the type is registered with Tinyhand, text that does not start with an option name is read by it first.
        /// </summary>
        /// <param name="argument">The nested command line, usually enclosed in braces.</param>
        /// <param name="acceptUnknownOptionName"><see langword="true"/> to ignore the text which does not belong to an option; <see langword="false"/> to reject it.</param>
        /// <returns>The nested instance, or <see langword="null"/> if the argument is invalid (the previous instance is retained).</returns>
        internal object? ParseNested(ReadOnlySpan<char> argument, bool acceptUnknownOptionName)
        {
            // Each occurrence supplies a fresh nested value; never reuse a previous parse result.
            var previous = this.instance;
            this.instance = null;

            var commandLine = argument;
            var isOptionSyntax = false;
            if (argument.Length >= 2 && argument[0] == SimpleParser.OpenBrace && argument[^1] == SimpleParser.CloseBrace)
            {
                commandLine = argument.Slice(1, argument.Length - 2);
                isOptionSyntax = this.Options.Count > 0 && commandLine.TrimStart().IsOptionName(); // Tinyhand could read {-name value} as an array.
            }

            if (!isOptionSyntax && TinyhandOptions.TryParse(this.OptionsType!, argument, acceptUnknownOptionName) is { } value)
            {
                this.SetInstance(value);
                return value;
            }

            if (this.ParseCore(commandLine, acceptUnknownOptionName))
            {
                return this.instance;
            }

            // Discard the partial value so that the nested instance stays in sync with the member.
            this.SetInstance(previous);
            return null;
        }

        /// <summary>
        /// Gets the options type, or <see langword="null"/> if the command has no options.
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
        public Type? OptionsType { get; }

        /// <summary>
        /// Gets the identifier of the options type in Tinyhand, or zero if there is no options type.
        /// </summary>
        public uint OptionsTypeIdentifier => this.OptionsType is null ? 0 : TinyhandOptions.GetTypeIdentifier(this.OptionsType);

        /// <summary>
        /// Gets the options in declaration order: base types first, and properties before fields.
        /// </summary>
        public List<Option> Options { get; }

        /// <summary>
        /// Gets the options by long name. Case is ignored.
        /// </summary>
        public Dictionary<string, Option> LongNameToOption { get; }

        /// <summary>
        /// Gets the options by short name. Case is ignored.
        /// </summary>
        public Dictionary<string, Option> ShortNameToOption { get; }

        /// <summary>
        /// Gets the options object of the latest parse, or <see langword="null"/> if the command has no options.
        /// </summary>
        /// <remarks>Cast it to the options type: <c>(GreetOptions)command.OptionSet.Instance!</c>. Before the first parse, it contains the default values.</remarks>
        public object? Instance => this.instance ??= this.CreateInstance();

        /// <summary>
        /// Gets a separate options object that contains the default values, or <see langword="null"/> if the command has no options. Help uses it.
        /// </summary>
        public object? DefaultInstance => this.defaultInstance ??= this.CreateInstance();

        /// <summary>
        /// Gets the arguments that were not used as options, in input order. It is <see langword="null"/> before the first parse and after an error.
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

        private void AddRemainingValueError(ReadOnlySpan<char> value)
            => this.Parser.AddErrorMessage($"Value '{value}' does not belong to an option of Type: {this.OptionsType}");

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
    /// Represents an option: its names, its member, and its help text.
    /// </summary>
    /// <remarks>
    /// Get it from <see cref="TryGetOption"/> or <see cref="OptionSet.Options"/>. To change help at run time, set <see cref="Description"/> and <see cref="DefaultValueText"/>.
    /// </remarks>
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
        /// Converts a raw value and assigns it to the member of an options object. This is a low-level method; usually, call <see cref="SimpleParser.Parse(string)"/> or <see cref="SimpleParser.Parse(string[])"/>.
        /// </summary>
        /// <param name="argument">The raw value. Enclosing quotes are removed.</param>
        /// <param name="instance">The options object to update.</param>
        /// <param name="acceptUnknownOptionName">For a nested options type, <see langword="true"/> to ignore text that does not belong to an option; <see langword="false"/> to reject it.</param>
        /// <returns><see langword="true"/> if the value was assigned; <see langword="false"/> if it cannot be converted or <paramref name="instance"/> is null.</returns>
        /// <remarks>This method does not change <see cref="IsValueSet"/>. Exceptions from a property setter are passed on.</remarks>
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
        /// Gets the property of this option, or <see langword="null"/> if the member is a field.
        /// </summary>
        public PropertyInfo? PropertyInfo => this.member.Property;

        /// <summary>
        /// Gets the field of this option. For an auto-property, this is its backing field; for other properties, it is <see langword="null"/>.
        /// </summary>
        public FieldInfo? FieldInfo => this.member.Field;

        /// <summary>
        /// Gets the long option name without hyphens.
        /// </summary>
        public string LongName { get; }

        /// <summary>
        /// Gets the short option name without hyphens, or <see langword="null"/> if there is none.
        /// </summary>
        public string? ShortName { get; }

        /// <summary>
        /// Gets or sets the description shown in help.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets the default value shown in help. If it is <see langword="null"/>, help shows the initial value of the member.
        /// </summary>
        /// <remarks>This text does not set the value of the option. For a required option, help shows it as a hint.</remarks>
        public string? DefaultValueText { get; set; }

        /// <summary>
        /// Gets the names and the type as shown in help, such as <c>-count, -c &lt;Int32&gt;</c>.
        /// </summary>
        public string OptionText => this.optionText ??= this.CreateOptionText();

        /// <summary>
        /// Gets a value indicating whether a value must be supplied (see <see cref="SimpleOptionAttribute.IsRequired"/>).
        /// </summary>
        public bool IsRequired { get; }

        /// <summary>
        /// Gets a value indicating whether an omitted option is read from an environment variable (see <see cref="SimpleOptionAttribute.ReadFromEnvironment"/>).
        /// </summary>
        public bool ReadFromEnvironment { get; }

        /// <summary>
        /// Gets how newlines and escaped quotes in the value are processed (see <see cref="SimpleOptionAttribute.ArgumentProcessing"/>).
        /// </summary>
        public ArgumentProcessing ArgumentProcessing { get; }

        /// <summary>
        /// Gets a value indicating whether the latest parse supplied a value, from the input or from an environment variable.
        /// </summary>
        /// <remarks>For a nested options type, this is also <see langword="true"/> if the option was omitted, because its default object is used.</remarks>
        public bool IsValueSet { get; internal set; }

        /// <summary>
        /// Gets the type of the field or property. For a nullable type, this is the nullable type itself.
        /// </summary>
        public Type DeclaredType => this.member.DeclaredType;

        /// <summary>
        /// Gets the nested options, or <see langword="null"/> if the type of this option is not a nested options type.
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
    /// Initializes a new instance of the <see cref="SimpleParser"/> class using runtime reflection. For trimming and NativeAOT, use <see cref="SimpleParserBuilder"/>.
    /// </summary>
    /// <param name="commandTypes">
    /// The command classes. The first one becomes the default command, unless another one is marked with <see cref="SimpleCommandAttribute.IsDefault"/>.
    /// Nested options types do not need to be registered.
    /// </param>
    /// <param name="parserOptions">The settings, or null for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="commandTypes"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// A declaration is invalid. For example, a class is not a command, a name is used twice, or a type has no public parameterless constructor.
    /// </exception>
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
    /// Creates a parser using runtime reflection, parses a command-line string, and runs the command, or writes help, errors, or the version.
    /// </summary>
    /// <param name="commandTypes">The command classes. The first one becomes the default command, unless another one is marked with <see cref="SimpleCommandAttribute.IsDefault"/>.</param>
    /// <param name="commandLine">The command line. See <see cref="Parse(string)"/> for the rules.</param>
    /// <param name="parserOptions">The settings, or null for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <param name="cancellationToken">The token passed to the command.</param>
    /// <returns>A task that completes when the command has finished.</returns>
    /// <remarks>For trimming and NativeAOT, or to use a parser more than once, use <see cref="SimpleParserBuilder"/>.</remarks>
    /// <exception cref="InvalidOperationException">A declaration is invalid.</exception>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static Task ParseAndExecute(IEnumerable<Type> commandTypes, string commandLine, SimpleParserOptions? parserOptions = null, CancellationToken cancellationToken = default)
    {
        var p = new SimpleParser(commandTypes, parserOptions);
        p.Parse(commandLine);
        return p.Execute(cancellationToken);
    }

    /// <summary>
    /// Creates a parser using runtime reflection, parses an array of arguments, and runs the command, or writes help, errors, or the version.
    /// </summary>
    /// <param name="commandTypes">The command classes. The first one becomes the default command, unless another one is marked with <see cref="SimpleCommandAttribute.IsDefault"/>.</param>
    /// <param name="args">The arguments, such as the <c>args</c> of <c>Main</c>. See <see cref="Parse(string[])"/> for the rules.</param>
    /// <param name="parserOptions">The settings, or null for <see cref="SimpleParserOptions.Standard"/>.</param>
    /// <param name="cancellationToken">The token passed to the command.</param>
    /// <returns>A task that completes when the command has finished.</returns>
    /// <remarks>For trimming and NativeAOT, or to use a parser more than once, use <see cref="SimpleParserBuilder"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A declaration is invalid.</exception>
    [RequiresUnreferencedCode(PreservedType.ReflectionWarning)]
    public static Task ParseAndExecute(IEnumerable<Type> commandTypes, string[] args, SimpleParserOptions? parserOptions = null, CancellationToken cancellationToken = default)
    {
        var p = new SimpleParser(commandTypes, parserOptions);
        p.Parse(args);
        return p.Execute(cancellationToken);
    }

    /// <summary>
    /// Parses an array of arguments, such as the <c>args</c> of <c>Main</c>, and stores the result.
    /// </summary>
    /// <param name="args">The arguments. Each element is one argument, and its value is not changed.</param>
    /// <returns><see langword="true"/> for a command, help, or version request; <see langword="false"/> if the arguments are invalid.</returns>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>Call <see cref="Execute"/> next, also after <see langword="false"/>. It runs the command, or writes help, errors, or the version.</description></item>
    /// <item><description>The first argument selects a command by name or alias. If it matches none, the default command is used, and the argument is read as an option or a value.</description></item>
    /// <item><description><c>-name value</c> or <c>--name value</c> sets an option. <c>--name=value</c> and options without a value are not supported.</description></item>
    /// <item><description>An argument that starts with <c>-</c> is an option name, unless the next character is a digit or <c>.</c>.</description></item>
    /// <item><description>A value without an option name is assigned to the first required option that is not set yet. Other arguments are passed to the command in <c>args</c>.</description></item>
    /// <item><description>In the value of a nested options type, unknown option names and extra values are errors.</description></item>
    /// <item><description>An argument that is only <c>|</c> ends the command, and the rest is ignored.</description></item>
    /// </list>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public bool Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        this.originalCommandLine = null;
        this.originalArguments = args;
        return this.ParseCore(new(args, false));
    }

    /// <summary>
    /// Parses a command-line string and stores the result.
    /// </summary>
    /// <param name="commandLine">The command line. An empty string runs the default command.</param>
    /// <returns><see langword="true"/> for a command, help, or version request; <see langword="false"/> if the command line is invalid.</returns>
    /// <remarks>
    /// The string is split into arguments, and then the rules of <see cref="Parse(string[])"/> apply.
    /// <list type="bullet">
    /// <item><description>Whitespace and commas separate arguments.</description></item>
    /// <item><description><c>"a b"</c> and <c>'a b'</c> are one value, which can start with <c>-</c>. Write <c>\"</c> or <c>\'</c> for a quote in it. Do not end it with a backslash.</description></item>
    /// <item><description><c>"""a "b" c"""</c> is one value that can contain quotes (see <see cref="SimpleParserOptions.ArgumentDelimiter"/>).</description></item>
    /// <item><description><c>{...}</c> is one value with nested options.</description></item>
    /// <item><description><c>|</c> ends the command, and the rest is ignored. To run several commands, use <see cref="SimpleParserHelper.SplitCommandLines"/>.</description></item>
    /// </list>
    /// Do not join the <c>args</c> of <c>Main</c> into a string, because values that contain spaces would be split. Use <see cref="Parse(string[])"/>.
    /// </remarks>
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
    /// Runs the command of the latest parse, or writes the requested help or version, or the errors and help after invalid input.
    /// </summary>
    /// <param name="cancellationToken">The token passed to the command. The command is responsible for checking it.</param>
    /// <returns>A task that completes when the command has finished. Its exceptions are passed on.</returns>
    /// <remarks>Before the first parse, this method does nothing. If it is called again, the command runs again.</remarks>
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
    /// Parses a command-line string, and then runs the command, or writes help, errors, or the version.
    /// </summary>
    /// <param name="commandLine">The command line. See <see cref="Parse(string)"/> for the rules.</param>
    /// <param name="cancellationToken">The token passed to the command. The command is responsible for checking it.</param>
    /// <returns>A task that completes when the command has finished. It does not show whether the input was valid.</returns>
    public Task ParseAndExecute(string commandLine, CancellationToken cancellationToken = default)
    {
        this.Parse(commandLine);
        return this.Execute(cancellationToken);
    }

    /// <summary>
    /// Parses an array of arguments, such as the <c>args</c> of <c>Main</c>, and then runs the command, or writes help, errors, or the version.
    /// </summary>
    /// <param name="args">The arguments. See <see cref="Parse(string[])"/> for the rules.</param>
    /// <param name="cancellationToken">The token passed to the command. The command is responsible for checking it.</param>
    /// <returns>A task that completes when the command has finished. It does not show whether the input was valid.</returns>
    /// <remarks>To set the exit code for invalid input, call <see cref="Parse(string[])"/> and <see cref="Execute"/> separately.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public Task ParseAndExecute(string[] args, CancellationToken cancellationToken = default)
    {
        this.Parse(args);
        return this.Execute(cancellationToken);
    }

    /// <summary>
    /// Finds a command by its name. To find it by its alias, use <see cref="AliasToCommand"/>.
    /// </summary>
    /// <param name="commandName">The command name. Case is ignored.</param>
    /// <param name="command">The command, or <see langword="null"/> if it was not found.</param>
    /// <returns><see langword="true"/> if the command was found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetCommand(string commandName, [MaybeNullWhen(false)] out Command command)
        => this.NameToCommand.TryGetValue(commandName, out command);

    /// <summary>
    /// Finds an option of a command, for example to change its help text.
    /// </summary>
    /// <param name="commandName">The command name, not its alias. Case is ignored.</param>
    /// <param name="longOptionName">The long option name without hyphens, not the short name. Case is ignored.</param>
    /// <param name="option">The option, or <see langword="null"/> if it was not found.</param>
    /// <returns><see langword="true"/> if the option was found; otherwise, <see langword="false"/>.</returns>
    /// <example>
    /// <code><![CDATA[
    /// if (parser.TryGetOption("greet", "name", out var option))
    /// {
    ///     option.Description = "Name of the person.";
    /// }
    /// ]]></code>
    /// </example>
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
    /// Writes help now. The errors of the latest parse and the messages of <see cref="AddErrorMessage"/> are written first.
    /// </summary>
    /// <param name="commandName">
    /// The command name. An empty string or an unknown name means all commands.
    /// Null means the command in <see cref="HelpCommandName"/>, or all commands if there is none.
    /// </param>
    /// <remarks>
    /// The output goes to <see cref="Console.Out"/>, or to the <see cref="IConsoleService"/> of the service provider.
    /// Nothing is written if <see cref="SimpleParserOptions.SuppressConsoleOutput"/> is <see langword="true"/>.
    /// </remarks>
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
    /// Writes the version of the entry assembly now, such as <c>1.2.3</c>.
    /// </summary>
    /// <param name="prefix">Text to write before the version, such as the name of the application, or null.</param>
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
    /// Writes the command names now, in alphabetical order and in columns that fit the width of the console.
    /// </summary>
    /// <param name="maxColumnWidth">The maximum width of a column. Longer names are cut off. Zero writes an empty line.</param>
    /// <remarks>If the output is redirected, the width is 80 characters.</remarks>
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
    /// Gets the settings of this parser.
    /// </summary>
    public SimpleParserOptions ParserOptions { get; }

    /// <summary>
    /// Gets the input of the latest parse as text, for messages. The elements of an array are joined with spaces.
    /// </summary>
    /// <remarks>Do not parse the joined text again, because values that contain spaces would be split. Do not change the array before this property is read or errors are written.</remarks>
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
    /// Gets the name of the default command, or <see langword="null"/> if there is none (see <see cref="SimpleCommandAttribute.IsDefault"/>).
    /// </summary>
    public string? DefaultCommandName { get; }

    /// <summary>
    /// Gets the command of the latest parse. It is <see langword="null"/> before the first parse, after an error, and for help and version requests.
    /// </summary>
    public Command? CurrentCommand { get; private set; }

    /// <summary>
    /// Gets the name of the command whose help <see cref="Execute"/> writes, after a help request or an error.
    /// </summary>
    /// <remarks>An empty string means all commands. <see langword="null"/> means that no help is written.</remarks>
    public string? HelpCommandName { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the latest parse requested the version.
    /// </summary>
    public bool IsVersionRequested { get; private set; }

    /// <summary>
    /// Gets the commands by name. Case is ignored.
    /// </summary>
    public Dictionary<string, Command> NameToCommand { get; private set; }

    /// <summary>
    /// Gets the commands by alias, including generated aliases. Case is ignored.
    /// </summary>
    public Dictionary<string, Command> AliasToCommand { get; private set; }

    /// <summary>
    /// Adds an error message, which <see cref="ShowHelp"/> writes before the help text. The next parse removes it.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <example>
    /// <code><![CDATA[
    /// parser.AddErrorMessage("The count must be positive.");
    /// parser.ShowHelp("greet");
    /// ]]></code>
    /// </example>
    public void AddErrorMessage(string message) => this.ErrorMessage.Add(message);

    /// <summary>
    /// Gets a value indicating whether an unknown option name is an error (see <see cref="SimpleParserOptions.RejectUnknownOptionNames"/>).
    /// </summary>
    public bool RejectUnknownOptionNames => this.ParserOptions.RejectUnknownOptionNames;

    /// <summary>
    /// Adds a nested options type to the help text that is being created. The parser calls this method; applications do not need it.
    /// </summary>
    /// <param name="optionSet">The nested options. They are ignored if their type was already added.</param>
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
        if (!command.OptionSet.ParseCore(arguments, start, false, command.IsCommandGroup))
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
