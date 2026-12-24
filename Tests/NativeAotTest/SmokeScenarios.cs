// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Arc;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;
using SimpleCommandLine;
using Tinyhand;

namespace NativeAotTest;

public static class SmokeScenarios
{
    public static async Task<int> Run()
    {
        var count = 0;
        var settings = SimpleParserOptions.Standard with { SuppressConsoleOutput = true, ReadCommandFromEnvironment = false };
        var builder = new SimpleParserBuilder()
            .AddCommand<OptionsCommand, Options>()
            .AddCommand<PlainCommand>()
            .AddCommand<InjectedCommand>()
            .AddOptionsType<NestedOptions>()
            .AddOptionsType<SerializedOptions>();
        var services = new ServiceCollection();
        var injected = new InjectedCommand("injected");
        services.AddSingleton(injected);
        using var provider = services.BuildServiceProvider();
        var parser = builder.Build(settings with { ServiceProvider = provider });

        Check(parser.Parse("run -name first -number 12 -field 3 -day friday -mode second -base 7 -hidden secret -nested {-value 9}"), "parse options");
        var options = (Options)parser.CurrentCommand!.OptionSet.Instance!;
        Check(options.Number == 12 && options.Field == 3 && options.Day == DayOfWeek.Friday, "nullable and enum");
        Check(options.Mode == Mode.Second, "application enum metadata");
        Check(options.BaseValue == 7 && options.HiddenValue == "secret", "inherited private members and getter-only backing field");
        Check(options.Nested.Value == 9, "nested options");
        Check(parser.CurrentCommand.OptionSet.Options.Find(x => x.LongName == "hidden")!.PropertyInfo is not null, "private property metadata");
        using var cancellation = new CancellationTokenSource();
        await parser.Execute(cancellation.Token);
        var command = (OptionsCommand)parser.CurrentCommand.CommandInstance;
        Check(ReferenceEquals(command.Received, options) && command.Token == cancellation.Token, "explicit interface execution and token");

        Check(parser.Parse("run -name second -nested {-value 1} -nested {-value 2}"), "repeated nested option");
        options = (Options)parser.CurrentCommand!.OptionSet.Instance!;
        Check(options.Nested.Value == 2, "last nested value wins");
        Check(options.Number is null && options.Day is null && options.BaseValue == 1, "new parse resets defaults");
        Check(!parser.Parse("run -name third -nested {-value 1} -nested {-value invalid}"), "invalid repeated nested value");
        Check(parser.CurrentCommand is null, "failed parse clears command");
        Check(!parser.Parse("run"), "required option");
        Check(parser.Parse("run -name recovered"), "recovery after required error");
        Check(!parser.Parse("run -name x -number invalid"), "invalid nullable value");
        Check(!parser.Parse("run -name x -day invalid"), "invalid enum value");
        Check(parser.Parse("run -name x -number -5"), "negative number");
        Check(parser.Parse("run -name x -serialized {Value=42}"), "Tinyhand serialized value");
        options = (Options)parser.CurrentCommand!.OptionSet.Instance!;
        Check(options.Serialized.Value == 42, "Tinyhand generated formatter");
        Check(!parser.Parse("run -name x -nested {-value 1 extra}"), "unused nested value");
        Check(!parser.Parse("run -name x -nested {-value 1 | -value 2}"), "separator in a nested value");
        Check(!parser.Parse("run -name x -serialized \"{Value=42} extra\""), "unused Tinyhand text");

        var valueParser = new SimpleParserBuilder().AddCommand<ValueCommand, ValueOptions>().AddOptionsType<List<string>>().AddOptionsType<List<int>>().AddOptionsType<DateTime>().AddOptionsType<TagValue>().Build(settings);
        Check(valueParser.Parse("value -texts {a, \"b # c\"} -numbers {1, -2} -time \"'2026-01-02'\" -tag a#b"), "Tinyhand values");
        var values = (ValueOptions)valueParser.CurrentCommand!.OptionSet.Instance!;
        Check(values.Texts is ["a", "b # c"] && values.Numbers is [1, -2], "lists");
        Check(values.Time == new DateTime(2026, 1, 2) && values.Tag.Name == "a#b", "built-in and string-convertible types");
        Check(!valueParser.Parse("value -texts {a # b}"), "Tinyhand comment");
        Check(!valueParser.Parse("value -time 2026-01-02"), "invalid Tinyhand value");

        Check(parser.Parse("plain extra"), "command without options");
        await parser.Execute(cancellation.Token);
        var plain = (PlainCommand)parser.CurrentCommand!.CommandInstance;
        Check(plain.Args is ["extra"] && plain.Token == cancellation.Token, "plain command execution");
        Check(parser.Parse("injected"), "DI command parse");
        await parser.Execute(cancellation.Token);
        Check(injected.Executed && injected.Tag == "injected", "DI command without default constructor");

        Check(parser.Parse("help run") && parser.HelpCommandName == "run", "help dispatch");
        Check(parser.Parse("version") && parser.IsVersionRequested, "version dispatch");
        var oldOutput = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            var helpParser = builder.Build(settings with { SuppressConsoleOutput = false, ServiceProvider = provider });
            helpParser.ShowHelp();
            helpParser.ShowVersion("smoke");
        }
        finally
        {
            Console.SetOut(oldOutput);
        }

