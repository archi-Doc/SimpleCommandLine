// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimpleCommandLine;
using Tinyhand;
using Xunit;

namespace xUnitTest;

public class NestedOptionsTest
{
    private static readonly SimpleParserOptions Settings = SimpleParserOptions.Standard with
    {
        ReadCommandFromEnvironment = false,
        SuppressConsoleOutput = true,
    };

    [Theory]
    [InlineData("root")]
    [InlineData("root -first {}")]
    [InlineData("root -first {-second {}}")]
    [InlineData("root -first {-second {-third {}}}")]
    public void UnspecifiedNestedOptionsAreInitializedAtEveryLevel(string commandLine)
    {
        var parser = CreateParser();
        Assert.True(parser.Parse(commandLine));
        var options = GetOptions(parser);
        Assert.NotNull(options.First);
        Assert.NotNull(options.First.Second);
        Assert.NotNull(options.First.Second.Third);
        Assert.Equal(3, options.First.Second.Third.Number);
        AssertSynchronized(parser.CurrentCommand!.OptionSet);
    }

    [Fact]
    public void ExistingNestedInstancesAreRetainedAtEveryLevel()
    {
        var third = new ThirdOptions { Number = 7 };
        var second = new SecondOptions { Third = third };
        var root = new RootOptions { First = new() { Second = second } };
        Assert.True(CreateBuilder().TryParseOptions("-text updated", out var options, root));
        Assert.Same(root, options);
        Assert.Equal("updated", options.Text);
        Assert.Same(second, options.First!.Second);
        Assert.Same(third, options.First.Second!.Third);
        Assert.Equal(7, third.Number);
    }

    [Fact]
    public void ResultsOfAPreviousParseAreClearedAtEveryLevel()
    {
        var parser = CreateParser();
        var root = parser.NameToCommand["root"].OptionSet;
        Assert.True(root.Parse(["-first", "{-second {-third {-number 9 inner} middle} outer}", "tail"], 0, true)); // Accepts the remaining values at every level.
        var first = root.LongNameToOption["first"].NestedOptionSet!;
        var second = first.LongNameToOption["second"].NestedOptionSet!;
        var third = second.LongNameToOption["third"].NestedOptionSet!;
        var number = third.LongNameToOption["number"];
        Assert.Equal(9, ((RootOptions)root.Instance!).First!.Second!.Third!.Number);
        Assert.Equal(["tail"], root.RemainingArguments!);
        Assert.Equal(["outer"], first.RemainingArguments!);
        Assert.Equal(["middle"], second.RemainingArguments!);
        Assert.Equal(["inner"], third.RemainingArguments!);
        Assert.True(number.IsValueSet);

        Assert.True(parser.Parse("root"));
        Assert.Equal(3, GetOptions(parser).First!.Second!.Third!.Number);
        Assert.Empty(root.RemainingArguments!);
        Assert.Null(first.RemainingArguments);
        Assert.Null(second.RemainingArguments);
        Assert.Null(third.RemainingArguments);
        Assert.False(number.IsValueSet);
        Assert.True(root.LongNameToOption["first"].IsValueSet); // Retains a nested instance.
        AssertSynchronized(root);
    }

    [Fact]
    public void FailedNestedValuesRestoreEveryLevel()
    {
        var parser = CreateParser();
        Assert.False(parser.Parse("root -first {-second {-third {-number 5}}} -first {-second {-third {-number invalid}}}"));
        var optionSet = parser.NameToCommand["root"].OptionSet;
        Assert.Equal(5, ((RootOptions)optionSet.Instance!).First!.Second!.Third!.Number);
        AssertSynchronized(optionSet);
    }

    [Theory]
    [InlineData("structure")]
    [InlineData("structure -value {-number 5}")]
    [InlineData("structure -value {-number 5 -inner {}}")]
    public void NestedStructuresKeepTheInstancesCreatedInThem(string commandLine)
    {
        var parser = new SimpleParserBuilder().AddCommand<StructureCommand, StructureOptions>().AddOptionsType<OuterStructure>().AddOptionsType<InnerStructure>().AddOptionsType<ThirdOptions>().Build(Settings);
        Assert.True(parser.Parse(commandLine));
        var options = (StructureOptions)parser.CurrentCommand!.OptionSet.Instance!;
        Assert.Equal(commandLine.Contains('5') ? 5 : 1, options.Value.Number);
        Assert.NotNull(options.Value.Inner.Third);
        Assert.Equal(3, options.Value.Inner.Third.Number);
    }

