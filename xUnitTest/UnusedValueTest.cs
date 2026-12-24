// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Arc;
using SimpleCommandLine;
using Tinyhand;
using Xunit;

namespace xUnitTest;

/// <summary>
/// Tests that a part of a value which cannot be used is an error, instead of being lost.
/// </summary>
[Collection("Console")]
public class UnusedValueTest
{
    private static readonly SimpleParserOptions Settings = SimpleParserOptions.Standard with { ReadCommandFromEnvironment = false, DisplayUsage = false };

    [Theory]
    [InlineData("example.com", "Value 'example.com' does not belong to an option of")]
    [InlineData("{example.com}", "Value 'example.com' does not belong to an option of")]
    [InlineData("{-host a extra}", "Value 'extra' does not belong to an option of")]
    [InlineData("{extra -host a}", "Value 'extra' does not belong to an option of")]
    [InlineData("{-host a, b, c}", "Value 'b' does not belong to an option of", "Value 'c' does not belong to an option of")]
    [InlineData("{-host \"a b\" c}", "Value 'c' does not belong to an option of")]
    [InlineData("{\"\"}", "Value '\"\"' does not belong to an option of")]
    [InlineData("{{-host a}}", "Value '{-host a}' does not belong to an option of")]
    [InlineData("{-hst a}", "Option 'hst' is not found in")]
    [InlineData("{-hst}", "Option 'hst' is not found in")]
    [InlineData("{-host a -hst b -prt 5}", "Option 'hst' is not found in", "Option 'prt' is not found in")]
    [InlineData("{-hst a b}", "Option 'hst' is not found in", "Value 'b' does not belong to an option of")]
    [InlineData("{-host a|-port 5}", "Value '|' does not belong to an option of")]
    [InlineData("{-host a |}", "Value '|' does not belong to an option of")]
    [InlineData("{|}", "Value '|' does not belong to an option of")]
    public void NestedValuesWhichDoNotBelongToAnOptionAreErrors(string value, params string[] expected)
    {
        var errors = expected.Select(x => $"{x} Type: {typeof(ServerOptions)}").Append($"Could not convert '{value}' to Type 'ServerOptions' (-server {value})");
        foreach (var reject in new[] { false, true })
        {// Not affected by RejectUnknownOptionNames
            var settings = Settings with { RejectUnknownOptionNames = reject };
            foreach (var parser in new[] { CreateBuilder().Build(settings), new SimpleParser([typeof(ConnectCommand)], settings) })
            {
                Assert.False(parser.Parse($"connect -server {value}"));
                Assert.Null(parser.CurrentCommand);
                Assert.Equal(errors, GetErrors(parser));
                Assert.False(parser.Parse(["connect", "-server", value]));
                Assert.Equal(errors, GetErrors(parser));
            }
        }
    }

    [Theory]
    [InlineData("{}", "localhost", 80)]
    [InlineData("{ }", "localhost", 80)]
    [InlineData("{,}", "localhost", 80)]
    [InlineData("{-port 5}", "localhost", 5)]
    [InlineData("{-host a, -port 5}", "a", 5)]
    [InlineData("{-host 'a|b' -port 5}", "a|b", 5)]
    [InlineData("{-host \"-hst a\"}", "-hst a", 80)]
    [InlineData("{-host a -host b}", "b", 80)]
    public void NestedValuesOfOptionsAreAccepted(string value, string host, int port)
    {
        var parser = CreateBuilder().Build(Settings);
        Assert.True(parser.Parse($"connect -server {value} rest"));
        Assert.Equal((host, port), GetServer(parser));
        Assert.Equal(["rest"], parser.CurrentCommand!.OptionSet.RemainingArguments!);
        Assert.Empty(parser.CurrentCommand.OptionSet.LongNameToOption["server"].NestedOptionSet!.RemainingArguments!);
        Assert.True(parser.Parse(["connect", "-server", value]));
        Assert.Equal((host, port), GetServer(parser));
    }

