// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace SimpleCommandLine;

/// <summary>
/// Turns a field or property of an options type into a command-line option.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>An option always takes a value: <c>-name value</c> or <c>--name value</c>. This includes Boolean options: <c>-verbose true</c>.</description></item>
/// <item><description>Supported types: <see cref="string"/>, <see cref="bool"/>, <see cref="char"/>, the 8-bit to 64-bit integer types, <see cref="float"/>, <see cref="double"/>, <see cref="decimal"/>, enums, their nullable forms, and nested options types (see <see cref="SimpleParserBuilder.AddOptionsType{TOptions}"/>).</description></item>
/// <item><description>Other types, such as <see cref="DateTime"/> and <see cref="Guid"/>, are not converted. Use a string option, and convert the value in the command.</description></item>
/// <item><description>An enum accepts a member name, a number, or a combination such as <c>"Read, Write"</c>. The result can be a value without a member.</description></item>
/// <item><description>An option has one value, and the last one is used if it is repeated. For several values, read them from the <c>args</c> of the command, or split a string option.</description></item>
/// <item><description>The initial value of the member is the default value. To detect an omitted option, use a nullable type.</description></item>
/// <item><description>The member can be non-public or inherited, and an auto-property does not need a setter. Static members are ignored.</description></item>
/// </list>
/// </remarks>
/// <example>
/// <code><![CDATA[
/// public class GreetOptions
/// {
///     [SimpleOption("name", ShortName = "n", Description = "Person to greet.", IsRequired = true)]
///     public string Name { get; set; } = string.Empty;
///
///     [SimpleOption("count", ShortName = "c", Description = "Number of greetings.")]
///     public int Count { get; set; } = 1; // The initial value is the default value.
/// }
/// ]]></code>
/// </example>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public class SimpleOptionAttribute : Attribute
{
    /// <summary>
    /// Gets the option name, which is used as <c>-name</c> or <c>--name</c>. Case is ignored.
    /// </summary>
    public string LongName { get; }

    /// <summary>
    /// Gets or sets another name for the option, which is used as <c>-n</c> or <c>--n</c>. Case is ignored. The default is <see langword="null"/>, which means no short name.
    /// </summary>
    /// <remarks>Write it without hyphens. A long name takes precedence over the same short name.</remarks>
    public string? ShortName { get; set; }

    /// <summary>
    /// Gets or sets the description shown in help. The default is an empty string.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the default value shown in help. If it is <see langword="null"/>, which is the default, help shows the initial value of the member.
    /// </summary>
    /// <remarks>This text does not set the value of the option. For a required option, help shows it as a hint: <c>(Required: text)</c>.</remarks>
    public string? DefaultValueText { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a value must be supplied. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Parsing fails if the value is missing. The initial value of the member does not count, but a value from an environment variable does (see <see cref="ReadFromEnvironment"/>).<br/>
    /// The option name can be omitted: a value without an option name is assigned to the first required option that is not set yet.
    /// The order is base types first, and properties before fields. To require the names, set <see cref="SimpleParserOptions.AllowPositionalRequiredOptions"/> to <see langword="false"/>.<br/>
    /// Required options of a nested options type are checked only if the nested option is supplied.
    /// </remarks>
    public bool IsRequired { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether an omitted option is read from an environment variable. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The variable is named <see cref="ShortName"/>, which is also an option name and is shown in help. If the variable does not exist, <see cref="LongName"/> is used.
    /// An empty variable counts as a value, and an invalid value is an error.<br/>
    /// The names are used as they are, so choose names that no other variable uses, such as <c>MYAPP_API_KEY</c>. An option named <c>path</c> can read <c>PATH</c> on Windows.
    /// </remarks>
    public bool ReadFromEnvironment { get; set; }

    /// <summary>
    /// Gets or sets how newlines and escaped quotes in the value are processed. The default is <see cref="ArgumentProcessing.ReplaceNewlinesWithSpace"/>.
    /// </summary>
    /// <remarks>Values from a <c>string[]</c> are not changed. For a nested options type, the settings of its own options are used.</remarks>
    public ArgumentProcessing ArgumentProcessing { get; set; } = ArgumentProcessing.ReplaceNewlinesWithSpace;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimpleOptionAttribute"/> class.
    /// </summary>
    /// <param name="longName">The option name without hyphens: <c>"name"</c>, not <c>"--name"</c>. Start it with a letter, and do not use spaces.</param>
    /// <exception cref="ArgumentNullException"><paramref name="longName"/> is null, empty, or whitespace.</exception>
    public SimpleOptionAttribute(string longName)
    {
        if (string.IsNullOrWhiteSpace(longName))
        {
            throw new ArgumentNullException(nameof(longName));
        }

        this.LongName = longName;
    }
}
