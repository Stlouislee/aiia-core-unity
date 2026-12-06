using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Agent;
using Microsoft.Extensions.AI;
using Xunit;

namespace A2A.Tests;

public sealed class CapabilityAIFunctionTests
{
    [Fact]
    public async Task ConvertsJsonArgumentsAndPreservesToolResult()
    {
        var provider = new Provider();
        var runtime = CreateRuntime(provider);
        using var doc = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"]}");
        var descriptor = new CapabilityDescriptor
        {
            Id = "example.echo",
            Description = "Echo input",
            InputSchema = doc.RootElement.GetRawText()
        };
        provider.Capabilities = new[] { descriptor };
        provider.Result = CapabilityResult.Ok("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"isError\":false}");
        var function = new CapabilityAIFunction(runtime, descriptor, allowMutation: true);

        object value = await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object>
        {
            ["text"] = JsonDocument.Parse("\"hello\"").RootElement,
            ["nested"] = JsonDocument.Parse("{\"array\":[1,true,null]}").RootElement
        }));

        JsonElement output = Assert.IsType<JsonElement>(value);
        Assert.Equal("ok", output.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal("example.echo", function.Name);
        Assert.Equal("Echo input", function.Description);
        using var arguments = JsonDocument.Parse(provider.LastRequest.ArgumentsJson);
        Assert.Equal("hello", arguments.RootElement.GetProperty("text").GetString());
        Assert.Equal(1, arguments.RootElement.GetProperty("nested").GetProperty("array")[0].GetInt32());
        Assert.True(arguments.RootElement.GetProperty("nested").GetProperty("array")[1].GetBoolean());
        Assert.Equal(JsonValueKind.Null, arguments.RootElement.GetProperty("nested").GetProperty("array")[2].ValueKind);
    }

    [Fact]
    public async Task DeniedMutationReturnsStructuredToolError()
    {
        var provider = new Provider
        {
            Capabilities = new[]
            {
                new CapabilityDescriptor { Id = "scene.spawn", Effect = CapabilityEffect.StateMutation }
            },
            Result = CapabilityResult.Ok("{}")
        };
        var runtime = CreateRuntime(provider);
        var function = new CapabilityAIFunction(runtime, provider.Capabilities[0], allowMutation: false);

        object value = await function.InvokeAsync(new AIFunctionArguments());

        JsonElement output = Assert.IsType<JsonElement>(value);
        Assert.True(output.GetProperty("isError").GetBoolean());
        Assert.Equal(CapabilityErrorCodes.PermissionDenied, output.GetProperty("code").GetString());
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task A2AScope_DeniesMutationByDefaultAndUsesTrustedPrincipal()
    {
        var mutation = new CapabilityDescriptor { Id = "scene.spawn", Effect = CapabilityEffect.StateMutation };
        var read = new CapabilityDescriptor { Id = "scene.read", Effect = CapabilityEffect.ReadOnly };
        var provider = new Provider
        {
            Capabilities = new[] { mutation, read },
            Result = CapabilityResult.Ok("{}")
        };
        var runtime = CreateRuntime(provider);

        using (CapabilityAIFunction.BeginSessionScope(
            CapabilityOrigin.A2A, "alice", "a2a-session", isAuthenticated: true, allowMutation: false))
        {
            object denied = await new CapabilityAIFunction(runtime, mutation, allowMutation: true)
                .InvokeAsync(new AIFunctionArguments());
            Assert.True(Assert.IsType<JsonElement>(denied).GetProperty("isError").GetBoolean());
            Assert.Equal(0, provider.CallCount);

            await new CapabilityAIFunction(runtime, read, allowMutation: true)
                .InvokeAsync(new AIFunctionArguments());
            Assert.Equal(CapabilityOrigin.A2A, provider.LastRequest.Context.Origin);
            Assert.Equal("alice", provider.LastRequest.Context.PrincipalId);
            Assert.Equal("a2a-session", provider.LastRequest.Context.SessionId);
            Assert.True(provider.LastRequest.Context.IsAuthenticated);
            Assert.False(provider.LastRequest.Context.AllowStateMutation);
            Assert.False(provider.LastRequest.Context.AllowExternalSideEffects);
        }

        await new CapabilityAIFunction(runtime, mutation, allowMutation: true)
            .InvokeAsync(new AIFunctionArguments());
        Assert.Equal(CapabilityOrigin.InProcess, provider.LastRequest.Context.Origin);
        Assert.Equal("embedded-agent", provider.LastRequest.Context.PrincipalId);
        Assert.True(provider.LastRequest.Context.AllowStateMutation);
    }

    [Fact]
    public async Task A2AScope_MutationRequiresBothHostAndToolPermission()
    {
        var descriptor = new CapabilityDescriptor { Id = "scene.spawn", Effect = CapabilityEffect.StateMutation };
        var provider = new Provider
        {
            Capabilities = new[] { descriptor },
            Result = CapabilityResult.Ok("{}")
        };
        var runtime = CreateRuntime(provider);

        using (CapabilityAIFunction.BeginSessionScope(
            CapabilityOrigin.A2A, "alice", "a2a-session", isAuthenticated: true, allowMutation: true))
        {
            object deniedByTool = await new CapabilityAIFunction(runtime, descriptor, allowMutation: false)
                .InvokeAsync(new AIFunctionArguments());
            Assert.True(Assert.IsType<JsonElement>(deniedByTool).GetProperty("isError").GetBoolean());
            Assert.Equal(0, provider.CallCount);

            await new CapabilityAIFunction(runtime, descriptor, allowMutation: true)
                .InvokeAsync(new AIFunctionArguments());
            Assert.Equal(1, provider.CallCount);
            Assert.True(provider.LastRequest.Context.AllowStateMutation);
            Assert.True(provider.LastRequest.Context.AllowExternalSideEffects);
        }
    }

    [Fact]
    public void A2AHostConfig_ExternalMutationsAreOptIn()
    {
        Assert.False(new LiveLink.Agent.A2A.A2AHostConfig().AllowExternalMutationTools);
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        var provider = new Provider
        {
            Capabilities = new[] { new CapabilityDescriptor { Id = "example.echo" } },
            Result = CapabilityResult.Ok("{}")
        };
        var runtime = CreateRuntime(provider);
        var function = new CapabilityAIFunction(runtime, provider.Capabilities[0], allowMutation: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await function.InvokeAsync(new AIFunctionArguments(), cts.Token));
        Assert.Equal(0, provider.CallCount);
    }

    private static CapabilityRuntime CreateRuntime(Provider provider)
    {
        var runtime = new CapabilityRuntime();
        runtime.RegisterProvider(provider);
        return runtime;
    }

    private sealed class Provider : ICapabilityProvider
    {
        internal IReadOnlyList<CapabilityDescriptor> Capabilities { get; set; } = Array.Empty<CapabilityDescriptor>();
        internal CapabilityResult Result { get; set; }
        internal CapabilityRequest LastRequest { get; private set; }
        internal int CallCount { get; private set; }

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities() => Capabilities;

        public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }
    }
}
