// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimpleCommandLine;
using Xunit;

namespace xUnitTest;

public class CommandResolutionTest
{
    private static readonly SimpleParserOptions Settings = SimpleParserOptions.Standard with
    {
        ReadCommandFromEnvironment = false,
        SuppressConsoleOutput = true,
    };

    [Fact]
    public void EmptyArgumentIsAValueOfAnUnnamedCommand()
    {
        var parser = new SimpleParserBuilder().AddCommand<UnnamedCommand, RequiredTextOptions>().AddCommand<ReviewRegressionTest.AliasCommand>().Build(Settings);
        Assert.Equal(string.Empty, parser.DefaultCommandName);
        Assert.True(parser.Parse([string.Empty]));
        Assert.Equal(string.Empty, GetText(parser));
        Assert.Empty(parser.CurrentCommand!.OptionSet.RemainingArguments!);
        Assert.True(parser.Parse(["value", string.Empty]));
        Assert.Equal("value", GetText(parser));
        Assert.Equal([string.Empty], parser.CurrentCommand.OptionSet.RemainingArguments!);
        Assert.True(parser.Parse("\"\" tail"));
        Assert.Equal(string.Empty, GetText(parser));
        Assert.Equal(["tail"], parser.CurrentCommand.OptionSet.RemainingArguments!);
        Assert.False(parser.Parse(string.Empty)); // The required value is missing.
        Assert.True(parser.Parse("alias"));
        Assert.Equal("alias", parser.CurrentCommand!.CommandName);

        static string GetText(SimpleParser parser) => ((RequiredTextOptions)parser.CurrentCommand!.OptionSet.Instance!).Text;
    }

    [Theory]
    [InlineData(false, "ta")]
    [InlineData(true, "ta")]
    public void AliasesAreTrimmed(bool generateAliases, string alias)
    {
        var parser = new SimpleParserBuilder().AddCommand<DefaultCommand>().AddCommand<TrimmedAliasCommand>().AddCommand<BlankAliasCommand>().AddCommand<NullAliasCommand>()
            .Build(Settings with { GenerateAliases = generateAliases });
        Assert.True(parser.Parse(alias));
        Assert.Equal("trimmed-command", parser.CurrentCommand!.CommandName);
        Assert.Equal(alias, parser.CurrentCommand.Alias);
        Assert.Same(parser.CurrentCommand, parser.AliasToCommand[alias]);

        // Blank and null aliases are the same as no alias.
        Assert.Equal(generateAliases ? "bc" : string.Empty, parser.NameToCommand["blank-command"].Alias);
        Assert.Equal(generateAliases ? "nc" : string.Empty, parser.NameToCommand["null-command"].Alias);
        Assert.False(parser.AliasToCommand.ContainsKey(string.Empty));
        Assert.True(parser.Parse("bc"));
        Assert.Equal(generateAliases ? "blank-command" : "default-command", parser.CurrentCommand!.CommandName);
    }

    [Fact]
    public async Task CommandsMayReturnNoTask()
    {
        var typed = new SimpleParserBuilder().AddCommand<NoTaskCommand>().AddCommand<NoTaskOptionsCommand, RequiredTextOptions>().Build(Settings);
        var reflected = new SimpleParser([typeof(NoTaskCommand), typeof(NoTaskOptionsCommand)], Settings);
        foreach (var parser in new[] { typed, reflected })
        {
            Assert.True(parser.Parse("no-task"));
            await parser.Execute(TestContext.Current.CancellationToken);
            Assert.True(parser.Parse("no-task-options value"));
            await parser.Execute(TestContext.Current.CancellationToken);
            Assert.Equal("value", ((NoTaskOptionsCommand)parser.CurrentCommand!.CommandInstance).Text);
        }
    }

    [Fact]
    public async Task StructuresCanBeOptionsOfACommand()
    {
        var typed = new SimpleParserBuilder().AddCommand<StructureCommand, StructureOptions>().Build(Settings);
        var reflected = new SimpleParser([typeof(StructureCommand)], Settings);
        foreach (var parser in new[] { typed, reflected })
        {
            Assert.True(parser.Parse("structure -number 3 tail"));
            await parser.Execute(TestContext.Current.CancellationToken);
            var command = (StructureCommand)parser.CurrentCommand!.CommandInstance;
            Assert.Equal((3, "tail"), (command.Options.Number, string.Join(' ', command.Args!)));
            Assert.True(parser.Parse("structure")); // The previous value is not retained.
            await parser.Execute(TestContext.Current.CancellationToken);
            Assert.Equal((0, string.Empty), (command.Options.Number, string.Join(' ', command.Args!)));
        }
    }