        var help = output.ToString();
        Check(help.Contains("Usage:") && help.Contains("-hidden") && help.Contains("{NestedOptions}"), "help with private and nested options");
        Check(help.Contains("smoke "), "version output");

        Check(builder.TryParseOptions<Options>("-name standalone -nested {-value 8}", out var parsed), "standalone options");
        Check(parsed!.Nested.Value == 8, "standalone nested value");
        Check(builder.TryParseOptions("-number 4 -name updated", out var updated, parsed) && ReferenceEquals(parsed, updated), "update existing instance");
        Check(updated!.Number == 4 && updated.Nested.Value == 8, "update preserves unspecified nested value");

        Check(parser.Parse(["run", "-name", "two words", "-number", "42", "", "\"literal\""]), "pre-split native arguments");
        options = (Options)parser.CurrentCommand!.OptionSet.Instance!;
        Check(options.Name == "two words" && options.Number == 42, "array values retain their boundaries");
        Check(parser.CurrentCommand.OptionSet.RemainingArguments is ["", "\"literal\""], "array literals are not normalized again");
        Check(builder.TryParseOptions<Options>(["-name", ""], out var emptyName) && emptyName.Name.Length == 0, "standalone native array overload");
        Check(parser.Parse("run -name quoted -number '5' -mode \"Second\""), "quoted scalar native conversion");
        Check(parser.Parse("run -name 'a\nb' -number '42' | ignored -number invalid"), "first command and normalized value");
        options = (Options)parser.CurrentCommand!.OptionSet.Instance!;
        Check(options.Name == "a b" && options.Number == 42, "span scalar conversion preserves values");
        var delimitedParser = builder.Build(settings with { ServiceProvider = provider, ArgumentDelimiter = "||" });
        Check(delimitedParser.Parse("run -name ||a | b||"), "separator-prefixed custom delimiter");
        Check(((Options)delimitedParser.CurrentCommand!.OptionSet.Instance!).Name == "a | b", "custom delimiter content");
        var deep = new string('{', 100) + "a | b" + new string('}', 100);
        Check(deep.SplitArguments() is [var nestedToken] && nestedToken == deep, "pooled nesting stack");
        Check("||".SplitCommandLines() is ["", "", ""], "empty command segments");
        Check(builder.TryParseOptions<OverriddenOptions>("-value 17", out var overridden) && overridden.Value == 17, "virtual option override metadata");
        Check(builder.TryParseOptions<SetterOverriddenOptions>("-value 5", out var setterOverridden) && setterOverridden.Value == 10, "setter-only override dispatches virtually");
        Check(new SimpleParserBuilder().Build(settings).Parse("help"), "empty native parser help");
        Check(builder.TryParseOptions<object>([], out var emptyOptions) && emptyOptions is not null, "registered empty object options");
        var objectParser = new SimpleParserBuilder().AddCommand<ObjectCommand, object>().Build(settings);
        Check(objectParser.Parse("object"), "empty object command options");
        await objectParser.Execute(cancellation.Token);
        Check(ReferenceEquals(((ObjectCommand)objectParser.CurrentCommand!.CommandInstance).Received, objectParser.CurrentCommand.OptionSet.Instance), "typed object options dispatch");

