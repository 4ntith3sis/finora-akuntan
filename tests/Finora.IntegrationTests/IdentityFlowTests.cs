using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Finora.API.Services;

namespace Finora.IntegrationTests;

[Collection("finora-postgres")]
public sealed class IdentityFlowTests : IAsyncLifetime
{
    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _csrf = "";

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connection))
            throw new InvalidOperationException("Set FINORA_TEST_CONNECTION to a dedicated isolated PostgreSQL test database.");
        if (_connection.Contains("finora_dev", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("FINORA_TEST_CONNECTION must not target finora_dev.");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.ConfigureTestServices(services =>
            {
                services.AddDbContext<FinoraDbContext>(options => options.UseNpgsql(_connection));
            });
        });
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        await db.Database.MigrateAsync();
        foreach (var roleName in new[] { "Administrator", "Accountant", "Viewer" })
        {
            if (!await db.Roles.AnyAsync(role => role.Name == roleName))
                db.Roles.Add(new AppRole { Id = Guid.NewGuid(), Name = roleName, NormalizedName = roleName.ToUpperInvariant() });
        }
        await db.SaveChangesAsync();
        await FetchCsrfAsync();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Anonymous_management_is_denied_and_mutations_require_csrf()
    {
        if (_client is null) return;
        Assert.NotEqual(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/users")).StatusCode);
        using var noTokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new { email = "nobody@example.test", password = "Invalid-pass-123!" }) };
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(noTokenRequest)).StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(_csrf));
    }

    [Fact]
    public async Task Login_roles_admin_routes_and_audit_work_against_postgres()
    {
        if (_client is null || _factory is null) return;
        var email = $"phase1-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var administratorRole = await db.Roles.SingleAsync(role => role.Name == "Administrator");
            var admin = new AppUser
            {
                Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
                NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
                FullName = "Integration Administrator", SecurityStamp = Guid.NewGuid().ToString()
            };
            admin.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(admin, "Strong-pass-123!");
            db.Users.Add(admin);
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = administratorRole.Id });
            await db.SaveChangesAsync();
        }

        var login = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Strong-pass-123!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), value => value.Contains("Finora.Auth", StringComparison.Ordinal));
        var me = await _client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Contains("Administrator", me.GetProperty("data").GetProperty("roles").EnumerateArray().Select(x => x.GetString()));
        await FetchCsrfAsync();

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/audit-logs")).StatusCode);
        var create = await SendWithCsrfAsync("/api/v1/users", new { fullName = "New Viewer", email = $"viewer-{Guid.NewGuid():N}@example.test", password = "Viewer-pass-123!", roles = new[] { "Viewer" } });
        var createBody = await create.Content.ReadAsStringAsync();
        Assert.True(create.StatusCode == HttpStatusCode.Created, $"Expected Created, got {(int)create.StatusCode}: {createBody}");
        var logs = await _client.GetFromJsonAsync<JsonElement>("/api/v1/audit-logs");
        Assert.Contains(logs.GetProperty("data").GetProperty("items").EnumerateArray(), entry => entry.GetProperty("action").GetString() == "UserCreated");

        var logout = await SendEmptyWithCsrfAsync("/api/v1/auth/logout");
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Invalid_password_is_generic_and_creates_failure_audit()
    {
        if (_client is null || _factory is null) return;
        var email = $"invalid-{Guid.NewGuid():N}@example.test";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var invalidUser = new AppUser { Id = Guid.NewGuid(), UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
            invalidUser.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(invalidUser, "Valid-pass-123!");
            db.Users.Add(invalidUser);
            await db.SaveChangesAsync();
        }
        var response = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Wrong-password-123!" });
        var responseText = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"Expected Unauthorized, got {(int)response.StatusCode}: {responseText}");
        var body = responseText;
        Assert.Contains("tidak valid", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PasswordHash", body);
    }

    [Fact]
    public async Task Inactive_accounts_are_denied_and_viewer_cannot_access_admin_routes()
    {
        if (_client is null || _factory is null) return;
        var inactiveEmail = $"inactive-{Guid.NewGuid():N}@example.test";
        var viewerEmail = $"viewer-{Guid.NewGuid():N}@example.test";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var viewerRole = await db.Roles.SingleAsync(role => role.Name == "Viewer");
            var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>();
            foreach (var (email, active, role) in new[] { (inactiveEmail, false, (AppRole?)null), (viewerEmail, true, viewerRole) })
            {
                var user = new AppUser { Id = Guid.NewGuid(), UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = active, SecurityStamp = Guid.NewGuid().ToString() };
                user.PasswordHash = hasher.HashPassword(user, "Strong-pass-123!");
                db.Users.Add(user);
                if (role is not null) db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = user.Id, RoleId = role.Id });
            }
            await db.SaveChangesAsync();
        }

        var denied = await SendWithCsrfAsync("/api/v1/auth/login", new { email = inactiveEmail, password = "Strong-pass-123!" });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await FetchCsrfAsync();
        var viewerLogin = await SendWithCsrfAsync("/api/v1/auth/login", new { email = viewerEmail, password = "Strong-pass-123!" });
        Assert.Equal(HttpStatusCode.OK, viewerLogin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/audit-logs")).StatusCode);
    }

    [Fact]
    public async Task Repeated_bad_passwords_trigger_lockout()
    {
        if (_client is null || _factory is null) return;
        var email = $"lockout-{Guid.NewGuid():N}@example.test";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var user = new AppUser { Id = Guid.NewGuid(), UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), IsActive = true, LockoutEnabled = true, SecurityStamp = Guid.NewGuid().ToString() };
            user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, "Strong-pass-123!");
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) await FetchCsrfAsync();
            var response = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Wrong-pass-123!" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var locked = await verifyDb.Users.SingleAsync(user => user.Email == email);
        Assert.True(locked.LockoutEnd > DateTimeOffset.UtcNow,
            $"Expected active lockout after five failures; count={locked.AccessFailedCount}, end={locked.LockoutEnd}");
    }

    [Fact]
    public async Task Accountant_is_authenticated_but_user_management_remains_admin_only()
    {
        if (_client is null || _factory is null) return;
        var email = $"accountant-{Guid.NewGuid():N}@example.test";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var role = await db.Roles.SingleAsync(item => item.Name == "Accountant");
            var user = new AppUser { Id = Guid.NewGuid(), UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
            user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, "Strong-pass-123!");
            db.Users.Add(user);
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = user.Id, RoleId = role.Id });
            await db.SaveChangesAsync();
        }
        var response = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Strong-pass-123!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/audit-logs")).StatusCode);
    }

    [Fact]
    public async Task Audit_logs_are_append_only_at_the_context_boundary()
    {
        if (_factory is null) return;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var entry = await db.AuditLogs.FirstAsync();
        entry.Description = "tamper attempt";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Last_administrator_cannot_be_disabled_or_demoted()
    {
        if (_client is null || _factory is null) return;
        var email = $"last-admin-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var activeIds = new List<Guid>();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var role = await db.Roles.SingleAsync(item => item.Name == "Administrator");
            var activeAdmins = await db.UserRoles.Where(link => link.RoleId == role.Id && db.Users.Any(user => user.Id == link.UserId && user.IsActive)).Select(link => link.UserId).ToListAsync();
            activeIds.AddRange(activeAdmins);
            foreach (var adminId in activeAdmins)
            {
                var existingAdmin = await db.Users.SingleAsync(user => user.Id == adminId);
                existingAdmin.IsActive = false;
            }
            var user = new AppUser { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
            user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, "Strong-pass-123!");
            db.Users.Add(user);
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
            await db.SaveChangesAsync();
        }
        var login = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Strong-pass-123!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await FetchCsrfAsync();
        var disable = await SendWithCsrfAsync($"/api/v1/users/{id}/status", new { isActive = false }, HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.Conflict, disable.StatusCode);
        await FetchCsrfAsync();
        var demote = await SendWithCsrfAsync($"/api/v1/users/{id}/roles", new { roles = new[] { "Viewer" } }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        await using var restoreScope = _factory.Services.CreateAsyncScope();
        var restoreDb = restoreScope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var admins = await restoreDb.Users.Where(user => activeIds.Contains(user.Id)).ToListAsync();
        foreach (var admin in admins) admin.IsActive = true;
        await restoreDb.SaveChangesAsync();
    }

    [Fact]
    public async Task Concurrent_admin_demotions_preserve_at_least_one_active_administrator()
    {
        if (_factory is null) return;
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var previousAdminIds = new List<Guid>();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var role = await db.Roles.SingleAsync(item => item.Name == "Administrator");
            previousAdminIds = await db.UserRoles.Where(link => link.RoleId == role.Id && db.Users.Any(user => user.Id == link.UserId && user.IsActive)).Select(link => link.UserId).ToListAsync();
            var previousAdmins = await db.Users.Where(user => previousAdminIds.Contains(user.Id)).ToListAsync();
            foreach (var previousAdmin in previousAdmins) previousAdmin.IsActive = false;
            foreach (var id in ids)
            {
                var email = $"concurrent-{id:N}@example.test";
                var user = new AppUser { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
                user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, "Strong-pass-123!");
                db.Users.Add(user);
                db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
            }
            await db.SaveChangesAsync();
        }

        var tasks = ids.Select(id => Task.Run(async () =>
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var guard = scope.ServiceProvider.GetRequiredService<LastAdministratorGuard>();
            return await guard.ExecuteIfNotLastAsync<bool>(id, async () =>
            {
                var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
                var user = await db.Users.SingleAsync(item => item.Id == id);
                user.IsActive = false;
                await db.SaveChangesAsync();
                return true;
            }, CancellationToken.None);
        })).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Single(results, result => result);

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var roleId = await verifyDb.Roles.Where(item => item.Name == "Administrator").Select(item => item.Id).SingleAsync();
        var active = await verifyDb.UserRoles.CountAsync(link => link.RoleId == roleId && verifyDb.Users.Any(user => user.Id == link.UserId && user.IsActive));
        Assert.True(active >= 1);
        var restoreAdmins = await verifyDb.Users.Where(user => previousAdminIds.Contains(user.Id)).ToListAsync();
        foreach (var previousAdmin in restoreAdmins) previousAdmin.IsActive = true;
        await verifyDb.SaveChangesAsync();
    }

    [Fact]
    public async Task Administrator_can_update_user_status_and_roles_with_audit()
    {
        if (_client is null || _factory is null) return;
        var email = $"management-admin-{Guid.NewGuid():N}@example.test";
        Guid targetId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var adminRole = await db.Roles.SingleAsync(item => item.Name == "Administrator");
            var targetRole = await db.Roles.SingleAsync(item => item.Name == "Viewer");
            var admin = new AppUser { Id = Guid.NewGuid(), UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
            admin.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(admin, "Strong-pass-123!");
            var targetEmail = $"target-{Guid.NewGuid():N}@example.test";
            var target = new AppUser { Id = Guid.NewGuid(), UserName = targetEmail, NormalizedUserName = targetEmail.ToUpperInvariant(), Email = targetEmail, NormalizedEmail = targetEmail.ToUpperInvariant(), IsActive = true, SecurityStamp = Guid.NewGuid().ToString() };
            targetId = target.Id;
            target.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(target, "Strong-pass-123!");
            db.Users.AddRange(admin, target);
            db.UserRoles.AddRange(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = admin.Id, RoleId = adminRole.Id }, new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = target.Id, RoleId = targetRole.Id });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = "Strong-pass-123!" })).StatusCode);
        await FetchCsrfAsync();
        var profile = await SendWithCsrfAsync($"/api/v1/users/{targetId}", new { fullName = "Updated Target", email = $"renamed-{Guid.NewGuid():N}@example.test" }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        await FetchCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/users/{targetId}/roles", new { roles = new[] { "Accountant" } }, HttpMethod.Put)).StatusCode);
        await FetchCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/users/{targetId}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        var logs = await _client.GetFromJsonAsync<JsonElement>("/api/v1/audit-logs");
        var actions = logs.GetProperty("data").GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString()).ToArray();
        Assert.Contains("UserUpdated", actions);
        Assert.Contains("UserRolesChanged", actions);
        Assert.Contains("UserStatusChanged", actions);
    }

    [Fact]
    public async Task Bootstrap_is_idempotent_and_does_not_overwrite_existing_admin()
    {
        if (_factory is null) return;
        var email = $"bootstrap-{Guid.NewGuid():N}@example.test";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bootstrap:Enabled"] = "true",
            ["Bootstrap:Email"] = email,
            ["Bootstrap:FullName"] = "Bootstrap Admin",
            ["Bootstrap:Password"] = "Bootstrap-pass-123!"
        }).Build();
        var logger = NullLogger<Program>.Instance;
        await BootstrapService.RunAsync(_factory.Services, configuration, logger);
        Guid id;
        string hash;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == email);
            id = user.Id;
            hash = user.PasswordHash!;
            Assert.True(await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>().IsInRoleAsync(user, "Administrator"));
        }
        await BootstrapService.RunAsync(_factory.Services, configuration, logger);
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var verified = await verifyDb.Users.SingleAsync(item => item.Email == email);
        Assert.Equal(id, verified.Id);
        Assert.Equal(hash, verified.PasswordHash);
        Assert.Equal(1, await verifyDb.Users.CountAsync(item => item.Email == email));
    }

    private async Task FetchCsrfAsync()
    {
        using var response = await _client!.GetAsync("/api/v1/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        _csrf = json.RootElement.GetProperty("data").GetProperty("token").GetString()!;
    }

    private async Task<HttpResponseMessage> SendWithCsrfAsync(string path, object payload, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", _csrf);
        var response = await _client!.SendAsync(request);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("token", out var token)) _csrf = token.GetString()!;
        return response;
    }

    private async Task<HttpResponseMessage> SendEmptyWithCsrfAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-CSRF-TOKEN", _csrf);
        return await _client!.SendAsync(request);
    }
}