    [Fact]
    public async Task CommandsCanBeExecutedBeforeParsing()
    {
        var parser = new SimpleParserBuilder().AddCommand<NoTaskOptionsCommand, RequiredTextOptions>().Build(Settings);
        await parser.Execute(TestContext.Current.CancellationToken); // Nothing is parsed.
        var command = parser.NameToCommand["no-task-options"];
        await command.Execute(TestContext.Current.CancellationToken);
        var instance = (NoTaskOptionsCommand)command.CommandInstance;
        Assert.Equal("default", instance.Text);
        Assert.Empty(instance.Args!);
    }

    [Fact]
    public void NullArrayElementsAreEmptyValues()
    {
        var parser = new SimpleParserBuilder().AddCommand<DefaultCommand>().AddCommand<ReviewRegressionTest.TextCommand, ReviewRegressionTest.TextOptions>().Build(Settings);
        Assert.True(parser.Parse(["text", null!, "-text", null!, "tail"]));
        Assert.Equal(string.Empty, ((ReviewRegressionTest.TextOptions)parser.CurrentCommand!.OptionSet.Instance!).Text);
        Assert.Equal([string.Empty, "tail"], parser.CurrentCommand.OptionSet.RemainingArguments!);
        Assert.True(parser.Parse([null!]));
        Assert.Equal("default-command", parser.CurrentCommand!.CommandName);
        Assert.Equal([string.Empty], parser.CurrentCommand.OptionSet.RemainingArguments!);

        var optionSet = parser.NameToCommand["text"].OptionSet;
        Assert.True(optionSet.Parse([null!, "'raw'"], 0, false));
        Assert.Equal([string.Empty, "raw"], optionSet.RemainingArguments!);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(200)]
    public void LongCommandLinesUseEveryToken(int count)
    {
        var parser = new SimpleParserBuilder().AddCommand<ReviewRegressionTest.TextCommand, ReviewRegressionTest.TextOptions>().Build(Settings);
        var values = Enumerable.Range(0, count).Select(x => $"value{x}").ToArray();
        Assert.True(parser.Parse($"text {string.Join(' ', values)} -text 'last value' | ignored"));
        Assert.Equal("last value", ((ReviewRegressionTest.TextOptions)parser.CurrentCommand!.OptionSet.Instance!).Text);
        Assert.Equal(values, parser.CurrentCommand.OptionSet.RemainingArguments!);
        Assert.True(parser.Parse("text short"));
        Assert.Equal(["short"], parser.CurrentCommand.OptionSet.RemainingArguments!);
    }

    [Theory]
    [InlineData("help-option -help value", false)]
    [InlineData("help-option --HELP value", false)]
    [InlineData("help-option help", true)]
    [InlineData("help-short-option -help value", false)]
    [InlineData("help-short-option help", true)]
    [InlineData("default-command -help", true)]
    public void RegisteredHelpOptionsTakePrecedence(string commandLine, bool isHelp)
    {
        var parser = new SimpleParserBuilder().AddCommand<DefaultCommand>().AddCommand<HelpOptionCommand, HelpOptions>().AddCommand<HelpShortOptionCommand, HelpShortOptions>().Build(Settings);
        Assert.True(parser.Parse(commandLine));
        var name = commandLine.Split(' ')[0];
        Assert.Equal(isHelp ? name : null, parser.HelpCommandName);
        Assert.Equal(isHelp ? null : name, parser.CurrentCommand?.CommandName);
        if (!isHelp)
        {
            Assert.Equal("value", parser.CurrentCommand!.OptionSet.Instance switch { HelpOptions x => x.Text, HelpShortOptions x => x.Text, _ => null });
        }
    }