        var unregistered = new SimpleParserBuilder().AddCommand<OptionsCommand, Options>();
        ExpectInvalid(() => unregistered.Build(), "AddOptionsType", "unregistered nested options fail clearly");
        Check(new SimpleParserBuilder().AddCommand<PlainCommand>().AddCommand<PlainCommand>().Build(settings).NameToCommand.Count == 1, "idempotent command registration");
        var snapshotBuilder = new SimpleParserBuilder().AddCommand<PlainCommand>();
        var snapshot = snapshotBuilder.Build(settings);
        snapshotBuilder.AddCommand<OptionsCommand, Options>();
        Check(snapshot.NameToCommand.Count == 1, "builder snapshot");
        ExpectInvalid(() => snapshotBuilder.Build(settings), "AddOptionsType", "new command invalidates registry snapshot");
        snapshotBuilder.AddOptionsType<NestedOptions>().AddOptionsType<SerializedOptions>();
        Check(snapshotBuilder.Build(settings).Parse("run -name restored"), "new options invalidate registry snapshot");

        ExpectInvalid(() => new SimpleParserBuilder().AddCommand<IndexerCommand, IndexerOptions>().Build(settings), "indexer", "reject indexed properties");
        ExpectInvalid(() => new SimpleParserBuilder().AddCommand<CircularCommand, CircularOptions>().Build(settings), "Circular", "reject circular options");

        var primitiveBuilder = new SimpleParserBuilder();
        Check(primitiveBuilder.TryParseOptions<PrimitiveOptions>("-sbyte -12 -byte 34 -short -1234 -ushort 5678 -int -90000 -uint 90000 -long -1234567890123 -ulong 1234567890123 -bool true -float 1.5 -double -2.25 -decimal 3.75 -char x", out var primitives), "primitive conversion");
        Check(primitives!.SByte == -12 && primitives.Byte == 34 && primitives.Short == -1234 && primitives.UShort == 5678, "small integer values");
        Check(primitives.Int == -90000 && primitives.UInt == 90000 && primitives.Long == -1234567890123 && primitives.ULong == 1234567890123, "large integer values");
        Check(primitives.Bool && primitives.Float == 1.5f && primitives.Double == -2.25 && primitives.Decimal == 3.75m && primitives.Char == 'x', "other primitive values");

        var structureBuilder = new SimpleParserBuilder().AddOptionsType<StructureOptions>().AddOptionsType<PlainStructureOptions?>().AddOptionsType<NestedOptions>();
        Check(structureBuilder.TryParseOptions<StructureRootOptions>("-structure {-text a} -nullable {-number 6 -nested {-value 7}}", out var structures), "structure options");
        Check(structures!.Structure.Number == 5 && structures.Structure.Text == "a", "explicit structure constructor");
        Check(structures.Nullable is { Number: 6, Nested.Value: 7 }, "implicit constructor of a nullable structure");
        Check(structureBuilder.TryParseOptions<StructureRootOptions>(string.Empty, out structures) && structures.Structure.Number == 0 && structures.Nullable is { Number: 0, Nested: not null }, "unspecified structures");
        Check(structureBuilder.TryParseOptions<StructureOptions>("-text b", out var structure) && structure.Number == 5 && structure.Text == "b", "standalone structure");
        var structureParser = structureBuilder.AddCommand<StructureCommand, PlainStructureOptions>().Build(settings);
        Check(structureParser.Parse("structure -number 8"), "structure command options");
        await structureParser.Execute(cancellation.Token);
        Check(((StructureCommand)structureParser.CurrentCommand!.CommandInstance).Received is { Number: 8, Nested: not null }, "structure command execution");

