using BookHaven.Data;
using BookHaven.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using BookHaven.Services;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography.X509Certificates;
var builder = WebApplication.CreateBuilder(args);

// Database connection
// Database connection
// Database connection
string? connectionString;

if (builder.Environment.IsDevelopment())
{
    connectionString =
        builder.Configuration.GetConnectionString("DefaultConnection");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Development database connection is missing.");
    }

    var databaseSettings =
        new Npgsql.NpgsqlConnectionStringBuilder(connectionString);

    if (databaseSettings.Host != "127.0.0.1" ||
        databaseSettings.Port != 5434 ||
        databaseSettings.Database != "cdn_development")
    {
        throw new InvalidOperationException(
            "Development must use the local CDN database.");
    }
}
else
{
    connectionString =
        Environment.GetEnvironmentVariable("DATABASE_CONNECTION");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
        connectionString =
            Environment.GetEnvironmentVariable("DATABASE_PUBLIC_URL");
    }

    if (string.IsNullOrWhiteSpace(connectionString))
    {
        connectionString =
            builder.Configuration.GetConnectionString("DefaultConnection");
    }
}

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Database connection string is missing.");
}

Console.WriteLine("Database connection configured: True");

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));
 // Persistent and encrypted authentication keys
var certificateBase64 =
    builder.Configuration["DataProtection:CertificateBase64"];

var certificatePassword =
    builder.Configuration["DataProtection:CertificatePassword"];

if (string.IsNullOrWhiteSpace(certificateBase64) ||
    string.IsNullOrWhiteSpace(certificatePassword))
{
    throw new InvalidOperationException(
        "Data Protection certificate configuration is missing.");
}

var certificate = X509CertificateLoader.LoadPkcs12(
    Convert.FromBase64String(certificateBase64),
    certificatePassword,
    X509KeyStorageFlags.EphemeralKeySet);

builder.Services.AddDataProtection()
    .SetApplicationName("CDN-Bookstore")
    .PersistKeysToDbContext<ApplicationDbContext>()
    .ProtectKeysWithCertificate(certificate);
// Identity and user accounts
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequiredLength = 8;
    options.Password.RequireDigit = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;

    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();
builder.Services.Configure<DataProtectionTokenProviderOptions>(
    options =>
    {
        options.TokenLifespan = TimeSpan.FromHours(1);
    });

// Authentication pages (we will build these later)
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
});
builder.Services.AddHttpClient<PaystackService>();
builder.Services.AddHttpClient<EmailService>();
builder.Services.AddScoped<SupportEmailService>();
builder.Services.AddScoped<OtpService>();
builder.Services.AddSingleton<PasswordResetEmailService>();
builder.Services.AddSingleton<StorageService>();

builder.Services.AddHostedService<PasswordResetEmailService>(
    services => services.GetRequiredService<PasswordResetEmailService>());

builder.Services.AddControllersWithViews();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;

    options.AddPolicy("AccountActions", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
            options.AddPolicy("SupportActions", context =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(
            System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
}
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;

    var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
    var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

    string[] roles = { "Admin", "Customer" };

    foreach (var role in roles)
    {
        if (!await roleManager.RoleExistsAsync(role))
        {
            await roleManager.CreateAsync(new IdentityRole(role));
        }
    }

    var email = app.Configuration["AdminSetup:Email"]?.Trim();
    var password = app.Configuration["AdminSetup:Password"];

    if (!string.IsNullOrWhiteSpace(email) &&
        !string.IsNullOrWhiteSpace(password))
    {
        var admin = await userManager.FindByEmailAsync(email);

        if (admin == null)
        {
            admin = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FullName = "BookHaven Administrator",
                EmailConfirmed = true
            };

            var result = await userManager.CreateAsync(admin, password);

            if (!result.Succeeded)
            {
                throw new Exception(string.Join("; ",
                    result.Errors.Select(e => e.Description)));
            }
        }

        if (!await userManager.IsInRoleAsync(admin, "Admin"))
        {
            await userManager.AddToRoleAsync(admin, "Admin");
        }
    }
}


// Configure HTTP pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// app.UseHttpsRedirection();

app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();

app.UseRateLimiter();

app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();