    [Theory]
    [InlineData("h", true)]
    [InlineData("-H", true)]
    [InlineData("h default-command", true)]
    [InlineData("h", false)]
    [InlineData("-h", false)]
    public void HelpAliasRequiresGeneratedAliases(string commandLine, bool generateAliases)
    {
        var parser = new SimpleParserBuilder().AddCommand<DefaultCommand>().Build(Settings with { GenerateAliases = generateAliases });
        Assert.True(parser.Parse(commandLine));
        Assert.Equal(generateAliases ? (commandLine.Contains(' ') ? "default-command" : string.Empty) : null, parser.HelpCommandName);
        Assert.Equal(generateAliases ? null : [commandLine], parser.CurrentCommand?.OptionSet.RemainingArguments);
    }

    [Fact]
    public void NullInputIsHandled()
    {
        Assert.Throws<ArgumentNullException>("commandTypes", () => new SimpleParser(null!));
        var parser = new SimpleParserBuilder().AddCommand<DefaultCommand>().Build(Settings with { ArgumentDelimiter = null! });
        Assert.Equal(string.Empty, parser.ParserOptions.ArgumentDelimiter);
        Assert.Throws<ArgumentNullException>("args", () => parser.Parse((string[])null!));
        Assert.True(parser.Parse((string)null!));
        Assert.Equal(string.Empty, parser.OriginalCommandLine);
        Assert.Empty(parser.CurrentCommand!.OptionSet.RemainingArguments!);
    }

    [Fact]
    public void CommandTypesAreEnumeratedOnce()
    {
        var count = 0;
        var parser = new SimpleParser(Enumerate(), Settings);
        Assert.Equal(["default-command", "alias"], parser.NameToCommand.Keys);
        Assert.Equal(1, count);

        IEnumerable<Type> Enumerate()
        {
            count++;
            yield return typeof(DefaultCommand);
            yield return typeof(ReviewRegressionTest.AliasCommand);
            yield return typeof(DefaultCommand); // The same type is ignored.
        }
    }

    public class RequiredTextOptions
    {
        [SimpleOption("text", IsRequired = true)]
        public string Text { get; set; } = "default";
    }

    [SimpleCommand("")]
    public class UnnamedCommand : ISimpleCommand<RequiredTextOptions>
    {
        public Task Execute(RequiredTextOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SimpleCommand("default-command", IsDefault = true)]
    public class DefaultCommand : ISimpleCommand
    {
        public Task Execute(string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SimpleCommand("trimmed-command", Alias = " ta\t")]
    public class TrimmedAliasCommand : DefaultCommand
    {
    }

    [SimpleCommand("blank-command", Alias = "  ")]
    public class BlankAliasCommand : DefaultCommand
    {
    }

    [SimpleCommand("null-command", Alias = null!)]
    public class NullAliasCommand : DefaultCommand
    {
    }

    [SimpleCommand("no-task")]
    public class NoTaskCommand : ISimpleCommand
    {
        public Task Execute(string[] args, CancellationToken cancellationToken) => null!;
    }

    [SimpleCommand("no-task-options")]
    public class NoTaskOptionsCommand : ISimpleCommand<RequiredTextOptions>
    {
        public string? Text { get; private set; }

        public string[]? Args { get; private set; }

        public Task Execute(RequiredTextOptions options, string[] args, CancellationToken cancellationToken)
        {
            this.Text = options.Text;
            this.Args = args;
            return null!;
        }
    }

    public struct StructureOptions
    {
        [SimpleOption("number")]
        public int Number { get; set; }
    }

    [SimpleCommand("structure")]
    public class StructureCommand : ISimpleCommand<StructureOptions>
    {
        public StructureOptions Options { get; private set; }

        public string[]? Args { get; private set; }

        public Task Execute(StructureOptions options, string[] args, CancellationToken cancellationToken)
        {
            this.Options = options;
            this.Args = args;
            return Task.CompletedTask;
        }
    }

    public class HelpOptions
    {
        [SimpleOption("help")]
        public string Text { get; set; } = string.Empty;
    }

    [SimpleCommand("help-option")]
    public class HelpOptionCommand : ISimpleCommand<HelpOptions>
    {
        public Task Execute(HelpOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class HelpShortOptions
    {
        [SimpleOption("assist", ShortName = "help")]
        public string Text { get; set; } = string.Empty;
    }

    [SimpleCommand("help-short-option")]
    public class HelpShortOptionCommand : ISimpleCommand<HelpShortOptions>
    {
        public Task Execute(HelpShortOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