    [Fact]
    public void StructuresDoNotRequireAnExplicitConstructor()
    {
        var builder = new SimpleParserBuilder().AddOptionsType<PlainStructure?>().AddOptionsType<ThirdOptions>(); // Registers the underlying type.
        Assert.True(builder.TryParseOptions<PlainStructure>("-number 3", out var root));
        Assert.Equal(3, root.Number);
        Assert.NotNull(root.Third);
        Assert.True(builder.TryParseOptions<PlainStructure?>("-number 4", out var nullableRoot));
        Assert.Equal(4, nullableRoot!.Value.Number);

        Assert.True(builder.TryParseOptions<NullableStructureOptions>("-value {-number 5}", out var options));
        Assert.Equal(5, options.Value!.Value.Number);
        Assert.Equal(3, options.Value.Value.Third!.Number);
        Assert.True(builder.TryParseOptions<NullableStructureOptions>(string.Empty, out options));
        Assert.Equal(0, options.Value!.Value.Number);
        Assert.Equal(3, options.Value.Value.Third!.Number);

        // A structure without options is not an options type.
        Assert.Throws<InvalidOperationException>(() => builder.TryParseOptions<EmptyStructure>(string.Empty, out _));
        Assert.Throws<InvalidOperationException>(() => builder.TryParseOptions<CircularOptions>(string.Empty, out _));
        Assert.Throws<InvalidOperationException>(() => SimpleParser.TryParseOptions<CircularOptions>(string.Empty, out _));
    }

    [Theory]
    [InlineData("no-options -array {1,2}", new[] { 1, 2 }, "array", null)] // Supported by Tinyhand.
    [InlineData("no-options -array {}", new int[0], "array", null)]
    [InlineData("no-options -object {}", new int[0], "object", "")] // Not supported by Tinyhand, but there is no value.
    [InlineData("no-options -object {,}", new int[0], "object", "")]
    [InlineData("no-options", new int[0], "object", null)]
    public void TypesWithoutOptionsAcceptAnEmptyValue(string commandLine, int[] array, string name, string? remaining)
    {
        var parser = new SimpleParserBuilder().AddCommand<NoOptionsCommand, NoOptions>().AddOptionsType<int[]>().AddOptionsType<object>().Build(Settings);
        Assert.True(parser.Parse(commandLine));
        var options = (NoOptions)parser.CurrentCommand!.OptionSet.Instance!;
        Assert.Equal(array, options.Array!);
        Assert.NotNull(options.Object);
        var arguments = parser.CurrentCommand.OptionSet.LongNameToOption[name].NestedOptionSet!.RemainingArguments;
        Assert.Equal(remaining, arguments is null ? null : string.Join(' ', arguments));
    }

    [Fact]
    public void NestedOptionsWithoutAnInstanceRemainNull()
    {
        var builder = new SimpleParserBuilder().AddOptionsType<ReviewRegressionTest.BrokenOptions>();
        Assert.True(builder.TryParseOptions<BrokenNestedOptions>("-text value", out var options));
        Assert.Equal("value", options.Text);
        Assert.Null(options.Broken);
    }

    [Fact]
    public void ObjectsCreatedByTinyhandAreNotModified()
    {
        var parser = new SimpleParserBuilder().AddCommand<TinyhandCommand, TinyhandRootOptions>().AddOptionsType<TinyhandParent>().AddOptionsType<TinyhandChild>().Build(Settings);
        Assert.True(parser.Parse("tinyhand -parent {Number=42, Child={Number=8}}"));
        var optionSet = parser.CurrentCommand!.OptionSet;
        var parent = ((TinyhandRootOptions)optionSet.Instance!).Parent!;
        Assert.Equal(42, parent.Number);
        Assert.Equal(8, parent.Child.Number);
        Assert.Null(parent.Missing); // Not created, because the option parser did not create the parent.
        var nested = optionSet.LongNameToOption["parent"].NestedOptionSet!;
        Assert.Same(parent, nested.Instance);
        Assert.Same(parent.Child, nested.LongNameToOption["child"].NestedOptionSet!.Instance);

        // The option syntax is used if Tinyhand does not return an object.
        Assert.True(parser.Parse("tinyhand -parent {-number 6 -child {-number 7}}"));
        parent = ((TinyhandRootOptions)parser.CurrentCommand!.OptionSet.Instance!).Parent!;
        Assert.Equal(6, parent.Number);
        Assert.Equal(7, parent.Child.Number);
        Assert.NotNull(parent.Missing);
    }

    [Fact]
    public void InheritedFieldsAndOverriddenPropertiesKeepTheirPositions()
    {
        Assert.True(new SimpleParserBuilder().TryParseOptions<DerivedOptions>("1 2 3 4", out var options));
        Assert.Equal((1, 2, 3, 4), (options.BaseField, options.Virtual, options.Field, options.Added));
    }

    [Fact]
    public void LongNestedCommandLinesUseEveryToken()
    {
        const int Count = 50; // More tokens than the initial buffer.
        var values = string.Join(' ', Enumerable.Range(0, Count));
        var numbers = string.Join(' ', Enumerable.Range(0, Count).Select(x => $"-number {x}"));
        var parser = CreateParser();
        Assert.True(parser.Parse($"root {values} -first {{-second {{-third {{{numbers} -number 11}}}}}} -text last"));
        var options = GetOptions(parser);
        Assert.Equal("last", options.Text);
        Assert.Equal(11, options.First!.Second!.Third!.Number);
        Assert.Equal(Count, parser.CurrentCommand!.OptionSet.RemainingArguments!.Length);
        Assert.False(parser.Parse($"root -first {{-second {{-third {{{numbers} last}}}}}}"));
    }

