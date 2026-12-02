using HamzetWasl.Application.Interfaces;
using HamzetWasl.Infrastructure.Configuration;
using HamzetWasl.Infrastructure.Identity;
using HamzetWasl.Infrastructure.Persistence;
using HamzetWasl.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HamzetWasl.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
                               ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");

        services.AddDbContext<HamzetWaslDbContext>(options =>
            options.UseSqlServer(connectionString));

        services.AddIdentityCore<AppUser>(options =>
            {
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<HamzetWaslDbContext>()
            .AddDefaultTokenProviders();

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.SigningKey) && o.SigningKey.Length >= 32,
                "Jwt:SigningKey must be at least 32 characters.")
            .ValidateOnStart();

        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName));
        services.AddOptions<OtpOptions>().Bind(configuration.GetSection(OtpOptions.SectionName));
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SectionName));
        services.AddOptions<SeedOptions>().Bind(configuration.GetSection(SeedOptions.SectionName));
        services.AddOptions<GoogleOptions>().Bind(configuration.GetSection(GoogleOptions.SectionName));

        var redis = configuration["Redis:Configuration"];
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redis;
                options.InstanceName = "HamzetWasl:";
            });
            // Own multiplexer for the pending-registration lock; the cache keeps its
            // internal connection.
            services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
                StackExchange.Redis.ConnectionMultiplexer.Connect(redis));
            services.AddSingleton<IPendingRegistrationStore, RedisPendingRegistrationStore>();
        }
        else
        {
            services.AddDistributedMemoryCache();
            services.AddSingleton<IPendingRegistrationStore, MemoryPendingRegistrationStore>();
        }

        services.AddMemoryCache();
        services.AddSingleton<IClock, Clock>();
        services.AddSingleton<SchemaBootstrapper>();
        services.AddSingleton<ITokenService, TokenService>();
        services.AddScoped<OtpService>();
        services.AddScoped<StorageKeyProtector>();
        services.AddOptions<CloudinaryOptions>().Bind(configuration.GetSection(CloudinaryOptions.SectionName));
        // Cloudinary is used only when its three settings exist; otherwise files stay on local disk as before.
        if (!string.IsNullOrWhiteSpace(configuration["Cloudinary:CloudName"])
            && !string.IsNullOrWhiteSpace(configuration["Cloudinary:ApiKey"])
            && !string.IsNullOrWhiteSpace(configuration["Cloudinary:ApiSecret"]))
        {
            services.AddSingleton<IFileStorage, CloudinaryFileStorage>();
        }
        else
        {
            services.AddSingleton<IFileStorage, LocalFileStorage>();
        }
        services.AddScoped<IEmailSender, LoggingEmailSender>();
        services.AddSingleton<EmailQueue>();
        services.AddSingleton<IEmailQueue>(sp => sp.GetRequiredService<EmailQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<EmailQueue>());
        services.AddScoped<ISmsSender, LoggingSmsSender>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IGoogleTokenValidator, GoogleTokenValidator>();

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IProfileService, ProfileService>();
        services.AddScoped<IAccessibilityService, AccessibilityService>();
        services.AddScoped<IEmploymentPreferenceService, EmploymentPreferenceService>();
        services.AddScoped<IAccountErasureService, AccountErasureService>();
        services.AddScoped<IDeletionRequestService, DeletionRequestService>();
        services.AddScoped<IGeoCatalog, GeoCatalogService>();
        services.AddScoped<IMetaService, MetaService>();
        services.AddScoped<IVolunteerService, VolunteerService>();
        services.AddScoped<IOrganizationService, OrganizationService>();
        services.AddScoped<IAdminService, AdminService>();
        services.AddScoped<IHelpService, HelpService>();
        services.AddScoped<IJobService, JobService>();
        services.AddScoped<ISocialService, SocialService>();
        services.AddScoped<IChatService, ChatService>();
        services.AddScoped<IShopService, ShopService>();
        services.AddScoped<IDirectoryService, DirectoryService>();
        services.AddScoped<IPlaceService, PlaceService>();
        services.AddScoped<ISosService, SosService>();
        services.AddScoped<IStatsService, StatsService>();
        services.AddScoped<IQuickPhraseService, QuickPhraseService>();
        services.AddScoped<DatabaseSeeder>();

        services.AddHostedService<EvidenceRetentionCleanupService>();

        return services;
    }
}