        var unitBuilder = new UnitBuilder();
        unitBuilder.Configure(context => GroupCommand.RegisterAndGetChildGroup(context).AddCommand(typeof(PlainCommand)));
        var unit = unitBuilder.Build();
        var group = new GroupCommand(unit.Context);
        await group.Execute([], cancellation.Token);
        var child = (PlainCommand)group.Parser.CurrentCommand!.CommandInstance;
        Check(child.Token == cancellation.Token, "group forwards cancellation token");
        Check(group.Parser.NameToCommand.Count == 1, "group only contains its own registered commands");
        var outer = new SimpleParserBuilder().AddCommand<GroupCommand>().Build(settings with { ServiceProvider = unit.Context.ServiceProvider });
        Check(outer.Parse("group plain"), "outer group dispatch");
        await outer.Execute(cancellation.Token);
        var resolvedGroup = (GroupCommand)outer.CurrentCommand!.CommandInstance;
        Check(((PlainCommand)resolvedGroup.Parser.CurrentCommand!.CommandInstance).Token == cancellation.Token, "DI group forwards cancellation token");
        return count;

        void Check(bool condition, string description)
        {
            if (!condition)
            {
                throw new InvalidOperationException($"Failed: {description}");
            }

            count++;
        }

        void ExpectInvalid(Action action, string message, string description)
        {
            try
            {
                action();
            }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(message, StringComparison.OrdinalIgnoreCase), description);
                return;
            }

            throw new InvalidOperationException($"Failed: {description} (no exception)");
        }
    }

    private class VirtualOptions
    {
        [SimpleOption("value")]
        public virtual int Value { get; set; }
    }

    private sealed class OverriddenOptions : VirtualOptions
    {
        public override int Value { get; set; }
    }

    private sealed class SetterOverriddenOptions : VirtualOptions
    {
        public override int Value
        {
            set => base.Value = value * 2;
        }
    }

    private class BaseOptions
    {
        [SimpleOption("base")]
        public int BaseValue { get; } = 1;

        [SimpleOption("hidden")]
        private string Hidden { get; set; } = "default";

        public string HiddenValue => this.Hidden;
    }

    private enum Mode
    {
        First,
        Second,
    }

    private sealed class Options : BaseOptions
    {
        [SimpleOption("name", IsRequired = true)]
        public string Name { get; set; } = string.Empty;

        [SimpleOption("number")]
        public int? Number { get; private set; }

        [SimpleOption("field")]
        public int Field = 0;

        [SimpleOption("day")]
        public DayOfWeek? Day { get; set; }

        [SimpleOption("mode")]
        public Mode? Mode { get; set; }

        [SimpleOption("nested")]
        public NestedOptions Nested { get; set; } = new();

        [SimpleOption("serialized")]
        public SerializedOptions Serialized { get; set; } = new("default");
    }

    private sealed class NestedOptions
    {
        [SimpleOption("value")]
        public int Value { get; set; }
    }

    [SimpleCommand("run", Alias = "r")]
    private sealed class OptionsCommand : ISimpleCommand<Options>
    {
        public Options? Received { get; private set; }

        public CancellationToken Token { get; private set; }

        Task ISimpleCommand<Options>.Execute(Options options, string[] args, CancellationToken cancellationToken)
        {
            this.Received = options;
            this.Token = cancellationToken;
            return Task.CompletedTask;
        }
    }

    [SimpleCommand("object")]
    private sealed class ObjectCommand : ISimpleCommand<object>
    {
        public object? Received { get; private set; }

        public Task Execute(object options, string[] args, CancellationToken cancellationToken)
        {
            this.Received = options;
            return Task.CompletedTask;
        }
    }

    private sealed class ValueOptions
    {
        [SimpleOption("texts")]
        public List<string> Texts { get; set; } = [];

        [SimpleOption("numbers")]
        public List<int> Numbers { get; set; } = [];

        [SimpleOption("time")]
        public DateTime Time { get; set; }

        [SimpleOption("tag")]
        public TagValue Tag { get; set; } = new();
    }

    [SimpleCommand("value")]
    private sealed class ValueCommand : ISimpleCommand<ValueOptions>
    {
        public Task Execute(ValueOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SimpleCommand("plain")]
    private sealed class PlainCommand : ISimpleCommand
    {
        public string[]? Args { get; private set; }

        public CancellationToken Token { get; private set; }

        Task ISimpleCommand.Execute(string[] args, CancellationToken cancellationToken)
        {
            this.Args = args;
            this.Token = cancellationToken;
            return Task.CompletedTask;
        }
    }

    [SimpleCommand("injected")]
    private sealed class InjectedCommand : ISimpleCommand
    {
        public InjectedCommand(string tag) => this.Tag = tag;

        public string Tag { get; }

        public bool Executed { get; private set; }

        public Task Execute(string[] args, CancellationToken cancellationToken)
        {
            this.Executed = true;
            return Task.CompletedTask;
        }
    }

    [SimpleCommand("group", IsCommandGroup = true)]
    private sealed class GroupCommand : SimpleCommandGroup<GroupCommand>
    {
        public GroupCommand(UnitContext context)
            : base(new SimpleParserBuilder().AddCommand<PlainCommand>().AddCommand<InjectedCommand>(), context, "plain")
        {
        }
    }

    private sealed class IndexerOptions
    {
        [SimpleOption("index")]
        public int this[int index] { get => index; set { } }
    }

    [SimpleCommand("indexer")]
    private sealed class IndexerCommand : ISimpleCommand<IndexerOptions>
    {
        public Task Execute(IndexerOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CircularOptions
    {
        [SimpleOption("self")]
        public CircularOptions? Self { get; set; }
    }

    [SimpleCommand("circular")]
    private sealed class CircularCommand : ISimpleCommand<CircularOptions>
    {
        public Task Execute(CircularOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StructureRootOptions
    {
        [SimpleOption("structure")]
        public StructureOptions Structure { get; set; }

        [SimpleOption("nullable")]
        public PlainStructureOptions? Nullable { get; set; }
    }

    private struct StructureOptions
    {
        public StructureOptions()
        {
        }

        [SimpleOption("number")]
        public int Number { get; set; } = 5;

        [SimpleOption("text")]
        public string Text { get; set; } = "default";
    }

    private struct PlainStructureOptions
    {
        [SimpleOption("number")]
        public int Number { get; set; }

        [SimpleOption("nested")]
        public NestedOptions? Nested { get; set; }
    }

    [SimpleCommand("structure")]
    private sealed class StructureCommand : ISimpleCommand<PlainStructureOptions>
    {
        public PlainStructureOptions Received { get; private set; }

        public Task Execute(PlainStructureOptions options, string[] args, CancellationToken cancellationToken)
        {
            this.Received = options;
            return Task.CompletedTask;
        }
    }

    private sealed class PrimitiveOptions
    {
        [SimpleOption("sbyte")] public sbyte SByte { get; set; }
        [SimpleOption("byte")] public byte Byte { get; set; }
        [SimpleOption("short")] public short Short { get; set; }
        [SimpleOption("ushort")] public ushort UShort { get; set; }
        [SimpleOption("int")] public int Int { get; set; }
        [SimpleOption("uint")] public uint UInt { get; set; }
        [SimpleOption("long")] public long Long { get; set; }
        [SimpleOption("ulong")] public ulong ULong { get; set; }
        [SimpleOption("bool")] public bool Bool { get; set; }
        [SimpleOption("float")] public float Float { get; set; }
        [SimpleOption("double")] public double Double { get; set; }
        [SimpleOption("decimal")] public decimal Decimal { get; set; }
        [SimpleOption("char")] public char Char { get; set; }
    }
}

[TinyhandObject(AddAlternateKey = true)]
public partial class SerializedOptions
{
    public SerializedOptions(string tag) => this.Tag = tag;

    [IgnoreMember]
    public string Tag { get; }

    [Key(0)]
    [SimpleOption("value")]
    public int Value { get; set; }
}

[TinyhandObject(ImplicitMemberNameAsKey = true)]
public sealed partial class TagValue : IStringConvertible<TagValue>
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
