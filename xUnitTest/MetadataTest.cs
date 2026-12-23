// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Arc.Unit;
using Microsoft.Extensions.DependencyInjection;
using SimpleCommandLine;
using Tinyhand;
using Xunit;

namespace xUnitTest;

/// <summary>
/// Tests the metadata of commands and options, which is cached and shared by parsers.
/// </summary>
[Collection("Console")]
public class MetadataTest
{
    private static readonly SimpleParserOptions Settings = SimpleParserOptions.Standard with { ReadCommandFromEnvironment = false };

    [Fact]
    public void CommandsExposeTheirTypes()
    {
        var typed = new SimpleParserBuilder().AddCommand<MetadataCommand, MetadataOptions>().AddCommand<CommandResolutionTest.DefaultCommand>().AddOptionsType<StandaloneOptionsTest.NestedOptions>().Build(Settings);
        var reflected = new SimpleParser([typeof(MetadataCommand), typeof(CommandResolutionTest.DefaultCommand)], Settings);
        foreach (var parser in new[] { typed, reflected })
        {
            var command = parser.NameToCommand["metadata"];
            Assert.Same(parser, command.Parser);
            Assert.Equal(typeof(MetadataCommand), command.CommandType);
            Assert.Equal(typeof(ISimpleCommand<>), command.CommandInterface);
            Assert.Equal(typeof(MetadataOptions), command.OptionsType);
            Assert.Equal(typeof(MetadataOptions), command.OptionSet.OptionsType);
            Assert.Equal(TinyhandTypeIdentifier.GetTypeIdentifier(typeof(MetadataOptions)), command.OptionSet.OptionsTypeIdentifier);

            command = parser.NameToCommand["default-command"];
            Assert.Equal(typeof(CommandResolutionTest.DefaultCommand), command.CommandType);
            Assert.Equal(typeof(ISimpleCommand), command.CommandInterface);
            Assert.Null(command.OptionsType);
            Assert.Null(command.OptionSet.OptionsType);
            Assert.Null(command.OptionSet.Instance);
            Assert.Equal(0u, command.OptionSet.OptionsTypeIdentifier);
        }
    }

    [Fact]
    public void OptionsExposeTheirMembers()
    {
        var options = new SimpleParserBuilder().AddCommand<MetadataCommand, MetadataOptions>().AddOptionsType<StandaloneOptionsTest.NestedOptions>().Build(Settings).NameToCommand["metadata"].OptionSet.LongNameToOption;

        Assert.Equal("-number, -n <Int32?>", options["number"].OptionText);
        Assert.Equal(typeof(int?), options["number"].DeclaredType);
        Assert.Equal(nameof(MetadataOptions.Number), options["number"].PropertyInfo!.Name);
        Assert.Equal($"<{nameof(MetadataOptions.Number)}>k__BackingField", options["number"].FieldInfo!.Name);

        Assert.Equal("-field <String>", options["field"].OptionText);
        Assert.Null(options["field"].PropertyInfo);
        Assert.Equal(nameof(MetadataOptions.Field), options["field"].FieldInfo!.Name);

        Assert.Equal("-computed <Boolean>", options["computed"].OptionText);
        Assert.Null(options["computed"].FieldInfo); // There is no backing field.

        Assert.Equal("-nested {NestedOptions}", options["nested"].OptionText);
        Assert.Equal(typeof(StandaloneOptionsTest.NestedOptions), options["nested"].NestedOptionSet!.OptionsType);
    }

    [Fact]
    public void ErrorMessagesShowTheUnderlyingTypeOfNullableValues()
    {
        var parser = new SimpleParserBuilder().AddCommand<MetadataCommand, MetadataOptions>().AddOptionsType<StandaloneOptionsTest.NestedOptions>().Build(Settings);
        Assert.False(parser.Parse("metadata -number abc -nested {-value def}"));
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

        Assert.Contains("Could not convert 'abc' to Type 'Int32?' (-number abc)", output.ToString());
        Assert.Contains("Could not convert 'def' to Type 'Int32' (-value def)", output.ToString());
        Assert.Contains("Could not convert '{-value def}' to Type 'NestedOptions' (-nested {-value def})", output.ToString());
    }

    [Fact]
    public void ParsersShareMetadataButNotState()
    {
        var builder = new SimpleParserBuilder().AddCommand<MetadataCommand, MetadataOptions>().AddOptionsType<StandaloneOptionsTest.NestedOptions>();
        var first = builder.Build(Settings);
        var second = new SimpleParser([typeof(MetadataCommand)], Settings);
        Assert.True(first.Parse("metadata -number 1 -computed true tail"));
        Assert.True(second.Parse("metadata -field value"));

        var options = (MetadataOptions)first.CurrentCommand!.OptionSet.Instance!;
        Assert.Equal((1, "field", true), (options.Number, options.Field, options.Computed));
        Assert.Equal(["tail"], first.CurrentCommand.OptionSet.RemainingArguments!);
        options = (MetadataOptions)second.CurrentCommand!.OptionSet.Instance!;
        Assert.Equal((null, "value", false), (options.Number, options.Field, options.Computed));
        Assert.Empty(second.CurrentCommand.OptionSet.RemainingArguments!);
        Assert.NotSame(first.CurrentCommand.CommandInstance, second.CurrentCommand.CommandInstance);
    }

