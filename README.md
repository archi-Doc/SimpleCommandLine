# SimpleCommandLine

[![NuGet](https://img.shields.io/nuget/v/SimpleCommandLine)](https://www.nuget.org/packages/SimpleCommandLine) [![Build and Test](https://github.com/archi-Doc/SimpleCommandLine/actions/workflows/test.yml/badge.svg)](https://github.com/archi-Doc/SimpleCommandLine/actions/workflows/test.yml)

A command-line parser for .NET console applications. You describe commands and options with attributes. The library parses the arguments, fills a typed options object, and runs the command.

## Contents

- [Overview](#overview)
- [Quick Start](#quick-start)
- [Features](#features): [Commands](#commands), [Options](#options), [Command-Line Syntax](#command-line-syntax), [Help and Version](#help-and-version), [Results and Exit Codes](#results-and-exit-codes), [Parser Settings](#parser-settings), [Several Commands in One Line](#several-commands-in-one-line), [Options Without Commands](#options-without-commands), [Dependency Injection](#dependency-injection), [Command Groups](#command-groups), [Arc.Unit](#arcunit), [Trimming and NativeAOT](#trimming-and-nativeaot), [Helper Methods](#helper-methods)
- [Notes](#notes): [Common Mistakes](#common-mistakes), [Exceptions](#exceptions), [State and Concurrency](#state-and-concurrency), [Environment](#environment)
- [Other Information](#other-information)

## Overview

- **Typed options**: strings, numbers, Booleans, characters, enums, nullable values, and nested options.
- **Required options**, given by name or by position.
- **Help, errors, and version output** without extra code.
- **Two kinds of input**: the `string[]` of `Main`, or one command-line string for consoles and scripts.
- **Command groups**, default commands, aliases, and values from environment variables.
- **Dependency injection** with any `IServiceProvider`, and integration with [Arc.Unit](https://github.com/archi-Doc/Arc.Unit).
- **Trimming and NativeAOT** support.

The library requires **.NET 11** or later. All types are in the `SimpleCommandLine` namespace:

| Type | Purpose |
| --- | --- |
| `SimpleCommandAttribute` | Gives a command class its name, alias, and description. |
| `ISimpleCommand<TOptions>`, `ISimpleCommand` | The interface of a command with or without options. |
| `SimpleOptionAttribute` | Turns a field or property into an option. |
| `SimpleParserBuilder` | Registers commands and creates a parser. **Start here.** |
| `SimpleParser` | Parses arguments, runs commands, and writes help. |
| `SimpleParserOptions` | Settings of a parser. |
| `SimpleParserHelper` | Methods for command-line text and argument arrays. |
| `UnitCommandExtensions`, `SimpleCommandGroup<TSelf>` | Arc.Unit integration. |

## Quick Start

Create a console application and add the package:

```shell
dotnet new console -n MyApp
cd MyApp
dotnet add package SimpleCommandLine
```

Replace `Program.cs`:

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using SimpleCommandLine;

var parser = new SimpleParserBuilder()
    .AddCommand<GreetCommand, GreetOptions>()
    .Build();

await parser.ParseAndExecute(args);

public class GreetOptions
{
    [SimpleOption("name", ShortName = "n", Description = "Person to greet.", IsRequired = true)]
    public string Name { get; set; } = string.Empty;

    [SimpleOption("count", ShortName = "c", Description = "Number of greetings.")]
    public int Count { get; set; } = 1; // The initial value is the default value.
}

[SimpleCommand("greet", Alias = "g", Description = "Print a greeting.")]
public class GreetCommand : ISimpleCommand<GreetOptions>
{
    public Task Execute(GreetOptions options, string[] args, CancellationToken cancellationToken)
    {
        for (var i = 0; i < options.Count; i++)
        {
            Console.WriteLine($"Hello, {options.Name}!");
        }

        return Task.CompletedTask;
    }
}
```

Run it:

```console
> dotnet run -- greet -name "Ada Lovelace" -count 2
Hello, Ada Lovelace!
Hello, Ada Lovelace!

> dotnet run -- g Ada
Hello, Ada!

> dotnet run -- help greet
Usage: MyApp greet -option value...

greet Print a greeting.
  -name, -n <String>    Person to greet. (Required)
  -count, -c <Int32>    Number of greetings. (Default: 1)
```

How the arguments are read:

1. The first argument selects a command by name or alias. If it matches none, the default command runs. Here that is `greet`, because it was registered first.
2. `-name value` or `--name value` sets an option. Every option takes a value, including Boolean options: `-verbose true`.
3. A value without an option name is assigned to the first required option that is not set yet. All other arguments are passed to `Execute` in `args`.
4. If the arguments are invalid, the parser writes the errors and help, and the command does not run.

By default, mistyped names are not errors. Applications with several commands usually want strict settings:

```csharp
var parser = new SimpleParserBuilder()
    .AddCommand<GreetCommand, GreetOptions>()
    .Build(SimpleParserOptions.Standard with
    {
        RequireCommandName = true,       // A missing or unknown command name is an error.
        RejectUnknownOptionNames = true, // An unknown option name is an error.
    });
```

The other examples in this document use the same `using` directives and the same greeting types.

## Features

### Commands

A command is a class that has `[SimpleCommand]` and implements one of these interfaces:

| Interface | Method | Registration |
| --- | --- | --- |
| `ISimpleCommand<TOptions>` | `Task Execute(TOptions options, string[] args, CancellationToken cancellationToken)` | `AddCommand<TCommand, TOptions>()` |
| `ISimpleCommand` | `Task Execute(string[] args, CancellationToken cancellationToken)` | `AddCommand<TCommand>()` |

- `options` is a new object for each parse.
- `args` contains the arguments that were not used as options. It is never null.
- `cancellationToken` is the token passed to `ParseAndExecute` or `Execute`. The command must check it. The library does not handle Ctrl+C.

| `SimpleCommandAttribute` | Default | Meaning |
| --- | --- | --- |
| `CommandName` (constructor) | | Command name. Case is ignored. Do not use spaces or a leading hyphen. |
| `Alias` | `""` | Another name for the command. Case is ignored. |
| `Description` | `""` | Text shown in help. |
| `IsDefault` | `false` | Makes this the default command. |
| `IsCommandGroup` | `false` | The command passes its arguments to child commands. See [Command Groups](#command-groups). |

**Default command.** This is the first command that has `IsDefault = true` or an empty name; otherwise, the first registered command. It also runs when the first argument matches no command, and reads that argument as a value: `gret Ada` prints `Hello, gret!`. Set `RequireCommandName = true` to have no default command.

**Command objects.** The parser creates a command object when it is first needed, and reuses it. It asks the `ServiceProvider` in the parser settings first, and then uses the public parameterless constructor.

### Options

An options type is a class, record, or structure with a public parameterless constructor. Its fields and properties become options when they have `[SimpleOption]`:

```csharp
public enum LogLevel { Error, Warning, Information }

public class BuildOptions
{
    [SimpleOption("project", ShortName = "p", Description = "Project file.", IsRequired = true)]
    public string Project { get; set; } = string.Empty;

    [SimpleOption("log-level", Description = "Log level.")]
    public LogLevel LogLevel { get; set; } = LogLevel.Warning; // -log-level error

    [SimpleOption("verbose", Description = "Show details.")]
    public bool Verbose { get; set; } // -verbose true

    [SimpleOption("timeout", Description = "Timeout in seconds.")]
    public int? Timeout { get; set; } // null if omitted
}
```

| `SimpleOptionAttribute` | Default | Meaning |
| --- | --- | --- |
| `LongName` (constructor) | | Option name. Case is ignored. Write it without hyphens: `"name"`, not `"--name"`. |
| `ShortName` | `null` | Another name for the option: `-n value`. |
| `Description` | `""` | Text shown in help. |
| `DefaultValueText` | `null` | Default value shown in help. It does not set the value. |
| `IsRequired` | `false` | A value must be supplied. The initial value of the member does not count. |
| `ReadFromEnvironment` | `false` | Reads an environment variable if the option is omitted. |
| `ArgumentProcessing` | `ReplaceNewlinesWithSpace` | How newlines in the value are processed. See [Command-Line Syntax](#command-line-syntax). |

- If an option is repeated, the last value is used.
- Members can be non-public, inherited, or read-only (`{ get; }`, `{ get; init; }`). Static members are ignored.

#### Supported Types

| Type | Accepted values |
| --- | --- |
| `string` | Any text, including an empty string. |
| `bool` | `true` or `false`. Case is ignored. |
| `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong` | Decimal integers, such as `-5`. |
| `float`, `double`, `decimal` | Numbers in the invariant culture, such as `1.5`. |
| `char` | The first character of the value. |
| Enums | A member name (case is ignored), a number, or a combination such as `"Read, Write"`. The result is not checked: every enum accepts combinations and numbers without a member. |
| Nullable forms of the value types above | The same values. Use them to detect an omitted option. |
| Another options type | [Nested options](#nested-options) in braces. |

Other types, such as `DateTime`, `Guid`, `TimeSpan`, `Uri`, and `FileInfo`, are not converted. Use a `string` option, and convert and check the value in the command:

```csharp
if (!DateOnly.TryParse(options.Date, CultureInfo.InvariantCulture, out var date))
{
    Console.Error.WriteLine($"Invalid date: {options.Date}");
    Environment.ExitCode = 1;
    return Task.CompletedTask;
}
```

An option has one value. To accept several values, read them from `args`, or split one value such as `-tags "a,b,c"` in the command. In a command-line string, the quotes are necessary, because commas separate arguments.

#### Required Options

Parsing fails if a required option has no value. The option name can be omitted: `greet Ada` means `greet -name Ada`. Values without names fill the unset required options in declaration order: base types first, and properties before fields. Set `AllowPositionalRequiredOptions = false` to always require the names.

#### Environment Variables

If `ReadFromEnvironment` is `true` and the option is omitted, the value comes from the environment variable named `ShortName`. If that variable does not exist, `LongName` is used. The variable satisfies `IsRequired`, also if it is empty. An invalid value is an error.

```csharp
[SimpleOption("api-key", ShortName = "MYAPP_API_KEY", ReadFromEnvironment = true)]
public string ApiKey { get; set; } = string.Empty;
```

#### Nested Options

An option can be another options type. Register each nested type with `AddOptionsType<TOptions>()`, and write its value in braces:

```csharp
public class EndpointOptions
{
    [SimpleOption("host")]
    public string Host { get; set; } = "localhost";

    [SimpleOption("port")]
    public int Port { get; set; } = 80;
}

public class ConnectOptions
{
    [SimpleOption("server")]
    public EndpointOptions Server { get; set; } = new();
}
```

```csharp
var parser = new SimpleParserBuilder()
    .AddCommand<ConnectCommand, ConnectOptions>()
    .AddOptionsType<EndpointOptions>()
    .Build();

await parser.ParseAndExecute("connect -server {-host example.com -port 8080}");
```

- In a shell, enclose the braces in quotes so that the value stays one argument: `-server "{-host example.com -port 8080}"`.
- A supplied value creates a new object with the default values of the nested type, also if it is `{}`. It is not merged with the object in the member.
- If the option is omitted, the member keeps its object. If the member is null, a new object is created.
- Required options of the nested type are checked only if the nested option is supplied. To require the nested option itself, set `IsRequired = true` on it.
- All text in the value must belong to an option of the nested type. Unknown option names, extra values, and `|` are errors, even if `RejectUnknownOptionNames` is `false`. For example, `-server example.com` is an error, because the name `-host` is missing and `host` is not a required option.
- Nested types can contain other nested types, but not themselves.

`[TinyhandObject]` types of [Tinyhand](https://github.com/archi-Doc/Tinyhand) and collections such as `List<int>` also accept Tinyhand text: `-server "{Host=example.com, Port=8080}"`, `-ids "{1, 2, 3}"`. Register them with `AddOptionsType<TOptions>()` as well.

- Text that cannot be converted is an error. Comments (`#`, `//`) and text after the closing brace are errors too. Write a value that contains `#` or `//` in quotes: `-languages "{'C#', 'F#'}"`.
- Unknown member names and extra elements are ignored by Tinyhand without an error. For example, `-server "{Hst=example.com}"` gives the default values.
- Arrays such as `int[]` cause warnings when you publish with NativeAOT. Use lists instead.

### Command-Line Syntax

`Parse` and `ParseAndExecute` accept two kinds of input:

| Input | Use it for | How it is read |
| --- | --- | --- |
| `string[]` | The arguments of `Main` | Each element is one argument. Values are not changed. |
| `string` | Text from a console, file, or test | The text is split by the rules below. |

Rules for both kinds of input:

- An argument that starts with `-` is an option name, unless the next character is a digit or `.`. So `-5` and `-.5` are values.
- Unknown option names and extra values are passed to the command in `args`. If `RejectUnknownOptionNames` is `true`, unknown option names are errors. In [nested options](#nested-options), both are always errors.
- An argument that is only `|` ends the command. The arguments after it are ignored.

Additional rules for a `string`:

| Text | Meaning |
| --- | --- |
| Whitespace, `,` | Separates arguments. |
| `"a b"`, `'a b'` | One value. Write `\"` or `\'` for a quote in it. |
| `"""a "b" c"""` | One value that can contain quotes. `ArgumentDelimiter` changes the delimiter. |
| `{...}` | One value with nested options. |

- `|` outside quotes and braces ends the command, also without spaces around it. The rest of the text is ignored.
- A value in quotes can start with `-`: `-name "-abc"`. This is not possible in a `string[]`.
- Other backslashes are kept, so `C:\Temp` needs no escape. Do not end a quoted value with a backslash, because `\"` is a quote.
- Newlines in a value are processed as follows. Set `ArgumentProcessing` on the option to change this.

| `ArgumentProcessing` | CR | LF | `\"` and `\'` |
| --- | --- | --- | --- |
| `ReplaceNewlinesWithSpace` (default) | Removed | Space | `"` and `'` |
| `RemoveNewlines` | Removed | Removed | `"` and `'` |
| `AsIs` | Kept | Kept | Kept |

**Not supported:** `--name=value`, `-nvalue`, combined flags (`-abc`), options without a value, the `--` marker, and `/name`.

### Help and Version

| Input | Output |
| --- | --- |
| `help`, `-help`, `--help` | Help for all commands. |
| `help greet`, `greet help`, `greet -help` | Help for `greet`. |
| `version`, `-version`, `--version` | Version of the application, such as `1.2.3`. Set it with `<Version>` in the project file. |
| `h`, `-h` | The same as `help`, but only if `GenerateAliases` is `true`. |

These names are recognized only in the positions shown. Your own commands, and options such as `-help`, take precedence over them. After `help`, an alias or an unknown name shows the help for all commands, and is not an error. The parser writes everything, including errors, to standard output.

Help text can be changed at run time:

```csharp
if (parser.TryGetOption("greet", "name", out var option))
{
    option.Description = "Name of the person.";
}
```

### Results and Exit Codes

`ParseAndExecute` calls `Parse` and then `Execute`. The library does not set the exit code. To set it, call the two methods separately:

```csharp
if (!parser.Parse(args))
{
    await parser.Execute(); // Writes the errors and help.
    return 1;
}

await parser.Execute(); // Runs the command, or writes help or the version.
return Environment.ExitCode; // A command can set Environment.ExitCode.
```

To read the result without running the command, for example in a test:

```csharp
if (parser.Parse("greet Ada -count 2") && parser.CurrentCommand is { } command)
{
    var options = (GreetOptions)command.OptionSet.Instance!; // Name = "Ada", Count = 2
    var remaining = command.OptionSet.RemainingArguments!;   // Empty
}
```

| `SimpleParser` member | Meaning |
| --- | --- |
| `Parse(string[])`, `Parse(string)` | Returns `true` for a command, help, or version request, and `false` for invalid input. |
| `Execute(cancellationToken)` | Runs the parsed command, or writes help, errors, or the version. |
| `ParseAndExecute(input, cancellationToken)` | `Parse` and `Execute` in one call. |
| `CurrentCommand` | The parsed command. Null after an error and for help and version requests. |
| `HelpCommandName` | The command whose help `Execute` writes. Empty means all commands; null means no help. |
| `IsVersionRequested` | Whether `Execute` writes the version. |
| `DefaultCommandName` | Name of the default command, or null. |
| `NameToCommand`, `AliasToCommand` | Commands by name and by alias. |
| `TryGetCommand(name, out command)` | Finds a command by name, not by alias. |
| `TryGetOption(commandName, longOptionName, out option)` | Finds an option by command name and long option name. |
| `ShowHelp(commandName)`, `ShowVersion(prefix)` | Writes help or the version now. |
| `ShowCommandList(maxColumnWidth)` | Writes the command names in columns. |
| `AddErrorMessage(message)` | Adds an error to the next help output. The next parse clears it. |

The error texts are only written by `Execute` and `ShowHelp`; no property returns them. To check whether an option was supplied, use `command.OptionSet.LongNameToOption["count"].IsValueSet`.

### Parser Settings

`SimpleParserOptions` has no public constructor. Change `SimpleParserOptions.Standard` with a `with` expression, and pass the result to `Build`.

| Property | Default | Meaning |
| --- | --- | --- |
| `ServiceProvider` | `null` | Creates command objects. See [Dependency Injection](#dependency-injection). |
| `RequireCommandName` | `false` | Requires a command name or alias. There is no default command. |
| `RejectUnknownOptionNames` | `false` | Makes unknown option names an error. In nested options, they are always errors. |
| `AllowPositionalRequiredOptions` | `true` | Lets the names of required options be omitted. |
| `GenerateAliases` | `false` | Creates missing aliases from initials (`remove-file` becomes `rf`), and enables `h` for help. |
| `ReadCommandFromEnvironment` | `true` | Lets the environment variable `Command` select the command. See [Environment](#environment). |
| `ArgumentDelimiter` | `"""` | Delimiter for values that contain quotes. An empty string disables it. |
| `DisplayUsage` | `true` | Shows the usage line in help. |
| `DisplayCommandListAsHelp` | `false` | Shows the command names in one line, without details, in the help for all commands. |
| `SuppressConsoleOutput` | `false` | Turns off all output of the parser. Output of commands is not affected. |

`SimpleParserOptions.CommandNameRequired` and `SimpleParserOptions.UnknownOptionNamesRejected` are presets with one of these settings enabled.

### Several Commands in One Line

The parser reads one command. Split the text at `|` to run several:

```csharp
foreach (var line in "greet Ada | greet Grace -count 2".SplitCommandLines())
{
    await parser.ParseAndExecute(line);
}
```

A `|` inside quotes or braces does not split the text. An empty part, as in `a || b`, becomes an empty string, which runs the default command. Skip it if you do not want that.

### Options Without Commands

`TryParseOptions` fills an options object when the application has no commands:

```csharp
var builder = new SimpleParserBuilder(); // Register nested types here with AddOptionsType<TOptions>().
if (builder.TryParseOptions<GreetOptions>(args, out var options))
{
    Console.WriteLine(options.Name);
}
```

It accepts a `string[]` or a `string`. It returns `false` only if a required value is missing or the object cannot be created. **Unknown options, extra values, and invalid values are ignored**, also in nested options, and there is no help. To report errors or show help, use one command instead: it is the default command, so its name can be omitted.

Pass an existing object as the third argument to update it. Omitted options keep their values, but required options must be supplied again. If the method returns `false`, the object may be partly updated.

### Dependency Injection

Set `ServiceProvider` to create commands with constructor injection. Register the command classes in the container too:

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton(TimeProvider.System);
services.AddTransient<TimeCommand>();
using var provider = services.BuildServiceProvider();

var parser = new SimpleParserBuilder()
    .AddCommand<TimeCommand>()
    .Build(SimpleParserOptions.Standard with { ServiceProvider = provider });

await parser.ParseAndExecute(args);

[SimpleCommand("time", Description = "Print the current time.")]
public class TimeCommand(TimeProvider timeProvider) : ISimpleCommand
{
    public Task Execute(string[] args, CancellationToken cancellationToken)
    {
        Console.WriteLine(timeProvider.GetLocalNow());
        return Task.CompletedTask;
    }
}
```

- A parser requests each command once, even if it is registered as transient. It never disposes command objects; that is the task of the provider.
- For scoped services, create a scope, set its `ServiceProvider`, and build a parser for that scope. Do not use the parser after the scope is disposed.
- If the provider has an `Arc.Unit.IConsoleService`, the parser writes to it instead of `Console.Out`.

### Command Groups

A command group has child commands, such as `db list` and `db add`. Set `IsCommandGroup = true` and pass the arguments to another parser:

```csharp
[SimpleCommand("db", Description = "Database commands.", IsCommandGroup = true)]
public class DbCommand : ISimpleCommand
{
    private readonly SimpleParser parser = new SimpleParserBuilder()
        .AddCommand<DbListCommand>()
        .AddCommand<DbAddCommand, DbAddOptions>()
        .Build(SimpleParserOptions.Standard with
        {
            RequireCommandName = true,
            RejectUnknownOptionNames = true,
        });

    public async Task Execute(string[] args, CancellationToken cancellationToken)
    {
        if (!this.parser.Parse(args))
        {
            Environment.ExitCode = 1;
        }

        await this.parser.Execute(cancellationToken); // Runs the child command, or writes errors or help.
    }
}
```

- Register only `DbCommand` in the main parser. `db list` runs a child command, `db help` shows all child commands, and `db help add` shows the help of one child.
- The main parser does not check the arguments of child commands: its `Parse` returns `true` for `db lst`. The group must handle such errors, as shown above.
- The child parser has its own settings. It does not inherit those of the main parser.

With Arc.Unit, use `SimpleCommandGroup<TSelf>` as shown below.

### Arc.Unit

The extension methods in `UnitCommandExtensions` register a command in Arc.Unit, in dependency injection, and for the parser in one call:

```csharp
using Arc.Unit;

var builder = new UnitBuilder().Configure(context =>
{
    context.AddCommand<GreetCommand, GreetOptions>();
    context.AddCommand<DbCommand>();
    context.GetSimpleCommandGroup<DbCommand>().AddCommand<DbListCommand>(); // db list
});

var unit = builder.Build();
await unit.Context.CreateSimpleParser().ParseAndExecute(args);

[SimpleCommand("db", IsCommandGroup = true)]
public class DbCommand : SimpleCommandGroup<DbCommand>
{
    public DbCommand(SimpleCommandRegistry registry, UnitContext context)
        : base(registry, context, "list") // "db" without arguments runs "db list".
    {
    }
}
```

| Register in `Configure` | Create the parser from `unit.Context` | Commands |
| --- | --- | --- |
| `context.AddCommand<TCommand, TOptions>()` | `CreateSimpleParser()` | Top-level commands |
| `context.AddSubcommand<TCommand, TOptions>()` | `CreateSimpleSubcommandParser()` | A separate list of subcommands |
| `context.GetSimpleCommandGroup<TParentCommand>().AddCommand<TCommand, TOptions>()` | `CreateSimpleParser<TParentCommand>()` | Children of one command |

- Each method also has a form with only `TCommand`, and takes an optional `ServiceLifetime` (default: `Scoped`).
- Register nested options types with `context.AddOptionsType<TOptions>()`.
- Use these generic methods in `Configure`. `context.AddCommand(typeof(TCommand))` of Arc.Unit does not register the command for the parser, and registration after `Configure` throws an exception.
- The parser uses the service provider of the unit. To use a scope, pass `SimpleParserOptions.Standard with { ServiceProvider = scope.ServiceProvider }`.
- A `SimpleCommandGroup` requires a command name, rejects unknown option names, and shows only command names as help. Pass `parserOptions` to its constructor to change this. It writes the errors of child commands, but does not set an exit code.

### Trimming and NativeAOT

Applications that use `SimpleParserBuilder` or the Arc.Unit extension methods can be trimmed and published with NativeAOT. Register all commands and nested options types, as shown above:

```shell
dotnet publish -c Release -r win-x64 -p:PublishAot=true
```

NativeAOT needs the native build tools of the platform. See the [prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/).

The following members use runtime reflection instead of registration, and cause trimming warnings. Use them only in applications that are not trimmed: the constructor `SimpleParser(IEnumerable<Type>, ...)`, the static methods `SimpleParser.ParseAndExecute` and `SimpleParser.TryParseOptions`, and the `SimpleCommandGroup` constructor without a registry or builder.

```csharp
await SimpleParser.ParseAndExecute([typeof(GreetCommand)], args); // Not for trimming or NativeAOT
```

### Helper Methods

`SimpleParserHelper` contains the text functions of the parser:

| Method | Result |
| --- | --- |
| `SplitCommandLines(commandLine)` | The command lines of a text. See [Several Commands in One Line](#several-commands-in-one-line). |
| `SplitArguments(commandLine)` | Tokens of a command line. Quotes and braces are kept. |
| `PeekCommandName(commandLine)` | The first word, or an empty string if it starts with `-`. |
| `IsOptionName(text)` | Whether the text is read as an option name. |
| `TryGetAndRemoveOptionValue(ref args, optionName, out value)` | Reads an option and removes it from an array before parsing. |
| `AppendEnvironmentVariable(ref args, variableName)` | Appends the value of an environment variable to an array or a string. |
| `GetCommandLineArguments()` | Arguments of the current process as one string. |

The other methods are small text functions: `SplitAtWhitespace`, `JoinWithSpace`, `TrimQuotes`, `TrimQuotesAndBraces`, `UnwrapDoubleQuotes`, `UnwrapBraces`, `ProcessArgument`, `ExtractArguments`, and `CreateAliasFromCommandName`. See their documentation comments.

## Notes

### Common Mistakes

| Mistake | Result | Correct usage |
| --- | --- | --- |
| `[SimpleOption("--name")]` | The option is never matched. | `[SimpleOption("name")]` |
| `-verbose` without a value | Parsing fails. | `-verbose true` |
| `--name=value` | It is read as an unknown option name. | `-name value` |
| `parser.Parse(string.Join(' ', args))` | Values that contain spaces are split. | `parser.Parse(args)` |
| An option of type `DateTime`, `Guid`, `Uri`, and so on | `Build` throws "is not registered". If you add `AddOptionsType<DateTime>()`, values such as `2026-01-01` are errors. | A `string` option that the command converts |
| A nested options type is not registered | `Build` throws "is not registered". | `AddOptionsType<TOptions>()` |
| `required` members or a positional record as an options type | Compile error, because the type does not satisfy `new()`. | `IsRequired = true` and an initial value |
| `new SimpleParserOptions { ... }` | Compile error, because the constructor is not public. | `SimpleParserOptions.Standard with { ... }` |
| Expecting an error for an unknown command name | The default command runs. | `RequireCommandName = true` |
| Expecting an error for extra values | They are passed in `args`. | Check `args` in the command. |

### Exceptions

- `Build` and `CreateSimpleParser` throw `InvalidOperationException` for invalid declarations: a missing `[SimpleCommand]`, duplicate names, an unregistered nested type, a missing parameterless constructor, a type nested in itself, or a computed property without a setter.
- `Parse` returns `false` for invalid input. It throws only if your own code throws, such as a property setter. Check values in `Execute`, not in setters.
- `Execute` passes on exceptions from commands, including `OperationCanceledException`.

### State and Concurrency

- A parser stores the result of the latest parse. Do not parse again until the command has finished.
- Do not share a parser between concurrent operations. Create one for each with `Build`; a builder can create any number of parsers.
- Do not use a builder from several threads at the same time.

### Environment

- If the input has no command name, the environment variable `Command` can select the command. Set `ReadCommandFromEnvironment = false` if that variable may exist for another purpose.
- `ReadFromEnvironment` uses the option names as they are, and variable names ignore case on Windows. An option named `path` can therefore read `PATH`. Choose names that no other variable uses.

## Other Information

- **API documentation**: all public members have documentation comments. The package contains them in `lib/net11.0/SimpleCommandLine.xml`.
- **Upgrading from 0.46.0 or earlier**: public names changed. See [SimpleCommandLine Name Changes](https://github.com/archi-Doc/SimpleCommandLine/blob/main/doc/SimpleCommandLine%20Name%20Changes.md).
- **Performance**: build a parser once and reuse it. Parsing allocates little more than the options object and its strings. See the [measurements](https://github.com/archi-Doc/SimpleCommandLine/blob/main/Benchmarks/README.md).
- **Samples**: [QuickStart](https://github.com/archi-Doc/SimpleCommandLine/tree/main/QuickStart) is a small application. [Playground](https://github.com/archi-Doc/SimpleCommandLine/tree/main/Playground) uses Arc.Unit, DryIoc, and Tinyhand.
- **License**: MIT. See [LICENSE](https://github.com/archi-Doc/SimpleCommandLine/blob/main/LICENSE).

To build and test the repository:

```shell
dotnet build SimpleCommandLine.slnx -c Release
dotnet test --project xUnitTest/xUnitTest.csproj -c Release
dotnet run --project Benchmarks/Benchmarks.csproj -c Release
```

The tests cover 99% of the lines and branches of the library. To measure the coverage:

```shell
dotnet test --project xUnitTest/xUnitTest.csproj -c Release --coverage --coverage-settings xUnitTest/coverage.config --coverage-output-format cobertura --coverage-output "$PWD/artifacts/coverage/coverage.cobertura.xml"
```

`Tests/NativeAotTest` checks the library in a native executable. CI runs it on Windows and Linux:

```shell
dotnet publish Tests/NativeAotTest/NativeAotTest.csproj -c Release -r win-x64 -o artifacts/native-aot
./artifacts/native-aot/NativeAotTest.exe --require-aot
```