    [Fact]
    public void ArgumentsOfACommandAreStillPassedToIt()
    {
        var parser = CreateBuilder().Build(Settings);
        Assert.True(parser.Parse("connect a -server {-host b} -unknown c {-host d} | ignored"));
        Assert.Equal(("b", 80), GetServer(parser));
        Assert.Equal(["a", "-unknown", "c", "{-host d}"], parser.CurrentCommand!.OptionSet.RemainingArguments!);
        Assert.True(parser.Parse("connect | ignored"));
        Assert.Empty(parser.CurrentCommand!.OptionSet.RemainingArguments!);
        Assert.False(parser.Parse("connect -server | {-host a}"));
        Assert.Equal(["No corresponding value found for option 'server'"], GetErrors(parser));
        Assert.True(parser.Parse("| connect")); // The default command
        Assert.Empty(parser.CurrentCommand!.OptionSet.RemainingArguments!);
    }

    [Theory]
    [InlineData("levels -outer {-server {-host a extra}}", "Value 'extra' does not belong to an option of Type: {ServerOptions}", "Could not convert '{-host a extra}' to Type 'ServerOptions' (-server {-host a extra})", "Could not convert '{-server {-host a extra}}' to Type 'OuterOptions' (-outer {-server {-host a extra}})")]
    [InlineData("levels -outer {-server {-host a} extra}", "Value 'extra' does not belong to an option of Type: {OuterOptions}", "Could not convert '{-server {-host a} extra}' to Type 'OuterOptions' (-outer {-server {-host a} extra})")]
    [InlineData("levels -point 5", "Value '5' does not belong to an option of Type: {PointOptions}", "Could not convert '5' to Type 'PointOptions?' (-point 5)")]
    [InlineData("require example.com", "Value 'example.com' does not belong to an option of Type: {ServerOptions}", "Could not convert 'example.com' to Type 'ServerOptions' (server)", "Value is required for option 'server' <RequireOptions>")]
    [InlineData("require {-host a} -optional {a 5 b}", "Value 'b' does not belong to an option of Type: {PairOptions}", "Could not convert '{a 5 b}' to Type 'PairOptions' (-optional {a 5 b})")]
    public void ValuesAreCheckedInEveryNestedOption(string commandLine, params string[] expected)
    {
        var parser = CreateBuilder().Build(Settings);
        Assert.False(parser.Parse(commandLine));
        Assert.Equal(expected.Select(x => x.Replace("{ServerOptions}", typeof(ServerOptions).ToString()).Replace("{OuterOptions}", typeof(OuterOptions).ToString()).Replace("{PointOptions}", typeof(PointOptions).ToString()).Replace("{PairOptions}", typeof(PairOptions).ToString())), GetErrors(parser));
    }

