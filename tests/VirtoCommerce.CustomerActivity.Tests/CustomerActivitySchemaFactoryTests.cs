using System.Linq;
using System.Threading.Tasks;
using GraphQL;
using GraphQL.Introspection;
using GraphQL.SystemTextJson;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Web;
using VirtoCommerce.CustomerActivity.Xapi;
using VirtoCommerce.Xapi.Core.Infrastructure;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class CustomerActivitySchemaFactoryTests
{
    // The Xapi module's startup setting: a graph type is named after its class.
    static CustomerActivitySchemaFactoryTests()
    {
#pragma warning disable CS0618 // Obsolete, and what the Xapi module sets
        GlobalSwitches.UseLegacyTypeNaming = true;
#pragma warning restore CS0618
    }

    // The storefront generates its types from this schema, so it must answer introspection.
    [Fact]
    public async Task ScopedSchema_AnswersIntrospection_ThoughTheModuleHasNoQuery()
    {
        const string query = """
            {
              __schema {
                queryType { fields { name } }
                mutationType { fields { name args { type { ofType { name inputFields { name } } } } } }
                types { name }
              }
            }
            """;
        var services = new ServiceCollection();
        new Module().Initialize(services);
        services.AddSingleton<ISchemaFilter>(new DefaultSchemaFilter()).AddSingleton(Mock.Of<IAuthorizationService>());
        await using var provider = services.BuildServiceProvider();
        var schema = provider.GetRequiredService<ScopedSchemaFactory<XapiAssemblyMarker>>();

        var response = await new DocumentExecuter().ExecuteAsync(x =>
        {
            x.Schema = schema;
            x.Query = query;
            x.RequestServices = provider;
        });

        var result = JObject.Parse(new GraphQLSerializer().Serialize(response));
        var mutation = Assert.Single(result.SelectTokens("data.__schema.mutationType.fields[*]"));

        Assert.Null(result["errors"]);
        Assert.Equal("_empty", (string)Assert.Single(result.SelectTokens("data.__schema.queryType.fields[*].name")));
        Assert.Equal("pushCustomerActivityEvents", (string)mutation["name"]);
        Assert.Equal("InputPushCustomerActivityEventsType", (string)mutation.SelectToken("args[0].type.ofType.name"));
        Assert.Contains("InputCustomerActivityEventType", result.SelectTokens("data.__schema.types[*].name").Select(x => (string)x));
    }
}
