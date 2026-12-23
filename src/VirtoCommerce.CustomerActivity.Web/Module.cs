using System;
using System.Linq;
using GraphQL.MicrosoftDI;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.BackgroundJobs;
using VirtoCommerce.CustomerActivity.Data.Handlers;
using VirtoCommerce.CustomerActivity.Data.MySql;
using VirtoCommerce.CustomerActivity.Data.PostgreSql;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Data.SqlServer;
using VirtoCommerce.CustomerActivity.Xapi;
using VirtoCommerce.OrdersModule.Core.Events;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Security.Events;
using VirtoCommerce.Platform.Core.Security.SignInLog;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Platform.Data.MySql.Extensions;
using VirtoCommerce.Platform.Data.PostgreSql.Extensions;
using VirtoCommerce.Platform.Data.SqlServer.Extensions;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.CustomerActivity.Web;

public class Module : IModule, IHasConfiguration
{
    public ManifestModuleInfo ModuleInfo { get; set; }
    public IConfiguration Configuration { get; set; }

    public void Initialize(IServiceCollection serviceCollection)
    {
        serviceCollection.AddDbContext<CustomerActivityDbContext>(options =>
        {
            var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");
            var connectionString = Configuration.GetConnectionString(ModuleInfo.Id) ?? Configuration.GetConnectionString("VirtoCommerce");

            switch (databaseProvider)
            {
                case "MySql":
                    options.UseMySqlDatabase(connectionString, typeof(MySqlDataAssemblyMarker), Configuration);
                    break;
                case "PostgreSql":
                    options.UsePostgreSqlDatabase(connectionString, typeof(PostgreSqlDataAssemblyMarker), Configuration);
                    break;
                default:
                    options.UseSqlServerDatabase(connectionString, typeof(SqlServerDataAssemblyMarker), Configuration);
                    break;
            }

            // An insert that fails because another delivery won is no error; the service logs what could not be stored.
            options.ConfigureWarnings(x => x.Log((CoreEventId.SaveChangesFailed, LogLevel.Debug), (RelationalEventId.CommandError, LogLevel.Debug)));
        });

        serviceCollection.AddTransient<ICustomerActivityRepository, CustomerActivityRepository>();
        serviceCollection.AddSingleton<Func<ICustomerActivityRepository>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<ICustomerActivityRepository>());

        serviceCollection.AddSingleton<ICustomerActivityStoreSettingsResolver, CustomerActivityStoreSettingsResolver>();
        serviceCollection.AddSingleton<ICustomerActivityEventService, CustomerActivityEventService>();
        serviceCollection.AddSingleton<ICustomerActivityEventSearchService, CustomerActivityEventSearchService>();

        serviceCollection.AddSingleton<CustomerActivityEventQueue>();
        serviceCollection.AddSingleton<ICustomerActivityEventQueue>(provider => provider.GetRequiredService<CustomerActivityEventQueue>());
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<CustomerActivityEventQueue>());

        serviceCollection.AddSingleton<OrderEventMapper>();
        serviceCollection.AddSingleton<UserEventMapper>();

        serviceCollection.AddTransient<OrderChangedEventHandler>();
        serviceCollection.AddTransient<UserChangedEventHandler>();
        serviceCollection.AddTransient<UserSignInAttemptEventHandler>();

        // A failed run is not retried: the next one deletes the same rows and more.
        serviceCollection.AddRecurringJob<CustomerActivityEventRetentionJobHandler, CustomerActivityEventRetentionJobPayload>(schedule => schedule
            .WithId("CustomerActivity.Retention")
            .FromSettings(ModuleConstants.Settings.BackgroundJobs.EnableRetention, ModuleConstants.Settings.BackgroundJobs.CronRetention)
            .WithMaxRetryAttempts(0));

        _ = new GraphQLBuilder(serviceCollection, builder =>
        {
            builder.AddSchema(serviceCollection, typeof(XapiAssemblyMarker));
        });

        serviceCollection.AddSingleton<ScopedSchemaFactory<XapiAssemblyMarker>, CustomerActivitySchemaFactory>();
    }

    public void PostInitialize(IApplicationBuilder appBuilder)
    {
        var serviceProvider = appBuilder.ApplicationServices;

        var settingsRegistrar = serviceProvider.GetRequiredService<ISettingsRegistrar>();
        settingsRegistrar.RegisterSettings(ModuleConstants.Settings.AllSettings, ModuleInfo.Id);
        settingsRegistrar.RegisterSettingsForType(ModuleConstants.Settings.StoreLevelSettings, nameof(Store));

        WarnAboutInvalidEventNames(serviceProvider);

        appBuilder.UseScopedSchema<XapiAssemblyMarker>("customer-activity");

        using var serviceScope = serviceProvider.CreateScope();
        using var dbContext = serviceScope.ServiceProvider.GetRequiredService<CustomerActivityDbContext>();
        dbContext.Database.Migrate();

        // Last: after a failed migration nothing must write into a table that is not there.
        appBuilder.RegisterEventHandler<OrderChangedEvent, OrderChangedEventHandler>();
        appBuilder.RegisterEventHandler<UserChangedEvent, UserChangedEventHandler>();
        appBuilder.RegisterEventHandler<UserSignInAttemptEvent, UserSignInAttemptEventHandler>();
    }

    public void Uninstall()
    {
        // Nothing to do here
    }

    private static void WarnAboutInvalidEventNames(IServiceProvider serviceProvider)
    {
        var options = serviceProvider.GetRequiredService<IOptions<CustomerActivityOptions>>().Value;
        var logger = serviceProvider.GetRequiredService<ILogger<Module>>();

        foreach (var name in options.ServerOnlyEventNames.Where(x => !CustomerActivityEventNormalizer.IsValidName(x)))
        {
            logger.LogWarning("Customer activity: {Name} is declared server-only but is not a valid event name, so no event of that name is ever stored", name);
        }
    }
}
