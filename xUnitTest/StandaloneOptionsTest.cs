// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using SimpleCommandLine;
using Xunit;

namespace xUnitTest;

/// <summary>
/// Tests <c>TryParseOptions</c>, which reuses its internal state across calls.
/// </summary>
public class StandaloneOptionsTest
{
    [Fact]
    public void EachCallReturnsIndependentOptions()
    {
        var builder = CreateBuilder();
        Assert.True(builder.TryParseOptions<Options>("-required a -number 1 -nested {-value 2} tail", out var first));
        Assert.True(builder.TryParseOptions<Options>(["-required", "b"], out var second));
        Assert.True(SimpleParser.TryParseOptions<Options>("-required c -nested {-value 3}", out var third));
        Assert.True(SimpleParser.TryParseOptions<Options>(["-required", "d"], out var fourth));

        Assert.Equal(("a", 1, 2), (first.Required, first.Number, first.Nested.Value));
        Assert.Equal(("b", 10, 20), (second.Required, second.Number, second.Nested.Value));
        Assert.Equal(("c", 10, 3), (third.Required, third.Number, third.Nested.Value));
        Assert.Equal(("d", 10, 20), (fourth.Required, fourth.Number, fourth.Nested.Value));
        Assert.NotSame(first.Nested, second.Nested);
        Assert.NotSame(third.Nested, fourth.Nested);
    }

    [Fact]
    public void RequiredValuesAreCheckedOnEachCall()
    {
        var builder = CreateBuilder();
        for (var i = 0; i < 2; i++)
        {
            Assert.True(builder.TryParseOptions<Options>("-required a", out _));
            Assert.False(builder.TryParseOptions<Options>("-number 5", out var missing));
            Assert.Null(missing);
            Assert.True(SimpleParser.TryParseOptions<Options>("-required a", out _));
            Assert.False(SimpleParser.TryParseOptions<Options>([], out missing));
            Assert.Null(missing);
        }

        // The number of the failed call is not retained.
        Assert.True(builder.TryParseOptions<Options>("-required a", out var options));
        Assert.Equal(10, options.Number);
    }

    [Fact]
    public void UpdatedInstancesAreNotReused()
    {
        var builder = CreateBuilder();
        var instance = new Options { Number = 1, Nested = new() { Value = 2 } };
        var nested = instance.Nested;
        Assert.True(builder.TryParseOptions("-required a", out var updated, instance));
        Assert.Same(instance, updated);
        Assert.Same(nested, updated.Nested);
        Assert.Equal((1, 2), (updated.Number, updated.Nested.Value));

        Assert.True(builder.TryParseOptions<Options>("-required b", out var created));
        Assert.NotSame(instance, created);
        Assert.NotSame(nested, created.Nested);
        Assert.Equal((10, 20), (created.Number, created.Nested.Value));
        Assert.Equal("a", instance.Required);
    }

    [Fact]
    public void OneBuilderParsesDifferentTypes()
    {
        var builder = CreateBuilder();
        for (var i = 0; i < 3; i++)
        {
            Assert.True(builder.TryParseOptions<Options>($"-required a -number {i}", out var options));
            Assert.Equal(i, options.Number);
            Assert.True(builder.TryParseOptions<NestedOptions>($"-value {i}", out var nested));
            Assert.Equal(i, nested.Value);
        }
    }

    [Fact]
    public void ReentrantCallsAreIndependent()
    {
        var builder = new SimpleParserBuilder();
        ReentrantOptions.Parse = text => builder.TryParseOptions<ReentrantOptions>(text, out var options) ? options : null;
        Verify(ReentrantOptions.Parse("-text outer -number 1"));
        ReentrantOptions.Parse = text => SimpleParser.TryParseOptions<ReentrantOptions>(text, out var options) ? options : null;
        Verify(ReentrantOptions.Parse("-text outer -number 1"));

        static void Verify(ReentrantOptions? options)
        {
            Assert.NotNull(options);
            Assert.Equal(("outer", 1), (options.Text, options.Number));
            Assert.NotNull(options.Inner);
            Assert.Equal(("inner", 2), (options.Inner.Text, options.Inner.Number));
            Assert.NotSame(options, options.Inner);
        }
    }

    [Fact]
    public void ConcurrentStaticCallsAreIndependent()
    {
        Parallel.For(0, 2_000, i =>
        {
            Assert.True(SimpleParser.TryParseOptions<Options>($"-required {i} -number {i} -nested {{-value {i}}}", out var options));
            Assert.Equal((i.ToString(), i, i), (options.Required, options.Number, options.Nested.Value));
        });
    }