    private static SimpleParserBuilder CreateBuilder()
        => new SimpleParserBuilder().AddCommand<RootCommand, RootOptions>().AddOptionsType<FirstOptions>().AddOptionsType<SecondOptions>().AddOptionsType<ThirdOptions>();

    private static SimpleParser CreateParser() => CreateBuilder().Build(Settings);

    private static RootOptions GetOptions(SimpleParser parser) => (RootOptions)parser.CurrentCommand!.OptionSet.Instance!;

    private static void AssertSynchronized(SimpleParser.OptionSet optionSet)
    {
        foreach (var option in optionSet.Options)
        {
            if (option.NestedOptionSet is { } nested)
            {
                Assert.Same(option.PropertyInfo!.GetValue(optionSet.Instance), nested.Instance);
                AssertSynchronized(nested);
            }
        }
    }

    public class RootOptions
    {
        [SimpleOption("text")]
        public string Text { get; set; } = string.Empty;

        [SimpleOption("first")]
        public FirstOptions? First { get; set; }
    }

    public class FirstOptions
    {
        [SimpleOption("second")]
        public SecondOptions? Second { get; set; }
    }

    public class SecondOptions
    {
        [SimpleOption("third")]
        public ThirdOptions? Third { get; set; }
    }

    public class ThirdOptions
    {
        [SimpleOption("number")]
        public int Number { get; set; } = 3;
    }

    [SimpleCommand("root")]
    public class RootCommand : ISimpleCommand<RootOptions>
    {
        public Task Execute(RootOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public struct InnerStructure
    {
        [SimpleOption("third")]
        public ThirdOptions? Third { get; set; }
    }

    public struct OuterStructure
    {
        public OuterStructure()
        {
        }

        [SimpleOption("number")]
        public int Number { get; set; } = 1;

        [SimpleOption("inner")]
        public InnerStructure Inner { get; set; } = default;
    }

    public class StructureOptions
    {
        [SimpleOption("value")]
        public OuterStructure Value { get; set; } = new();
    }

    [SimpleCommand("structure")]
    public class StructureCommand : ISimpleCommand<StructureOptions>
    {
        public Task Execute(StructureOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public struct PlainStructure
    {
        [SimpleOption("number")]
        public int Number { get; set; }

        [SimpleOption("third")]
        public ThirdOptions? Third;
    }

    public class NullableStructureOptions
    {
        [SimpleOption("value")]
        public PlainStructure? Value { get; set; }
    }

    public struct EmptyStructure
    {
    }

    public class CircularOptions
    {
        [SimpleOption("structure")]
        public CircularStructure? Structure { get; set; }
    }

    public struct CircularStructure
    {
        [SimpleOption("options")]
        public CircularOptions? Options { get; set; }
    }

    public class NoOptions
    {
        [SimpleOption("array")]
        public int[]? Array { get; set; }

        [SimpleOption("object")]
        public object? Object { get; set; }
    }

    [SimpleCommand("no-options")]
    public class NoOptionsCommand : ISimpleCommand<NoOptions>
    {
        public Task Execute(NoOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class BrokenNestedOptions
    {
        [SimpleOption("text")]
        public string Text { get; set; } = string.Empty;

        [SimpleOption("broken")]
        public ReviewRegressionTest.BrokenOptions? Broken { get; set; }
    }

    public class TinyhandRootOptions
    {
        [SimpleOption("parent")]
        public TinyhandParent? Parent { get; set; }
    }

    [SimpleCommand("tinyhand")]
    public class TinyhandCommand : ISimpleCommand<TinyhandRootOptions>
    {
        public Task Execute(TinyhandRootOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class FieldOptions
    {
        [SimpleOption("base-field", IsRequired = true)]
        public int BaseField;
    }

    public class VirtualOptions : FieldOptions
    {
        [SimpleOption("virtual", IsRequired = true)]
        public virtual int Virtual { get; set; }

        [SimpleOption("field", IsRequired = true)]
        public int Field;
    }

    public class DerivedOptions : VirtualOptions
    {
        [SimpleOption("added", IsRequired = true)]
        public int Added { get; set; }

        public override int Virtual { get; set; }
    }
}

[TinyhandObject(AddAlternateKey = true)]
public partial class TinyhandParent
{
    [Key(0)]
    [SimpleOption("number")]
    public int Number { get; set; }

    [Key(1)]
    [SimpleOption("child")]
    public TinyhandChild Child { get; set; } = new();

    [IgnoreMember]
    [SimpleOption("missing")]
    public TinyhandChild? Missing { get; set; }
}

[TinyhandObject(AddAlternateKey = true)]
public partial class TinyhandChild
{
    [Key(0)]
    [SimpleOption("number")]
    public int Number { get; set; }
}