    [Fact]
    public async Task ReflectionUsesExplicitAndInheritedImplementations()
    {
        var parser = new SimpleParser([typeof(ExplicitOptionsCommand), typeof(DerivedOptionsCommand)], Settings);
        foreach (var name in new[] { "explicit-options", "derived-options" })
        {
            Assert.True(parser.Parse(name + " -value 5 tail"));
            await parser.Execute(TestContext.Current.CancellationToken);
            var command = (ExplicitOptionsCommand)parser.CurrentCommand!.CommandInstance;
            Assert.Equal((5, "tail"), (command.Value, string.Join(' ', command.Args!)));
            Assert.Equal(TestContext.Current.CancellationToken, command.Token);
        }
    }

    [Fact]
    public void UnitParsersUseTheGivenServiceProvider()
    {
        var unitBuilder = new UnitBuilder();
        unitBuilder.Configure(context => context.AddCommand<CommandResolutionTest.DefaultCommand>());
        var unit = unitBuilder.Build();
        Assert.Same(unit.Context.ServiceProvider, unit.Context.CreateSimpleParser().ParserOptions.ServiceProvider);
        Assert.Same(unit.Context.ServiceProvider, unit.Context.CreateSimpleParser(Settings).ParserOptions.ServiceProvider);
        using var scope = unit.Context.ServiceProvider.CreateScope();
        var parser = unit.Context.CreateSimpleParser(Settings with { ServiceProvider = scope.ServiceProvider });
        Assert.Same(scope.ServiceProvider, parser.ParserOptions.ServiceProvider);
        Assert.Same(scope.ServiceProvider.GetRequiredService<CommandResolutionTest.DefaultCommand>(), parser.NameToCommand["default-command"].CommandInstance);
    }

    [Fact]
    public void TheLibraryHasNoGeneratedStartupCode()
    {
        // The Tinyhand generator would add a module initializer, which slows down the startup of every application.
        Assert.DoesNotContain(typeof(SimpleParser).Assembly.GetTypes(), x => x.Name.StartsWith("Tinyhand", StringComparison.Ordinal) && x.Name != "TinyhandOptions");
    }

    [Fact]
    public void CachedMetadataDoesNotPreventUnloading()
    {
        var reference = ParseWithCollectibleTypes();
        for (var i = 0; i < 20 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ParseWithCollectibleTypes()
        {
            var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Collectible"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Collectible");
            var typeBuilder = module.DefineType("CollectibleOptions", TypeAttributes.Public);
            var field = typeBuilder.DefineField("Number", typeof(int), FieldAttributes.Public);
            field.SetCustomAttribute(new CustomAttributeBuilder(typeof(SimpleOptionAttribute).GetConstructor([typeof(string)])!, ["number"]));
            var optionsType = typeBuilder.CreateType();

            typeBuilder = module.DefineType("CollectibleCommand", TypeAttributes.Public, typeof(object), [typeof(ISimpleCommand)]);
            typeBuilder.SetCustomAttribute(new CustomAttributeBuilder(typeof(SimpleCommandAttribute).GetConstructor([typeof(string)])!, ["collectible"]));
            var method = typeBuilder.DefineMethod(nameof(ISimpleCommand.Execute), MethodAttributes.Public | MethodAttributes.Virtual, typeof(Task), [typeof(string[]), typeof(CancellationToken)]);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Call, typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetMethod!);
            il.Emit(OpCodes.Ret);
            var commandType = typeBuilder.CreateType();

            var parser = new SimpleParser([commandType], Settings);
            Assert.True(parser.Parse("collectible"));
            Assert.True(parser.Execute(CancellationToken.None).IsCompletedSuccessfully);

            var tryParse = typeof(SimpleParser).GetMethods().Single(x => x.Name == nameof(SimpleParser.TryParseOptions) && x.GetParameters()[0].ParameterType == typeof(string));
            object?[] arguments = ["-number 12", null, null];
            Assert.Equal(true, tryParse.MakeGenericMethod(optionsType).Invoke(null, arguments));
            Assert.Equal(12, optionsType.GetField("Number")!.GetValue(arguments[1]));
            return new(optionsType);
        }
    }

    public class MetadataOptions
    {
        private bool computed;

        [SimpleOption("number", ShortName = "n")]
        public int? Number { get; set; }

        [SimpleOption("field")]
        public string Field = "field";

        [SimpleOption("computed")]
        public bool Computed
        {
            get => this.computed;
            set => this.computed = value;
        }

        [SimpleOption("nested")]
        public StandaloneOptionsTest.NestedOptions Nested { get; set; } = new();
    }

    [SimpleCommand("metadata")]
    public class MetadataCommand : ISimpleCommand<MetadataOptions>
    {
        public Task Execute(MetadataOptions options, string[] args, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SimpleCommand("explicit-options")]
    public class ExplicitOptionsCommand : ISimpleCommand<StandaloneOptionsTest.NestedOptions>
    {
        public int Value { get; private set; }

        public string[]? Args { get; private set; }

        public CancellationToken Token { get; private set; }

        Task ISimpleCommand<StandaloneOptionsTest.NestedOptions>.Execute(StandaloneOptionsTest.NestedOptions options, string[] args, CancellationToken cancellationToken)
        {
            this.Value = options.Value;
            this.Args = args;
            this.Token = cancellationToken;
            return Task.CompletedTask;
        }
    }

    [SimpleCommand("derived-options")]
    public class DerivedOptionsCommand : ExplicitOptionsCommand
    {
    }
}
