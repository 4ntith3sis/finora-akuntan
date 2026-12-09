using Finora.API.Contracts;
using Finora.API.Endpoints;
using Finora.API.Services;
using Finora.Infrastructure.Persistence;
using Finora.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddHealthChecks();
builder.Services.AddDbContext<FinoraDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Finora")
        ?? throw new InvalidOperationException("ConnectionStrings:Finora must be configured.")));
builder.Services.AddIdentityCore<AppUser>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 12;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.AllowedForNewUsers = true;
    options.SignIn.RequireConfirmedEmail = false;
})
    .AddRoles<AppRole>()
    .AddEntityFrameworkStores<FinoraDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "Finora.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = async context =>
    {
        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>();
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = id is null ? null : await users.FindByIdAsync(id);
        if (user is null || !user.IsActive) context.RejectPrincipal();
    };
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
{
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().Build();
    options.AddPolicy("Administrator", policy => policy.RequireRole("Administrator"));
    options.AddPolicy("AccountingWriter", policy => policy.RequireRole("Administrator", "Accountant"));
    options.AddPolicy("Authenticated", policy => policy.RequireAuthenticatedUser());
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.SuppressXFrameOptionsHeader = true;
    options.Cookie.Name = "Finora.Csrf";
    options.Cookie.HttpOnly = false;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddScoped<AuditWriter>();
builder.Services.AddScoped<LastAdministratorGuard>();
builder.Services.AddScoped<CsrfEndpointFilter>();
builder.Services.AddScoped<AccountingReportService>();
builder.Services.AddScoped<FinancialStatementService>();
builder.Services.AddScoped<PeriodEndValidationService>();
builder.Services.AddScoped<PeriodEndOperations>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.AddCors(options => options.AddPolicy("Web", policy =>
{
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
        ?? (builder.Environment.IsDevelopment() ? ["http://localhost:3000"] : []);
    if (allowedOrigins.Length == 0)
        throw new InvalidOperationException("Cors:AllowedOrigins must be configured outside Development.");
    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
        // Ekspor CSV Phase 4: browser web perlu membaca nama berkas otoritatif dari backend.
        .WithExposedHeaders("Content-Disposition");
}));

var app = builder.Build();
if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
    await db.Database.MigrateAsync();
}
await BootstrapService.RunAsync(app.Services, app.Configuration, app.Logger);
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Finora.UnhandledException");
    // Malformed request bodies (invalid enum strings, wrong types) surface here as thrown
    // JsonExceptions because an exception handler is registered; they must stay 400 responses.
    var invalidRequest = exception is System.Text.Json.JsonException or BadHttpRequestException;
    if (invalidRequest)
        logger.LogWarning(exception, "Invalid request body for {Path}.", context.Request.Path);
    else
        logger.LogError(exception, "Unhandled exception while processing {Path}.", context.Request.Path);
    context.Response.StatusCode = invalidRequest ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
    context.Response.ContentType = "application/json";
    await context.Response.WriteAsJsonAsync(new ApiResponse<object>(false,
        invalidRequest ? "Format permintaan tidak valid." : "Terjadi kesalahan internal.", null,
        new { code = invalidRequest ? "INVALID_REQUEST" : "INTERNAL_ERROR" }));
}));
app.UseCors("Web");
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    if (context.Request.IsHttps) context.Response.Headers.StrictTransportSecurity = "max-age=31536000; includeSubDomains";
    await next();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapGet("/api/v1/auth/csrf", (IAntiforgery antiforgery, HttpContext context) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new ApiResponse<object>(true, "Token CSRF tersedia.", new { token = tokens.RequestToken }));
}).AllowAnonymous();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/api/health", () => Results.Ok(new ApiResponse<object>(true, "API sehat.", new { status = "healthy" })))
    .AllowAnonymous()
    .WithName("ApiHealth");

app.MapGet("/api/health/database", async (FinoraDbContext db, ILogger<Program> logger, CancellationToken ct) =>
{
    try
    {
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.CloseConnectionAsync();
        return Results.Ok(new ApiResponse<object>(true, "Database terhubung.", new { status = "healthy" }));
    }
    catch (Exception exception)
    {
        logger.LogWarning(exception, "Database health probe failed.");
        return Results.Json(new ApiResponse<object>(false, "Database tidak tersedia.", null, new { code = "DATABASE_UNAVAILABLE" }), statusCode: 503);
    }
}).AllowAnonymous().WithName("DatabaseHealth");

app.MapGet("/api/v1/system/info", (IHostEnvironment environment) => Results.Ok(
    new ApiResponse<object>(true, "Informasi sistem.", new
    {
        name = "Finora",
        version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0",
        environment = environment.EnvironmentName,
        runtime = $".NET {Environment.Version.Major}.{Environment.Version.Minor}"
    }))).AllowAnonymous().WithName("SystemInfo");