    [Fact]
    public void ExceptionsFromSettersDoNotAffectTheNextCall()
    {
        var builder = new SimpleParserBuilder();
        for (var i = 0; i < 2; i++)
        {
            Assert.IsType<ArgumentOutOfRangeException>(GetException(() => builder.TryParseOptions<ThrowingSetterOptions>("-number 7 -positive -1", out _)));
            Assert.True(builder.TryParseOptions<ThrowingSetterOptions>("-positive 1", out var options));
            Assert.Equal((0, 1), (options.Number, options.Positive));
            Assert.IsType<ArgumentOutOfRangeException>(GetException(() => SimpleParser.TryParseOptions<ThrowingSetterOptions>(["-number", "7", "-positive", "-1"], out _)));
            Assert.True(SimpleParser.TryParseOptions<ThrowingSetterOptions>(["-positive", "1"], out options));
            Assert.Equal((0, 1), (options.Number, options.Positive));
        }

        static Exception? GetException(Action action)
        {
            var exception = Record.Exception(action);
            return exception?.InnerException ?? exception;
        }
    }

    [Fact]
    public void StructuresAreInitializedByTheirConstructor()
    {
        var builder = new SimpleParserBuilder();
        Assert.True(builder.TryParseOptions<StructureOptions>("-number 3", out var options));
        Assert.Equal((3, "default"), (options.Number, options.Text));
        Assert.True(SimpleParser.TryParseOptions<StructureOptions>(["-text", "a"], out options));
        Assert.Equal((5, "a"), (options.Number, options.Text));
        Assert.True(SimpleParser.TryParseOptions(string.Empty, out options, default(StructureOptions))); // The same as omitting the argument.
        Assert.Equal((5, "default"), (options.Number, options.Text));

        // Values of the supplied structure are retained, and the argument is not modified.
        var instance = new StructureOptions { Number = 8, Text = "supplied" };
        Assert.True(builder.TryParseOptions("-number 9", out options, instance));
        Assert.Equal((9, "supplied"), (options.Number, options.Text));
        Assert.Equal((8, "supplied"), (instance.Number, instance.Text));
        Assert.True(builder.TryParseOptions<StructureOptions>(string.Empty, out options));
        Assert.Equal((5, "default"), (options.Number, options.Text));
    }

    [Fact]
    public void NullArrayIsRejectedAndNullTextIsEmpty()
    {
        var builder = CreateBuilder();
        Assert.Throws<ArgumentNullException>("args", () => builder.TryParseOptions<NestedOptions>((string[])null!, out _));
        Assert.Throws<ArgumentNullException>("args", () => SimpleParser.TryParseOptions<NestedOptions>((string[])null!, out _));
        Assert.True(builder.TryParseOptions<NestedOptions>((string)null!, out var options));
        Assert.Equal(20, options.Value);
        Assert.True(SimpleParser.TryParseOptions<NestedOptions>((string)null!, out options));
        Assert.Equal(20, options.Value);
    }

    [Fact]
    public void ParsedOptionsAreNotKeptAlive()
    {
        var builder = CreateBuilder();
        Assert.All(Parse(builder), x => Assert.False(IsAlive(x)));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference[] Parse(SimpleParserBuilder builder)
        {
            Assert.True(builder.TryParseOptions<Options>("-required a -nested {-value 1}", out var first));
            Assert.True(SimpleParser.TryParseOptions<Options>("-required a", out var second));
            return [new(first), new(first.Nested), new(second), new(second.Nested)];
        }

        static bool IsAlive(WeakReference reference)
        {
            for (var i = 0; i < 10 && reference.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return reference.IsAlive;
        }
    }

    private static SimpleParserBuilder CreateBuilder() => new SimpleParserBuilder().AddOptionsType<NestedOptions>();

    public class Options
    {
        [SimpleOption("required", IsRequired = true)]
        public string Required { get; set; } = string.Empty;

        [SimpleOption("number")]
        public int Number { get; set; } = 10;

        [SimpleOption("nested")]
        public NestedOptions Nested { get; set; } = new();
    }

    public class NestedOptions
    {
        [SimpleOption("value")]
        public int Value { get; set; } = 20;
    }

    public class ReentrantOptions
    {
        [ThreadStatic]
        public static Func<string, ReentrantOptions?>? Parse;

        [SimpleOption("text")]
        public string Text
        {
            get;
            set
            {
                field = value;
                if (value == "outer")
                {
                    this.Inner = Parse!("-text inner -number 2");
                }
            }
        }
        = string.Empty;

        [SimpleOption("number")]
        public int Number { get; set; }

        public ReentrantOptions? Inner { get; private set; }
    }

    public class ThrowingSetterOptions
    {
        [SimpleOption("number")]
        public int Number { get; set; }

        [SimpleOption("positive")]
        public int Positive
        {
            get;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
                field = value;
            }
        }
    }

    public struct StructureOptions
    {
        public StructureOptions()
        {
        }

        [SimpleOption("number")]
        public int Number { get; set; } = 5;

        [SimpleOption("text")]
        public string Text { get; set; } = "default";
    }
}