    [Fact]
    public void EnvironmentVariablesAreChecked()
    {
        const string Name = "SIMPLECOMMANDLINE_TEST_UNUSED_VALUE";
        var parser = CreateBuilder().Build(Settings);
        try
        {
            Environment.SetEnvironmentVariable(Name, "{-x 1}");
            Assert.True(parser.Parse("environment"));
            Assert.Equal(1, ((EnvironmentOptions)parser.CurrentCommand!.OptionSet.Instance!).Point.X);

            Environment.SetEnvironmentVariable(Name, "{-x 1 2}");
            Assert.False(parser.Parse("environment"));
            Assert.Equal([$"Value '2' does not belong to an option of Type: {typeof(PointOptions)}", $"Could not convert the environment value for option '{Name}' to Type 'PointOptions'."], GetErrors(parser));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedOptionsOfACommandGroupAreChecked(bool rejectUnknownOptionNames)
    {
        var parser = CreateBuilder().Build(Settings with { RejectUnknownOptionNames = rejectUnknownOptionNames });
        Assert.True(parser.Parse("group -server {-host a} child -unknown {-hst b}")); // An unknown option can belong to the child command.
        Assert.Equal(("a", 80), GetServer(parser));
        Assert.Equal(["child", "-unknown", "{-hst b}"], parser.CurrentCommand!.OptionSet.RemainingArguments!);
        Assert.False(parser.Parse("group -server {-hst a} child"));
        Assert.Equal([$"Option 'hst' is not found in Type: {typeof(ServerOptions)}", "Could not convert '{-hst a}' to Type 'ServerOptions' (-server {-hst a})"], GetErrors(parser));
        Assert.False(parser.Parse("group -server example.com child"));
    }

    [Fact]
    public void LowLevelMethodsCanAcceptUnusedValues()
    {
        var parser = CreateBuilder().Build(Settings);
        var optionSet = parser.NameToCommand["connect"].OptionSet;
        var option = optionSet.LongNameToOption["server"];
        var nested = option.NestedOptionSet!;
        var options = (ConnectOptions)optionSet.Instance!;

        Assert.True(optionSet.Parse(["-server", "{-host a -hst b c | d}"], 0, true));
        Assert.Equal("a", options.Server.Host);
        Assert.Equal(["-hst", "b", "c"], nested.RemainingArguments!);
        Assert.False(optionSet.Parse(["-server", "{-host b c}"], 0, false));
        Assert.Null(nested.RemainingArguments);

        Assert.True(option.Parse("{-host c d}", options, true));
        Assert.Equal("c", options.Server.Host);
        Assert.False(option.Parse("{-host e f}", options, false));
        Assert.Equal("c", options.Server.Host); // Not changed
        Assert.Same(options.Server, nested.Instance);

        Assert.True(nested.Parse(["-host", "g", "h"], 0, true));
        Assert.Equal(["h"], nested.RemainingArguments!);
        Assert.False(nested.Parse(["-host", "g", "h"], 0, false));
        Assert.False(nested.Parse(["-host", "g", "|", "h"], 0, false));
        Assert.True(nested.Parse(["h", "-host", "g"], 1, false)); // Skips the first value.
        Assert.False(nested.Parse(["-host", "h"], 1, false)); // The first value is not the value of an option.
    }

    [Theory]
    [InlineData("-server example.com", "localhost")]
    [InlineData("-server {-host a extra} extra", "a")]
    [InlineData("-server {-hst a}", "localhost")]
    [InlineData("-server {-host a | -host b} | -server {}", "a")]
    public void StandaloneOptionsIgnoreUnusedValues(string commandLine, string host)
    {
        Assert.True(CreateBuilder().TryParseOptions<ConnectOptions>(commandLine, out var options));
        Assert.Equal(host, options.Server.Host);
        Assert.True(SimpleParser.TryParseOptions<ConnectOptions>(commandLine, out options));
        Assert.Equal(host, options.Server.Host);
    }

    [Theory]
    [InlineData("texts", "{a, b}", "a+b")]
    [InlineData("texts", "{a b;c}", "a+b+c")]
    [InlineData("texts", "{a|b}", "a|b")]
    [InlineData("texts", "{a, b,}", "a+b")]
    [InlineData("texts", "{\r\n  a\r\n  b\r\n}", "a+b")]
    [InlineData("texts", "{\"C#\", '//a', \"/*b*/\", \"&i32\"}", "C#+//a+/*b*/+&i32")]
    [InlineData("texts", "{C#, F#}", null)] // Comments
    [InlineData("texts", "{#a, b}", null)]
    [InlineData("texts", "{https://example.com, b}", null)]
    [InlineData("texts", "{a /* b */, c}", null)]
    [InlineData("texts", "{&i32 a}", null)] // A modifier
    [InlineData("texts", "{a, b} c", null)]
    [InlineData("texts", "{a} {b}", null)]
    [InlineData("texts", "{a, {b}}", null)]
    [InlineData("texts", "a", null)]
    [InlineData("numbers", "{1, -2}", "1+-2")]
    [InlineData("numbers", "{1, x}", null)]
    [InlineData("numbers", "{1} 2", null)]
    [InlineData("numbers", "{1, 2 # 3}", null)]
    [InlineData("numbers", "1", null)]
    [InlineData("integer", "123", "123")]
    [InlineData("integer", "1 2", null)]
    [InlineData("integer", "x", null)]
    [InlineData("uri", "example.com", "example.com")]
    [InlineData("uri", "'https://example.com'", "https://example.com/")]
    [InlineData("uri", "https://example.com", null)]
    [InlineData("time", "'2026-01-02'", "2026-01-02")]
    [InlineData("time", "2026-01-02", null)]
    [InlineData("id", "0f8fad5b-d9cb-469f-a165-70867728950e", null)]
    [InlineData("span", "1:00:00", null)]
    [InlineData("tag", "a", "a")] // Parsed by the type itself.
    [InlineData("tag", "a#b // c", "a#b // c")]
    [InlineData("tag", "{Name=a}", "a")]
    [InlineData("tag", "{Name=\"a#b\"}", "a#b")]
    [InlineData("tag", "{Name=a /* b */}", null)]
    public void TinyhandValuesAreUsedCompletely(string name, string value, string? expected)
    {
        var parser = CreateBuilder().Build(Settings);
        Assert.Equal(expected is not null, parser.Parse(["tinyhand", $"-{name}", value]));
        if (expected is null)
        {
            var option = parser.NameToCommand["tinyhand"].OptionSet.LongNameToOption[name];
            Assert.Equal([$"Could not convert '{value}' to Type '{option.DeclaredType.Name}' (-{name} {value})"], GetErrors(parser));
        }
        else
        {
            Assert.Equal(expected, ((TinyhandValueOptions)parser.CurrentCommand!.OptionSet.Instance!).GetText(name));
        }

        Assert.True(CreateBuilder().TryParseOptions<TinyhandValueOptions>([$"-{name}", value], out _)); // Ignores the error.
    }

    [Fact]
    public void LongTinyhandValuesAreChecked()
    {
        var expected = Enumerable.Range(0, 1_000).ToArray(); // Longer than the stack buffer.
        var values = string.Join(", ", expected);
        var parser = CreateBuilder().Build(Settings);
        Assert.True(parser.Parse($"tinyhand -numbers {{{values}}}"));
        Assert.Equal(expected, ((TinyhandValueOptions)parser.CurrentCommand!.OptionSet.Instance!).Numbers);
        Assert.False(parser.Parse($"tinyhand -numbers {{{values} /* 1 */}}"));
        Assert.False(parser.Parse(["tinyhand", "-numbers", $"{{{values}}} 1"]));
    }

    [Theory]
    [InlineData("{red, 5}", "red", 5)] // An array of Tinyhand
    [InlineData("{red}", "red", 0)]
    [InlineData("{\"-size\", 5}", "-size", 5)]
    [InlineData("{-size 5}", "", 5)] // Options
    [InlineData("{ -size 5 -color red }", "red", 5)]
    [InlineData("{-color #fff}", "#fff", 0)]
    [InlineData("{-color}", null, 0)]
    [InlineData("{-colr red}", null, 0)]
    [InlineData("{-size 5 red}", null, 0)]
    public void OptionNamesAreNotReadAsATinyhandArray(string value, string? color, int size)
    {
        var parser = CreateBuilder().Build(Settings);
        Assert.Equal(color is not null, parser.Parse(["tinyhand", "-paint", value]));
        if (color is not null)
        {
            var paint = ((TinyhandValueOptions)parser.CurrentCommand!.OptionSet.Instance!).Paint;
            Assert.Equal((color, size), (paint.Color, paint.Size));
            Assert.Same(paint, parser.CurrentCommand.OptionSet.LongNameToOption["paint"].NestedOptionSet!.Instance);
        }
    }

    private static SimpleParserBuilder CreateBuilder()
        => new SimpleParserBuilder()
            .AddCommand<ConnectCommand, ConnectOptions>()
            .AddCommand<LevelsCommand, LevelsOptions>()
            .AddCommand<RequireCommand, RequireOptions>()
            .AddCommand<EnvironmentCommand, EnvironmentOptions>()
            .AddCommand<GroupCommand, ConnectOptions>()
            .AddCommand<TinyhandValueCommand, TinyhandValueOptions>()
            .AddOptionsType<ServerOptions>()
            .AddOptionsType<OuterOptions>()
            .AddOptionsType<PointOptions>()
            .AddOptionsType<PairOptions>()
            .AddOptionsType<string[]>()
            .AddOptionsType<int[]>()
            .AddOptionsType<Int128>()
            .AddOptionsType<Uri>()
            .AddOptionsType<DateTime>()
            .AddOptionsType<Guid>()
            .AddOptionsType<TimeSpan>()
            .AddOptionsType<TagValue>()
            .AddOptionsType<PaintValue>();

    private static (string Host, int Port) GetServer(SimpleParser parser)
    {
        var server = ((ConnectOptions)parser.CurrentCommand!.OptionSet.Instance!).Server;
        return (server.Host, server.Port);
    }

    private static string[] GetErrors(SimpleParser parser)
    {
        var previous = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            parser.ShowHelp();
        }
        finally
        {
            Console.SetOut(previous);
        }

        // Error: command line
        //   message
        //
        // Help
        var text = output.ToString();
        text = text[(text.IndexOf(parser.OriginalCommandLine) + parser.OriginalCommandLine.Length)..];
        return text[..text.IndexOf(Environment.NewLine + Environment.NewLine)].Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
    }

    public class ServerOptions
    {
        [SimpleOption("host")]
        public string Host { get; set; } = "localhost";

        [SimpleOption("port")]
        public int Port { get; set; } = 80;
    }

    public class ConnectOptions
    {
        [SimpleOption("server")]
        public ServerOptions Server { get; set; } = new();
    }

    [SimpleCommand("connect", IsDefault = true)]
    public class ConnectCommand : ISimpleCommand<ConnectOptions>
    {
        public Task Execute(ConnectOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SimpleCommand("group", IsCommandGroup = true)]
    public class GroupCommand : ISimpleCommand<ConnectOptions>
    {
        public Task Execute(ConnectOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class OuterOptions
    {
        [SimpleOption("server")]
        public ServerOptions Server { get; set; } = new();
    }

    public struct PointOptions
    {
        [SimpleOption("x")]
        public int X { get; set; }
    }

    public class LevelsOptions
    {
        [SimpleOption("outer")]
        public OuterOptions Outer { get; set; } = new();

        [SimpleOption("point")]
        public PointOptions? Point { get; set; }
    }

    [SimpleCommand("levels")]
    public class LevelsCommand : ISimpleCommand<LevelsOptions>
    {
        public Task Execute(LevelsOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class PairOptions
    {
        [SimpleOption("first", IsRequired = true)]
        public string First { get; set; } = string.Empty;

        [SimpleOption("second", IsRequired = true)]
        public int Second { get; set; }
    }

    public class RequireOptions
    {
        [SimpleOption("server", IsRequired = true)]
        public ServerOptions Server { get; set; } = new();

        [SimpleOption("optional")]
        public PairOptions Optional { get; set; } = new();
    }

    [SimpleCommand("require")]
    public class RequireCommand : ISimpleCommand<RequireOptions>
    {
        public Task Execute(RequireOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class EnvironmentOptions
    {
        [SimpleOption("SIMPLECOMMANDLINE_TEST_UNUSED_VALUE", ReadFromEnvironment = true)]
        public PointOptions Point { get; set; }
    }

    [SimpleCommand("environment")]
    public class EnvironmentCommand : ISimpleCommand<EnvironmentOptions>
    {
        public Task Execute(EnvironmentOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class TinyhandValueOptions
    {
        [SimpleOption("texts")]
        public string[] Texts { get; set; } = [];

        [SimpleOption("numbers")]
        public int[] Numbers { get; set; } = [];

        [SimpleOption("integer")]
        public Int128 Integer { get; set; }

        [SimpleOption("uri")]
        public Uri Uri { get; set; } = new("about:blank");

        [SimpleOption("time")]
        public DateTime Time { get; set; }

        [SimpleOption("id")]
        public Guid Id { get; set; }

        [SimpleOption("span")]
        public TimeSpan Span { get; set; }

        [SimpleOption("tag")]
        public TagValue Tag { get; set; } = new();

        [SimpleOption("paint")]
        public PaintValue Paint { get; set; } = new();

        public string GetText(string name) => name switch
        {
            "texts" => string.Join('+', this.Texts),
            "numbers" => string.Join('+', this.Numbers),
            "integer" => this.Integer.ToString(),
            "uri" => this.Uri.ToString(),
            "time" => this.Time.ToString("yyyy-MM-dd"),
            _ => this.Tag.Name,
        };
    }

    [SimpleCommand("tinyhand")]
    public class TinyhandValueCommand : ISimpleCommand<TinyhandValueOptions>
    {
        public Task Execute(TinyhandValueOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

[TinyhandObject]
public partial class PaintValue
{
    [Key(0)]
    [SimpleOption("color")]
    public string Color { get; set; } = string.Empty;

    [Key(1)]
    [SimpleOption("size")]
    public int Size { get; set; }
}

[TinyhandObject(ImplicitMemberNameAsKey = true)]
public partial class TagValue : IStringConvertible<TagValue>
{
    public static int MaxStringLength => -1;

    public string Name { get; set; } = string.Empty;

    public static bool TryParse(ReadOnlySpan<char> source, out TagValue? result, out int charsRead, IConversionOptions? conversionOptions = default)
    {
        result = new() { Name = source.ToString() };
        charsRead = source.Length;
        return true;
    }

    public int GetStringLength() => this.Name.Length;

    public bool TryFormat(Span<char> destination, out int charsWritten, IConversionOptions? conversionOptions = default)
    {
        var success = this.Name.TryCopyTo(destination);
        charsWritten = success ? this.Name.Length : 0;
        return success;
    }
}
