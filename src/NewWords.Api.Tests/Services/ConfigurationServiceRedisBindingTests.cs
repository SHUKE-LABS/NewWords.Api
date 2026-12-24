using FluentAssertions;
using LLM.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// Locks the Redis-backed key layout for issue #19. ConfigManager.Provider stores
/// each Redis key "newwords.api:&lt;path&gt;" as a flat IConfiguration key "&lt;path&gt;"
/// with a string value (it does no JSON parsing). These tests feed ConfigurationService
/// the exact flat keys the provider emits and assert the existing shapes still bind,
/// so the documented layout cannot drift without a failing test — no live Redis needed.
/// </summary>
public class ConfigurationServiceRedisBindingTests
{
    [Fact]
    public void Agents_BindFromFlatIndexedKeys_AsEmittedByRedisProvider()
    {
        // Keys are what RedisConfigurationProvider produces after stripping the
        // "newwords.api:" project prefix from "newwords.api:Agents:0:Provider" etc.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agents:0:Provider"] = "openai",
                ["Agents:0:BaseUrl"] = "https://api.openai.com/v1",
                ["Agents:0:ApiKey"] = "openai-key",
                ["Agents:0:Models:0"] = "gpt-6-luna",
                ["Agents:1:Provider"] = "openrouter",
                ["Agents:1:BaseUrl"] = "https://openrouter.ai/api/v1",
                ["Agents:1:ApiKey"] = "openrouter-key",
                ["Agents:1:Models:0"] = "openai/gpt-6-luna",
                ["Agents:1:Models:1"] = "openai/gpt-5.6-luna",
            })
            .Build();

        var service = new ConfigurationService(configuration);

        service.Agents.Select(a => $"{a.Provider}:{a.ModelName}:{a.BaseUrl}:{a.ApiKey}")
            .Should()
            .Equal(
                "openai:gpt-6-luna:https://api.openai.com/v1:openai-key",
                "openrouter:openai/gpt-6-luna:https://openrouter.ai/api/v1:openrouter-key",
                "openrouter:openai/gpt-5.6-luna:https://openrouter.ai/api/v1:openrouter-key");
    }

    [Fact]
    public void PreferredExplanationModels_BindFromFlatIndexedKeys_AsEmittedByRedisProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Explanation:PreferredModels:0"] = "gpt-6-luna",
                ["Explanation:PreferredModels:1"] = "openai/gpt-6-luna",
                ["Explanation:PreferredModels:2"] = "openai/gpt-5.6-luna",
            })
            .Build();

        var service = new ConfigurationService(configuration);

        service.PreferredExplanationModels
            .Should()
            .Equal("gpt-6-luna", "openai/gpt-6-luna", "openai/gpt-5.6-luna");
    }

    [Fact]
    public void Agents_ReflectLiveConfigurationChange_WithoutReconstruction()
    {
        // Simulates a Redis-backed reload (#20): the IConfiguration underneath the
        // long-lived singleton changes, and the next read must reflect it — no restart,
        // no new ConfigurationService instance.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agents:0:Provider"] = "openai",
                ["Agents:0:BaseUrl"] = "https://api.openai.com/v1",
                ["Agents:0:ApiKey"] = "old-openai-key",
                ["Agents:0:Models:0"] = "gpt-6-luna",
                ["Agents:1:Provider"] = "openrouter",
                ["Agents:1:BaseUrl"] = "https://openrouter.ai/api/v1",
                ["Agents:1:ApiKey"] = "old-openrouter-key",
                ["Agents:1:Models:0"] = "openai/gpt-6-luna",
                ["Agents:1:Models:1"] = "openai/gpt-5.6-luna",
                ["Explanation:PreferredModels:0"] = "gpt-6-luna",
                ["Explanation:PreferredModels:1"] = "openai/gpt-6-luna",
                ["Explanation:PreferredModels:2"] = "openai/gpt-5.6-luna",
            })
            .Build();

        var service = new ConfigurationService(configuration);

        service.Agents.Select(agent => agent.ApiKey)
            .Should()
            .Equal("old-openai-key", "old-openrouter-key", "old-openrouter-key");
        service.PreferredExplanationModels
            .Should()
            .Equal("gpt-6-luna", "openai/gpt-6-luna", "openai/gpt-5.6-luna");

        // Mutate the live configuration after construction.
        configuration["Agents:0:ApiKey"] = "new-openai-key";
        configuration["Agents:1:ApiKey"] = "new-openrouter-key";
        configuration["Agents:1:Models:2"] = "openai/gpt-5.6-luna";
        configuration["Explanation:PreferredModels:0"] = "openai/gpt-6-luna";

        service.Agents.Select(agent => $"{agent.ModelName}:{agent.ApiKey}")
            .Should()
            .Equal(
                "gpt-6-luna:new-openai-key",
                "openai/gpt-6-luna:new-openrouter-key",
                "openai/gpt-5.6-luna:new-openrouter-key",
                "openai/gpt-5.6-luna:new-openrouter-key");
        service.PreferredExplanationModels
            .Should()
            .Equal("openai/gpt-6-luna", "openai/gpt-6-luna", "openai/gpt-5.6-luna");
    }
}