var companyEndpoints = app.MapGroup("/api/v1/company").RequireAuthorization("Authenticated");
companyEndpoints.MapGet("", async (FinoraDbContext db, CancellationToken ct) =>
{
    var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(ct);
    return company is null
        ? Results.NotFound(new ApiResponse<object>(false, "Profil perusahaan belum tersedia.", null))
        : Results.Ok(new ApiResponse<object>(true, "Profil perusahaan.", CompanyResponse.From(company)));
});
companyEndpoints.MapPost("", async (CompanyRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var validation = ValidateCompany(request);
    if (validation is not null) return Results.BadRequest(new ApiResponse<object>(false, validation, null));
    if (await db.Companies.AnyAsync(ct)) return Results.Conflict(new ApiResponse<object>(false, "Profil perusahaan sudah dibuat.", null));
    var company = CompanyResponse.ToEntity(request);
    db.Companies.Add(company);
    audit.Add(CurrentUserId(context), "CompanyCreated", "Company", company.Id.ToString(), "Profil perusahaan dibuat.", context);
    try
    {
        await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException)
    {
        return Results.Conflict(new ApiResponse<object>(false, "Profil perusahaan sudah dibuat.", null));
    }
    return Results.Created("/api/v1/company", new ApiResponse<object>(true, "Profil perusahaan dibuat.", CompanyResponse.From(company)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
companyEndpoints.MapPut("", async (CompanyRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var validation = ValidateCompany(request);
    if (validation is not null) return Results.BadRequest(new ApiResponse<object>(false, validation, null));
    var company = await db.Companies.SingleOrDefaultAsync(ct);
    if (company is null) return Results.NotFound(new ApiResponse<object>(false, "Profil perusahaan belum tersedia.", null));
    CompanyResponse.Apply(company, request);
    audit.Add(CurrentUserId(context), "CompanyUpdated", "Company", company.Id.ToString(), "Profil perusahaan diperbarui.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Profil perusahaan diperbarui.", CompanyResponse.From(company)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

var accountEndpoints = app.MapGroup("/api/v1/accounts").RequireAuthorization("Authenticated");
accountEndpoints.MapGet("/types", () => Results.Ok(new ApiResponse<object>(true, "Jenis akun.",
    Enum.GetValues<Finora.Domain.Entities.AccountType>().Select(x => new { value = x.ToString(), label = AccountTypeLabel(x), normalBalance = Finora.Domain.AccountingRules.ExpectedNormalBalance(x).ToString() }))));
accountEndpoints.MapGet("", async (FinoraDbContext db, string? search, Finora.Domain.Entities.AccountType? type,
    bool? active, bool? header, string? sort, int page = 1, int pageSize = 50, CancellationToken ct = default) =>
{
    page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
    var query = db.Accounts.AsNoTracking();
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim().ToLowerInvariant();
        query = query.Where(x => x.AccountCode.ToLower().Contains(term) || x.AccountName.ToLower().Contains(term));
    }
    if (type.HasValue) query = query.Where(x => x.AccountType == type.Value);
    if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
    if (header.HasValue) query = query.Where(x => x.IsHeader == header.Value);
    query = sort switch
    {
        "name" => query.OrderBy(x => x.AccountName).ThenBy(x => x.AccountCode),
        "order" => query.OrderBy(x => x.DisplayOrder).ThenBy(x => x.AccountCode),
        _ => query.OrderBy(x => x.AccountCode)
    };
    var total = await query.CountAsync(ct);
    var items = await query.Skip((page - 1) * pageSize).Take(pageSize)
        .Select(x => new { x.Id, x.AccountCode, x.AccountName, x.Description, AccountType = x.AccountType.ToString(), NormalBalance = x.NormalBalance.ToString(), x.ParentAccountId, ParentAccountName = x.ParentAccount == null ? null : x.ParentAccount.AccountName, x.IsHeader, x.IsSystemAccount, x.IsActive, x.DisplayOrder }).ToListAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Daftar akun.", new { items, total, page, pageSize }));
});
accountEndpoints.MapGet("/tree", async (FinoraDbContext db, CancellationToken ct) =>
{
    var rows = await db.Accounts.AsNoTracking().OrderBy(x => x.DisplayOrder).ThenBy(x => x.AccountCode)
        .Select(x => new { x.Id, x.AccountCode, x.AccountName, x.Description, AccountType = x.AccountType.ToString(), NormalBalance = x.NormalBalance.ToString(), x.ParentAccountId, x.IsHeader, x.IsSystemAccount, x.IsActive, x.DisplayOrder }).ToListAsync(ct);
    var lookup = rows.ToDictionary(x => x.Id, x => new AccountTreeNode(x.Id, x.AccountCode, x.AccountName, x.Description, x.AccountType, x.NormalBalance, x.ParentAccountId, x.IsHeader, x.IsSystemAccount, x.IsActive, x.DisplayOrder, []));
    var roots = new List<AccountTreeNode>();
    foreach (var item in lookup.Values)
    {
        if (item.ParentAccountId is Guid parentId && lookup.TryGetValue(parentId, out var parent)) parent.Children.Add(item);
        else roots.Add(item);
    }
    return Results.Ok(new ApiResponse<object>(true, "Struktur akun.", roots));
});
accountEndpoints.MapGet("/{id:guid}", async (Guid id, FinoraDbContext db, CancellationToken ct) =>
{
    var x = await db.Accounts.AsNoTracking().Include(x => x.ParentAccount).SingleOrDefaultAsync(x => x.Id == id, ct);
    return x is null ? Results.NotFound(new ApiResponse<object>(false, "Akun tidak ditemukan.", null)) : Results.Ok(new ApiResponse<object>(true, "Detail akun.", AccountDto(x, x.ParentAccount?.AccountName)));
});
accountEndpoints.MapPost("", async (AccountRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    if (request.IsHeader == false && request.ParentAccountId is null) return Results.BadRequest(new ApiResponse<object>(false, "Akun detail harus memiliki akun induk.", null));
    var issue = await ValidateAccount(request, null, db, ct);
    if (issue is not null) return Results.BadRequest(new ApiResponse<object>(false, issue, null));
    if (await db.Accounts.AnyAsync(x => x.AccountCode == request.AccountCode.Trim(), ct)) return Results.Conflict(new ApiResponse<object>(false, "Kode akun sudah digunakan.", null));
    var x = new Finora.Domain.Entities.Account { Id = Guid.NewGuid() };
    ApplyAccount(x, request);
    var parentName = request.ParentAccountId is Guid parentId
        ? await db.Accounts.AsNoTracking().Where(y => y.Id == parentId).Select(y => y.AccountName).SingleOrDefaultAsync(ct)
        : null;
    db.Accounts.Add(x);
    audit.Add(CurrentUserId(context), "AccountCreated", "Account", x.Id.ToString(), "Akun dibuat.", context);
    try
    {
        await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException)
    {
        return Results.Conflict(new ApiResponse<object>(false, "Kode akun sudah digunakan.", null));
    }
    return Results.Created($"/api/v1/accounts/{x.Id}", new ApiResponse<object>(true, "Akun dibuat.", AccountDto(x, parentName)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
accountEndpoints.MapPut("/{id:guid}", async (Guid id, AccountRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var x = await db.Accounts.Include(x => x.ParentAccount).SingleOrDefaultAsync(x => x.Id == id, ct);
    if (x is null) return Results.NotFound(new ApiResponse<object>(false, "Akun tidak ditemukan.", null));
    if (request.IsHeader == false && request.ParentAccountId is null) return Results.BadRequest(new ApiResponse<object>(false, "Akun detail harus memiliki akun induk.", null));
    if (x.IsHeader && !request.IsHeader && await db.Accounts.AnyAsync(y => y.ParentAccountId == id, ct))
        return Results.Conflict(new ApiResponse<object>(false, "Akun header memiliki akun anak dan tidak dapat diubah menjadi akun detail.", null));
    if (x.IsSystemAccount && (request.AccountCode.Trim() != x.AccountCode || request.AccountType != x.AccountType || request.NormalBalance != x.NormalBalance || request.ParentAccountId != x.ParentAccountId || request.IsHeader != x.IsHeader)) return Results.Conflict(new ApiResponse<object>(false, "Struktur akun sistem tidak dapat diubah.", null));
    var issue = await ValidateAccount(request, id, db, ct);
    if (issue is not null) return Results.BadRequest(new ApiResponse<object>(false, issue, null));
    if (await db.Accounts.AnyAsync(y => y.Id != id && y.AccountCode == request.AccountCode.Trim(), ct)) return Results.Conflict(new ApiResponse<object>(false, "Kode akun sudah digunakan.", null));
    ApplyAccount(x, request);
    audit.Add(CurrentUserId(context), "AccountUpdated", "Account", id.ToString(), "Akun diperbarui.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Akun diperbarui.", AccountDto(x, x.ParentAccount?.AccountName)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
accountEndpoints.MapPatch("/{id:guid}/status", async (Guid id, StatusRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var x = await db.Accounts.SingleOrDefaultAsync(x => x.Id == id, ct);
    if (x is null) return Results.NotFound(new ApiResponse<object>(false, "Akun tidak ditemukan.", null));
    if (x.IsSystemAccount) return Results.Conflict(new ApiResponse<object>(false, "Status akun sistem tidak dapat diubah.", null));
    if (x.IsHeader && !request.IsActive && await db.Accounts.AnyAsync(y => y.ParentAccountId == id && y.IsActive, ct)) return Results.Conflict(new ApiResponse<object>(false, "Akun header memiliki akun anak aktif.", null));
    x.IsActive = request.IsActive;
    audit.Add(CurrentUserId(context), request.IsActive ? "AccountActivated" : "AccountDeactivated", "Account", id.ToString(), "Status akun diubah.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Status akun diperbarui.", new { x.Id, x.IsActive }));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
accountEndpoints.MapPost("/template", async (FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var templates = AccountTemplate.Get();
    var existingCodes = await db.Accounts.Select(x => x.AccountCode).ToListAsync(ct);
    var ids = templates.ToDictionary(x => x.AccountCode, _ => Guid.NewGuid(), StringComparer.Ordinal);
    var created = new List<Finora.Domain.Entities.Account>();
    foreach (var item in templates)
    {
        if (existingCodes.Contains(item.AccountCode, StringComparer.OrdinalIgnoreCase)) continue;
        created.Add(new Finora.Domain.Entities.Account
        {
            Id = ids[item.AccountCode], AccountCode = item.AccountCode, AccountName = item.AccountName,
            AccountType = item.AccountType, NormalBalance = Finora.Domain.AccountingRules.ExpectedNormalBalance(item.AccountType),
            ParentAccountId = item.ParentCode is null ? null : ids[item.ParentCode], IsHeader = item.IsHeader,
            IsSystemAccount = item.IsSystemAccount, IsActive = true, DisplayOrder = item.DisplayOrder
        });
    }
    if (created.Count > 0) db.Accounts.AddRange(created);
    audit.Add(CurrentUserId(context), "CoaTemplateInitialized", "Account", null, "Template bagan akun diinisialisasi; akun yang ada tidak ditimpa.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Template COA diproses tanpa menimpa akun yang ada.", new { added = created.Count, unchanged = templates.Length - created.Count }));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

var periodEndpoints = app.MapGroup("/api/v1/fiscal-periods").RequireAuthorization("Authenticated");
periodEndpoints.MapGet("", async (FinoraDbContext db, int? year, Finora.Domain.Entities.FiscalPeriodStatus? status, CancellationToken ct) =>
{
    var query = db.FiscalPeriods.AsNoTracking();
    if (year.HasValue)
    {
        var yearStart = new DateOnly(year.Value, 1, 1);
        var yearEnd = new DateOnly(year.Value, 12, 31);
        query = query.Where(x => x.StartDate <= yearEnd && yearStart <= x.EndDate);
    }
    if (status.HasValue) query = query.Where(x => x.Status == status.Value);
    var entities = await query.OrderBy(x => x.StartDate).ThenBy(x => x.PeriodType).ToListAsync(ct);
    var list = entities.Select(PeriodDto).ToList();
    return Results.Ok(new ApiResponse<object>(true, "Daftar periode fiskal.", new { items = list, total = list.Count }));
});
periodEndpoints.MapGet("/current", async (FinoraDbContext db, CancellationToken ct) =>
{
    var current = await db.FiscalPeriods.AsNoTracking().SingleOrDefaultAsync(x => x.IsCurrent, ct);
    return current is null ? Results.NotFound(new ApiResponse<object>(false, "Periode aktif belum ditentukan.", null)) : Results.Ok(new ApiResponse<object>(true, "Periode aktif.", PeriodDto(current)));
});
periodEndpoints.MapGet("/{id:guid}", async (Guid id, FinoraDbContext db, CancellationToken ct) =>
{
    var x = await db.FiscalPeriods.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    return x is null ? Results.NotFound(new ApiResponse<object>(false, "Periode tidak ditemukan.", null)) : Results.Ok(new ApiResponse<object>(true, "Detail periode.", PeriodDto(x)));
});
periodEndpoints.MapPost("", async (FiscalPeriodRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var (issue, parentId) = await ValidatePeriod(request, null, db, ct);
    if (issue is not null) return Results.BadRequest(new ApiResponse<object>(false, issue, null));
    if (await db.FiscalPeriods.AnyAsync(x => x.Name == request.Name.Trim(), ct)) return Results.Conflict(new ApiResponse<object>(false, "Nama periode sudah digunakan.", null));
    var x = NewPeriod(request, parentId);
    db.FiscalPeriods.Add(x);
    audit.Add(CurrentUserId(context), "FiscalPeriodCreated", "FiscalPeriod", x.Id.ToString(), "Periode fiskal dibuat.", context);
    try
    {
        await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException)
    {
        return Results.Conflict(new ApiResponse<object>(false, "Nama atau rentang periode sudah digunakan.", null));
    }
    return Results.Created($"/api/v1/fiscal-periods/{x.Id}", new ApiResponse<object>(true, "Periode dibuat.", PeriodDto(x)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
periodEndpoints.MapPut("/{id:guid}", async (Guid id, FiscalPeriodRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var x = await db.FiscalPeriods.SingleOrDefaultAsync(x => x.Id == id, ct);
    if (x is null) return Results.NotFound(new ApiResponse<object>(false, "Periode tidak ditemukan.", null));
    var (issue, parentId) = await ValidatePeriod(request, id, db, ct);
    if (issue is not null) return Results.BadRequest(new ApiResponse<object>(false, issue, null));
    if (await db.FiscalPeriods.AnyAsync(y => y.Id != id && y.Name == request.Name.Trim(), ct)) return Results.Conflict(new ApiResponse<object>(false, "Nama periode sudah digunakan.", null));
    if (x.Status == Finora.Domain.Entities.FiscalPeriodStatus.Closed && (request.StartDate != x.StartDate || request.EndDate != x.EndDate || request.PeriodType != x.PeriodType)) return Results.Conflict(new ApiResponse<object>(false, "Tanggal dan tipe periode tertutup tidak dapat diubah.", null));
    ApplyPeriod(x, request, parentId);
    audit.Add(CurrentUserId(context), "FiscalPeriodUpdated", "FiscalPeriod", id.ToString(), "Periode fiskal diperbarui.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Periode diperbarui.", PeriodDto(x)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
periodEndpoints.MapPatch("/{id:guid}/status", async (Guid id, FiscalPeriodStatusRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    if (!Enum.IsDefined(request.Status)) return Results.BadRequest(new ApiResponse<object>(false, "Status periode tidak valid.", null));
    var x = await db.FiscalPeriods.SingleOrDefaultAsync(x => x.Id == id, ct);
    if (x is null) return Results.NotFound(new ApiResponse<object>(false, "Periode tidak ditemukan.", null));
    if (x.Status == request.Status) return Results.Ok(new ApiResponse<object>(true, "Status periode tidak berubah.", PeriodDto(x)));
    x.Status = request.Status;
    var action = request.Status == Finora.Domain.Entities.FiscalPeriodStatus.Closed ? "FiscalPeriodClosed" : "FiscalPeriodOpened";
    audit.Add(CurrentUserId(context), action, "FiscalPeriod", id.ToString(), "Status periode diubah.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Status periode diperbarui.", PeriodDto(x)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
periodEndpoints.MapPost("/generate", async (GeneratePeriodsRequest request, FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct) =>
{
    var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(ct);
    if (company is null) return Results.Conflict(new ApiResponse<object>(false, "Buat profil perusahaan sebelum membuat periode.", null));
    if (request.CalendarStartYear is < 1900 or > 9998) return Results.BadRequest(new ApiResponse<object>(false, "Tahun fiskal tidak valid.", null));
    var dates = Finora.Domain.AccountingRules.GetFiscalYearDates(request.CalendarStartYear, company.FiscalYearStartMonth);
    var monthly = Finora.Domain.FiscalPeriodRules.GetMonthlyPeriods(dates.Start).ToArray();
    var annualName = $"Tahun Buku {request.CalendarStartYear}";
    var overlappingAnnuals = await db.FiscalPeriods.AsNoTracking()
        .Where(x => x.PeriodType == Finora.Domain.Entities.FiscalPeriodType.Annual && x.StartDate <= dates.End && dates.Start <= x.EndDate)
        .ToListAsync(ct);
    var annual = overlappingAnnuals.FirstOrDefault(x => x.Name == annualName && x.StartDate == dates.Start && x.EndDate == dates.End);
    if (annual is null && overlappingAnnuals.Count > 0)
        return Results.Conflict(new ApiResponse<object>(false, "Rentang tahun fiskal tumpang tindih dengan periode tahunan yang sudah ada.", null));
    var generated = new List<Finora.Domain.Entities.FiscalPeriod>();
    if (annual is null)
    {
        annual = new Finora.Domain.Entities.FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = annualName, StartDate = dates.Start, EndDate = dates.End,
            PeriodType = Finora.Domain.Entities.FiscalPeriodType.Annual, Status = Finora.Domain.Entities.FiscalPeriodStatus.Open
        };
        db.FiscalPeriods.Add(annual);
        generated.Add(annual);
    }
    var existingMonths = await db.FiscalPeriods.AsNoTracking()
        .Where(x => x.PeriodType == Finora.Domain.Entities.FiscalPeriodType.Monthly).ToListAsync(ct);
    for (var i = 0; i < 12; i++)
    {
        var (name, start, end) = monthly[i];
        var conflict = existingMonths.FirstOrDefault(x => Finora.Domain.AccountingRules.IsOverlap(x.StartDate, x.EndDate, start, end));
        if (conflict is not null)
        {
            if (conflict.Name == name && conflict.StartDate == start && conflict.EndDate == end) continue;
            return Results.Conflict(new ApiResponse<object>(false, "Periode bulanan tumpang tindih atau bernama sama dengan periode yang sudah ada.", null));
        }
        if (existingMonths.Any(x => x.Name == name))
            return Results.Conflict(new ApiResponse<object>(false, $"Nama periode {name} sudah digunakan periode lain.", null));
        var monthPeriod = new Finora.Domain.Entities.FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = name, StartDate = start, EndDate = end,
            PeriodType = Finora.Domain.Entities.FiscalPeriodType.Monthly,
            Status = Finora.Domain.Entities.FiscalPeriodStatus.Open, ParentPeriodId = annual.Id
        };
        db.FiscalPeriods.Add(monthPeriod);
        generated.Add(monthPeriod);
    }
    audit.Add(CurrentUserId(context), "FiscalPeriodGenerated", "FiscalPeriod", annual.Id.ToString(), "Periode fiskal bulanan dibuat secara idempoten.", context);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new ApiResponse<object>(true, "Periode fiskal digenerate.", new { added = generated.Count, fiscalYear = annualName }));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

static string? ValidateCompany(CompanyRequest request)
{
    if (string.IsNullOrWhiteSpace(request.CompanyName) || request.CompanyName.Trim().Length > 200) return "Nama perusahaan wajib diisi (maksimal 200 karakter).";
    if ((request.CurrencyCode ?? "IDR") != "IDR") return "Mata uang saat ini harus IDR.";
    if ((request.TimeZone ?? "Asia/Jakarta") != "Asia/Jakarta") return "Zona waktu saat ini harus Asia/Jakarta.";
    if (request.FiscalYearStartMonth is < 1 or > 12) return "Bulan awal tahun fiskal harus antara 1 dan 12.";
    if (request.Email is { Length: > 254 } || request.Website is { Length: > 255 }) return "Email atau website terlalu panjang.";
    return null;
}

static string AccountTypeLabel(Finora.Domain.Entities.AccountType type) => type switch
{
    Finora.Domain.Entities.AccountType.Asset => "Aset", Finora.Domain.Entities.AccountType.Liability => "Liabilitas",
    Finora.Domain.Entities.AccountType.Equity => "Ekuitas", Finora.Domain.Entities.AccountType.Revenue => "Pendapatan",
    Finora.Domain.Entities.AccountType.Expense => "Beban", _ => type.ToString()
};

static object AccountDto(Finora.Domain.Entities.Account x, string? parentName) => new
{
    x.Id, x.AccountCode, x.AccountName, x.Description, AccountType = x.AccountType.ToString(), NormalBalance = x.NormalBalance.ToString(),
    x.ParentAccountId, ParentAccountName = parentName, x.IsHeader, x.IsSystemAccount, x.IsActive, x.DisplayOrder, x.CreatedAt, x.UpdatedAt
};

static void ApplyAccount(Finora.Domain.Entities.Account x, AccountRequest request)
{
    x.AccountCode = request.AccountCode.Trim(); x.AccountName = request.AccountName.Trim(); x.Description = request.Description?.Trim();
    x.AccountType = request.AccountType; x.NormalBalance = request.NormalBalance; x.ParentAccountId = request.ParentAccountId;
    x.IsHeader = request.IsHeader; x.DisplayOrder = request.DisplayOrder;
}

static async Task<string?> ValidateAccount(AccountRequest request, Guid? id, FinoraDbContext db, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(request.AccountCode) || request.AccountCode.Trim().Length > 32) return "Kode akun wajib diisi (maksimal 32 karakter).";
    if (string.IsNullOrWhiteSpace(request.AccountName) || request.AccountName.Trim().Length > 200) return "Nama akun wajib diisi (maksimal 200 karakter).";
    if (!Enum.IsDefined(request.AccountType) || !Enum.IsDefined(request.NormalBalance) || !Finora.Domain.AccountingRules.IsValidNormalBalance(request.AccountType, request.NormalBalance)) return "Jenis dan saldo normal akun tidak konsisten.";
    if (request.ParentAccountId is not Guid parentId) return null;
    if (id == parentId) return "Akun tidak dapat menjadi induk bagi dirinya sendiri.";
    var parent = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == parentId, ct);
    if (parent is null || !parent.IsActive) return "Akun induk tidak ditemukan atau nonaktif.";
    if (!parent.IsHeader) return "Akun induk harus berupa akun kelompok/header.";
    if (!Finora.Domain.AccountingRules.IsValidHierarchy(parent.AccountType, request.AccountType)) return "Jenis akun induk dan anak harus sama.";
    var seen = new HashSet<Guid>(); var cursor = parent;
    while (cursor.ParentAccountId is Guid ancestorId)
    {
        if (!seen.Add(cursor.Id) || (id is Guid editingId && ancestorId == editingId)) return "Hierarki akun tidak boleh membentuk siklus.";
        var ancestor = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ancestorId, ct);
        if (ancestor is null) break;
        cursor = ancestor;
    }
    return null;
}

static object PeriodDto(Finora.Domain.Entities.FiscalPeriod x) => new
{
    x.Id, x.Name, x.StartDate, x.EndDate, PeriodType = x.PeriodType.ToString(), Status = x.Status.ToString(), x.IsCurrent, x.ParentPeriodId, x.CreatedAt, x.UpdatedAt
};

static Finora.Domain.Entities.FiscalPeriod NewPeriod(FiscalPeriodRequest request, Guid? parentId)
{
    var x = new Finora.Domain.Entities.FiscalPeriod { Id = Guid.NewGuid() }; ApplyPeriod(x, request, parentId); return x;
}

static void ApplyPeriod(Finora.Domain.Entities.FiscalPeriod x, FiscalPeriodRequest request, Guid? parentId)
{
    x.Name = request.Name.Trim(); x.StartDate = request.StartDate; x.EndDate = request.EndDate; x.PeriodType = request.PeriodType;
    x.IsCurrent = request.IsCurrent; x.ParentPeriodId = parentId;
}

static Guid? CurrentUserId(HttpContext context) =>
    Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

static async Task<(string? Error, Guid? ParentId)> ValidatePeriod(FiscalPeriodRequest request, Guid? id, FinoraDbContext db, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
        return ("Nama periode wajib diisi (maksimal 120 karakter).", null);
    if (!Enum.IsDefined(request.PeriodType) || !Finora.Domain.AccountingRules.IsValidDateRange(request.StartDate, request.EndDate))
        return ("Tipe atau rentang tanggal periode tidak valid.", null);
    if (request.IsCurrent && request.PeriodType != Finora.Domain.Entities.FiscalPeriodType.Monthly)
        return ("Hanya periode bulanan operasional yang dapat ditandai sebagai periode berjalan.", null);
    if (request.IsCurrent && await db.FiscalPeriods.AsNoTracking().AnyAsync(x => x.IsCurrent && (id == null || x.Id != id.Value), ct))
        return ("Sudah ada periode berjalan lainnya.", null);
    Guid? parentId = null;
    if (request.PeriodType == Finora.Domain.Entities.FiscalPeriodType.Monthly)
    {
        var annual = await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.PeriodType == Finora.Domain.Entities.FiscalPeriodType.Annual
                && x.StartDate <= request.StartDate && request.EndDate <= x.EndDate)
            .OrderByDescending(x => x.StartDate)
            .FirstOrDefaultAsync(ct);
        if (annual is null)
            return ("Belum ada periode tahunan yang mencakup rentang periode ini. Buat atau generate periode tahunan terlebih dahulu.", null);
        parentId = annual.Id;
    }
    var overlaps = await db.FiscalPeriods.AsNoTracking()
        .Where(x => (id == null || x.Id != id.Value)
            && x.PeriodType == request.PeriodType
            && x.StartDate <= request.EndDate && request.StartDate <= x.EndDate)
        .AnyAsync(ct);
    if (overlaps) return ("Rentang periode tumpang tindih dengan periode sejenis.", null);
    return (null, parentId);
}

app.MapPost("/api/v1/auth/login", async (LoginRequest request, SignInManager<AppUser> signIn,
    UserManager<AppUser> users, AuditWriter audit, HttpContext context) =>
{
    if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        return Results.BadRequest(new ApiResponse<object>(false, "Email dan kata sandi wajib diisi.", null));
    var email = request.Email.Trim();
    var user = await users.FindByEmailAsync(email);
    if (user is null)
    {
        await audit.WriteAsync(null, "LoginFailed", "User", null, "Percobaan login gagal.", context);
        return Results.Json(new ApiResponse<object>(false, "Email atau kata sandi tidak valid.", null), statusCode: 401);
    }
    if (!user.IsActive)
    {
        await audit.WriteAsync(user.Id, "LoginFailed", "User", user.Id.ToString(), "Percobaan login untuk akun nonaktif.", context);
        return Results.Json(new ApiResponse<object>(false, "Email atau kata sandi tidak valid.", null), statusCode: 401);
    }
    var result = await signIn.CheckPasswordSignInAsync(user, request.Password, true);
    if (result.Succeeded)
        await signIn.SignInAsync(user, isPersistent: false);
    if (!result.Succeeded)
    {
        await audit.WriteAsync(user.Id, "LoginFailed", "User", user.Id.ToString(), "Percobaan login gagal.", context);
        return Results.Json(new ApiResponse<object>(false, "Email atau kata sandi tidak valid.", null), statusCode: 401);
    }
    user.LastLoginAt = DateTimeOffset.UtcNow;
    var updated = await users.UpdateAsync(user);
    if (!updated.Succeeded)
    {
        await signIn.SignOutAsync();
        return Results.Json(new ApiResponse<object>(false, "Login tidak dapat diselesaikan.", null), statusCode: 500);
    }
    await audit.WriteAsync(user.Id, "LoginSucceeded", "User", user.Id.ToString(), "Login berhasil.", context);
    return Results.Ok(new ApiResponse<object>(true, "Login berhasil.", await UserResponse.Create(user, users)));
}).AllowAnonymous().RequireRateLimiting("login").AddEndpointFilter<CsrfEndpointFilter>();

app.MapPost("/api/v1/auth/logout", async (SignInManager<AppUser> signIn, AuditWriter audit, HttpContext context) =>
{
    var id = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    await signIn.SignOutAsync();
    context.Response.Cookies.Delete("Finora.Csrf", new CookieOptions { Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
    await audit.WriteAsync(Guid.TryParse(id, out var parsed) ? parsed : null, "Logout", "User", id, "Logout.", context);
    return Results.Ok(new ApiResponse<object>(true, "Logout berhasil.", new { status = "signed-out" }));
}).RequireAuthorization().AddEndpointFilter<CsrfEndpointFilter>();
app.MapGet("/api/v1/auth/me", async (UserManager<AppUser> users, HttpContext context) =>
{
    var user = await users.GetUserAsync(context.User);
    return user is null ? Results.Unauthorized() : Results.Ok(new ApiResponse<object>(true, "Sesi aktif.", await UserResponse.Create(user, users)));
}).RequireAuthorization("Authenticated");

app.MapGet("/api/v1/users", async (FinoraDbContext db, string? search, bool? active, int page = 1, int pageSize = 20) =>
{
    page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
    var query = db.Users.AsNoTracking();
    if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.FullName.Contains(search) || x.Email!.Contains(search));
    if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
    var total = await query.CountAsync();
    var items = await query.OrderBy(x => x.Email).Skip((page - 1) * pageSize).Take(pageSize)
        .Select(x => new { x.Id, x.FullName, x.Email, x.IsActive, x.CreatedAt, x.LastLoginAt }).ToListAsync();
    return Results.Ok(new ApiResponse<object>(true, "Daftar pengguna.", new { items, total, page, pageSize }));
}).RequireAuthorization("Administrator");

app.MapGet("/api/v1/users/{id:guid}", async (Guid id, UserManager<AppUser> users) =>
{
    var user = await users.FindByIdAsync(id.ToString());
    return user is null ? Results.NotFound() : Results.Ok(new ApiResponse<object>(true, "Detail pengguna.", await UserResponse.Create(user, users)));
}).RequireAuthorization("Administrator");

app.MapPost("/api/v1/users", async (CreateUserRequest request, UserManager<AppUser> users,
    RoleManager<AppRole> roles, AuditWriter audit, HttpContext context) =>
{
    if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Email) ||
        string.IsNullOrWhiteSpace(request.Password) || request.Roles is null)
        return Results.BadRequest(new ApiResponse<object>(false, "Nama, email, kata sandi, dan roles wajib diisi.", null));
    var email = request.Email.Trim();
    var selectedRoles = request.Roles.Distinct(StringComparer.Ordinal).ToArray();
    foreach (var role in selectedRoles)
        if (!await roles.RoleExistsAsync(role)) return Results.BadRequest(new ApiResponse<object>(false, "Role tidak valid.", null));
    var user = new AppUser { UserName = email, Email = email, FullName = request.FullName.Trim(), IsActive = true };
    var result = await users.CreateAsync(user, request.Password);
    if (!result.Succeeded) return Results.BadRequest(new ApiResponse<object>(false, "Pengguna tidak dapat dibuat.", null, result.Errors.Select(x => new { x.Code, x.Description })));
    if (selectedRoles.Length > 0)
    {
        var roleResult = await users.AddToRolesAsync(user, selectedRoles);
        if (!roleResult.Succeeded)
        {
            await users.DeleteAsync(user);
            return Results.BadRequest(new ApiResponse<object>(false, "Role tidak dapat ditetapkan.", null));
        }
    }
    await audit.WriteAsync(user.Id, "UserCreated", "User", user.Id.ToString(), "Pengguna dibuat.", context);
    return Results.Created($"/api/v1/users/{user.Id}", new ApiResponse<object>(true, "Pengguna dibuat.", await UserResponse.Create(user, users)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

app.MapPut("/api/v1/users/{id:guid}", async (Guid id, UpdateUserRequest request,
    UserManager<AppUser> users, AuditWriter audit, HttpContext context) =>
{
    if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Email))
        return Results.BadRequest(new ApiResponse<object>(false, "Nama dan email wajib diisi.", null));
    var user = await users.FindByIdAsync(id.ToString()); if (user is null) return Results.NotFound();
    user.FullName = request.FullName.Trim(); user.Email = request.Email.Trim(); user.UserName = request.Email.Trim();
    var result = await users.SetEmailAsync(user, request.Email.Trim());
    if (result.Succeeded) result = await users.SetUserNameAsync(user, request.Email.Trim());
    if (result.Succeeded) { user.FullName = request.FullName.Trim(); result = await users.UpdateAsync(user); }
    if (!result.Succeeded) return Results.BadRequest(new ApiResponse<object>(false, "Perubahan tidak valid.", null));
    await audit.WriteAsync(user.Id, "UserUpdated", "User", id.ToString(), "Profil pengguna diperbarui.", context);
    return Results.Ok(new ApiResponse<object>(true, "Profil diperbarui.", await UserResponse.Create(user, users)));
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

app.MapPatch("/api/v1/users/{id:guid}/status", async (Guid id, StatusRequest request,
    UserManager<AppUser> users, LastAdministratorGuard lastAdministrator, AuditWriter audit, HttpContext context) =>
{
    var user = await users.FindByIdAsync(id.ToString()); if (user is null) return Results.NotFound();
    async Task<IResult> ChangeStatusAsync()
    {
        user.IsActive = request.IsActive;
        var update = await users.UpdateAsync(user);
        if (!update.Succeeded) return Results.BadRequest(new ApiResponse<object>(false, "Status tidak dapat diperbarui.", null));
        await audit.WriteAsync(user.Id, "UserStatusChanged", "User", id.ToString(), "Status pengguna diubah.", context);
        return Results.Ok(new ApiResponse<object>(true, "Status diperbarui.", new { user.Id, user.IsActive }));
    }
    if (!request.IsActive)
    {
        var guarded = await lastAdministrator.ExecuteIfNotLastAsync(user.Id, ChangeStatusAsync, context.RequestAborted);
        return guarded ?? Results.Conflict(new ApiResponse<object>(false, "Administrator terakhir tidak dapat dinonaktifkan.", null));
    }
    return await ChangeStatusAsync();
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

app.MapPut("/api/v1/users/{id:guid}/roles", async (Guid id, RolesRequest request,
    UserManager<AppUser> users, RoleManager<AppRole> roles, LastAdministratorGuard lastAdministrator, AuditWriter audit, HttpContext context) =>
{
    if (request.Roles is null) return Results.BadRequest(new ApiResponse<object>(false, "Daftar role wajib diisi.", null));
    var user = await users.FindByIdAsync(id.ToString()); if (user is null) return Results.NotFound();
    var selected = request.Roles.Distinct(StringComparer.Ordinal).ToArray();
    foreach (var role in selected)
        if (!await roles.RoleExistsAsync(role)) return Results.BadRequest(new ApiResponse<object>(false, "Role tidak valid.", null));
    var current = await users.GetRolesAsync(user);
    async Task<IResult> ChangeRolesAsync()
    {
        var removed = await users.RemoveFromRolesAsync(user, current);
        if (!removed.Succeeded) return Results.BadRequest(new ApiResponse<object>(false, "Role tidak dapat diperbarui.", null));
        var added = await users.AddToRolesAsync(user, selected);
        if (!added.Succeeded)
        {
            await users.AddToRolesAsync(user, current);
            return Results.BadRequest(new ApiResponse<object>(false, "Role tidak dapat diperbarui.", null));
        }
        await audit.WriteAsync(user.Id, "UserRolesChanged", "User", id.ToString(), "Role pengguna diubah.", context);
        return Results.Ok(new ApiResponse<object>(true, "Role diperbarui.", new { user.Id, roles = selected }));
    }
    if (current.Contains("Administrator") && !selected.Contains("Administrator") && user.IsActive)
    {
        var guarded = await lastAdministrator.ExecuteIfNotLastAsync(user.Id, ChangeRolesAsync, context.RequestAborted);
        return guarded ?? Results.Conflict(new ApiResponse<object>(false, "Administrator terakhir tidak dapat diubah role-nya.", null));
    }
    return await ChangeRolesAsync();
}).RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

app.MapGet("/api/v1/audit-logs", async (FinoraDbContext db, Guid? userId, string? action,
    DateTimeOffset? from, DateTimeOffset? to, int page = 1, int pageSize = 50) =>
{
    page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
    var query = db.AuditLogs.AsNoTracking().AsQueryable();
    if (userId.HasValue) query = query.Where(x => x.UserId == userId);
    if (!string.IsNullOrWhiteSpace(action)) query = query.Where(x => x.Action == action);
    if (from.HasValue) query = query.Where(x => x.CreatedAt >= from);
    if (to.HasValue) query = query.Where(x => x.CreatedAt <= to);
    var total = await query.CountAsync();
    var items = await query.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
    return Results.Ok(new ApiResponse<object>(true, "Audit log.", new { items, total, page, pageSize }));
}).RequireAuthorization("Administrator");

app.MapGet("/api/v1/audit-logs/{id:guid}", async (Guid id, FinoraDbContext db) =>
{
    var item = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    return item is null ? Results.NotFound() : Results.Ok(new ApiResponse<object>(true, "Detail audit log.", item));
}).RequireAuthorization("Administrator");

app.MapJournalEndpoints();
app.MapGeneralLedgerEndpoints();
app.MapTrialBalanceEndpoints();
app.MapFinancialStatementEndpoints();
app.MapCashEndpoints();
app.MapBankEndpoints();
app.MapBankReconciliationEndpoints();
app.MapCustomerEndpoints();
app.MapSupplierEndpoints();
app.MapReceivableEndpoints();
app.MapPayableEndpoints();
app.MapPaymentAllocationEndpoints();
app.MapArApReportEndpoints();
app.MapSalesInvoiceEndpoints();
app.MapPurchaseInvoiceEndpoints();
app.MapInvoiceSummaryEndpoints();
app.MapFixedAssetCategoryEndpoints();
app.MapFixedAssetEndpoints();
app.MapDepreciationEndpoints();
app.MapFixedAssetDisposalEndpoints();
app.MapFixedAssetReportEndpoints();
app.MapPeriodEndEndpoints();
app.MapYearEndEndpoints();

app.Run();

public partial class Program;
