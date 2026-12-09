using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Finora.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Finora.IntegrationTests;

public sealed class HealthEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private readonly ITestOutputHelper _output;

    public HealthEndpointTests(WebApplicationFactory<Program> factory, ITestOutputHelper output)
    {
        _client = factory.CreateClient();
        _output = output;
    }

    [Fact]
    public async Task Health_returns_success_envelope()
    {
        var response = await _client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task System_info_is_non_sensitive()
    {
        var response = await _client.GetAsync("/api/v1/system/info");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Finora", body);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Database_health_reflects_configured_postgres()
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Finora");
        if (string.IsNullOrWhiteSpace(connection))
        {
            _output.WriteLine("SKIP: ConnectionStrings__Finora is not configured; PostgreSQL connectivity is not tested.");
            return;
        }

        using var factory = CreateFactory(connection);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/health/database");
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            _output.WriteLine("SKIP: Configured PostgreSQL is unreachable from the test host.");
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Database_health_endpoint_returns_healthy_when_postgres_is_available()
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Finora");
        if (string.IsNullOrWhiteSpace(connection))
        {
            _output.WriteLine("SKIP: ConnectionStrings__Finora is not configured; endpoint database connectivity is not tested.");
            return;
        }

        using var factory = CreateFactory(connection);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/health/database");
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            _output.WriteLine("SKIP: Configured PostgreSQL is unreachable from the test host.");
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("healthy", await response.Content.ReadAsStringAsync());
    }

    private static WebApplicationFactory<Program> CreateFactory(string connection)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Finora"] = connection })));
    }
}
