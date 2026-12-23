using System;
using System.Collections.Generic;
using GraphQL.Introspection;
using GraphQL.Types;
using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.CustomerActivity.Xapi;

/// <summary>Gives the module's own schema, and not the main one, a query root: the module has none, and without it a schema cannot be introspected.</summary>
public class CustomerActivitySchemaFactory(IEnumerable<ISchemaBuilder> schemaBuilders, IServiceProvider services, ISchemaFilter schemaFilter)
    : ScopedSchemaFactory<XapiAssemblyMarker>(schemaBuilders, services, schemaFilter)
{
    protected override Schema CreateSchema(IServiceProvider services, ISchemaFilter schemaFilter)
    {
        var schema = base.CreateSchema(services, schemaFilter);

        schema.Query.AddField(new FieldType
        {
            Name = "_empty",
            Type = typeof(StringGraphType),
            Description = "Always null: the module has no query, and a schema needs a query root to be introspected.",
        });

        return schema;
    }
}
