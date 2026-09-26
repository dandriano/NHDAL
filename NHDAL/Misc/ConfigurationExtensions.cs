using NHibernate.Cfg;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Mapping.ByCode;
using System;
using System.Collections.Generic;
using System.Linq;
using NHDAL.Interfaces;
using System.Text;

namespace NHDAL.Misc;

public static class ConfigurationExtensions
{
    public static Configuration ToConfiguration(this UnitOfWorkFactoryOptions options)
    {
        var sb = new StringBuilder();

        sb.Append($"Host={options.Host};");
        sb.Append($"Port={options.Port};");
        sb.Append($"Database={options.Database};");
        sb.Append($"Username={options.Username};");
        sb.Append($"Password={options.Secret};");
        sb.Append("SslMode=Disable");

        if (!string.IsNullOrWhiteSpace(options.ApplicationName))
            sb.Append($";ApplicationName={options.ApplicationName}");

        var cfg = new Configuration();
        var applicationAssembly = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(assembly => assembly.GetName().Name == options.AssemblyName)
            ?? throw new InvalidOperationException($"The configured mapping assembly '{options.AssemblyName}' is not loaded.");
        var assemblies = new[] { typeof(ConfigurationExtensions).Assembly, applicationAssembly }
            .Distinct()
            .ToArray();

        var mappings = assemblies
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type.Namespace?.EndsWith("Maps", StringComparison.Ordinal) == true)
            .ToArray();
        var entities = assemblies
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(IsPersistedEntity)
            .ToArray();

        cfg.AddMappings(mappings, entities);
        cfg.SetupDataBaseIntegration<PostgreSqlUuidV7Dialect, NpgsqlDriver>(sb.ToString());

        return cfg;
    }

    private static bool IsPersistedEntity(Type type)
        => type.IsClass
            && !type.IsAbstract
            && type.GetInterfaces().Any(contract => contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IEntity<>));
    public static Configuration SetupDataBaseIntegration<TDialect, TDriver>(this Configuration config, string connectionString)
        where TDialect : Dialect
        where TDriver : IDriver
    {
        config.DataBaseIntegration(db =>
        {
            db.ConnectionString = connectionString;
            db.Dialect<TDialect>();
            db.Driver<TDriver>();
        });

        return config;
    }
    public static Configuration AddMappings(this Configuration config, IEnumerable<Type> maps, IEnumerable<Type> entities)
    {
        var mapper = new ConventionModelMapper();

        mapper.AddMappings(maps);
        config.AddMapping(mapper.CompileMappingFor(entities));

        return config;
    }
}
