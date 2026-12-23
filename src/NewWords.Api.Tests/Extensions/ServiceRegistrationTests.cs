using AutoMapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NewWords.Api.Extensions;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Extensions;

public class ServiceRegistrationTests
{
    [Fact]
    public void RegisterServices_EveryServiceCanBeConstructed()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.RegisterServices();

        // Registered in Program.cs.
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(Mock.Of<ISqlSugarClient>());
        services.AddSingleton(Mock.Of<IMapper>());
        services.AddSingleton(Mock.Of<IHttpContextAccessor>());
        services.AddSingleton(Mock.Of<IWebHostEnvironment>());

        // Validation covers missing registrations and ambiguous constructors, which production
        // would otherwise report only when a request first needs the service.
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
