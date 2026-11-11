using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Infrastructure.Configuration;
using SeNaSaVisits.Infrastructure.Authentication;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.Infrastructure.Extensions;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddSeNaSaInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SqlServerOptions>()
            .Bind(configuration.GetSection(SqlServerOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                "SqlServer:ConnectionString must be configured before Infrastructure is used.")
            .ValidateOnStart();
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(options =>
            {
                try { options.Validate(); return true; }
                catch (InvalidOperationException) { return false; }
            }, "Jwt configuration is missing or invalid.")
            .ValidateOnStart();

        services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();
        services.AddSingleton<ISqlTransactionScopeFactory, SqlServerTransactionScopeFactory>();
        services.AddSingleton<AmbientSqlTransactionAccessor>();
        services.AddSingleton<ISqlTransactionAccessor>(provider =>
            provider.GetRequiredService<AmbientSqlTransactionAccessor>());
        services.AddSingleton<IWritableSqlTransactionAccessor>(provider =>
            provider.GetRequiredService<AmbientSqlTransactionAccessor>());
        services.AddSingleton<IPasswordVerifier, Argon2PasswordVerifier>();
        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddScoped<ITransactionRunner, SqlServerTransactionRunner>();
        services.AddScoped<IAuditWriter, SqlAuditWriter>();
        services.AddScoped<IAuditReader, SqlAuditReader>();
        services.AddScoped<IPermissionDataSource, SqlAuthorizationRepository>();
        services.AddScoped<IBranchAssignmentReader, SqlAuthorizationRepository>();
        services.AddScoped<IUserBranchAssignmentRepository, SqlUserBranchAssignmentRepository>();
        services.AddScoped<IVisitorRepository, SqlVisitorRepository>();
        services.AddScoped<IVisitorTypeRepository, SqlVisitorTypeRepository>();
        services.AddScoped<ICatalogReader, SqlCatalogRepository>();
        services.AddScoped<IBranchRepository, SqlCatalogRepository>();
        services.AddScoped<IUserRepository, SqlUserRepository>();
        services.AddScoped<IAuthenticationUserReader, SqlUserRepository>();
        services.AddScoped<IRoleRepository, SqlRoleRepository>();
        services.AddScoped<IVisitRepository, SqlVisitRepository>();
        services.AddScoped<IVisitReferenceReader, SqlVisitRepository>();
        services.AddScoped<IDashboardReader, SqlDashboardRepository>();
        services.AddScoped<IVisitReportReader, SqlVisitReportRepository>();

        return services;
    }
}
