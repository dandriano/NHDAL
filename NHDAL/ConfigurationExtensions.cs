using NHibernate.Cfg;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Mapping.ByCode;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NHDAL
{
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
            var mappingAssembly = AppDomain.CurrentDomain
                                    .GetAssemblies()
                                    .First(a => a.GetName().Name == options.AssemblyName);

            var mappings = mappingAssembly.GetExportedTypes().Where(type => type.Namespace?.EndsWith("Maps") ?? false).ToArray();
            var entities = mappingAssembly.GetExportedTypes().Where(type => type.Namespace?.EndsWith("Entities") ?? false).ToArray();

            cfg.AddMappings(mappings, entities);
            cfg.SetupDataBaseIntegration<PostgreSQL83Dialect, NpgsqlDriver>(sb.ToString());
            cfg.IntegrateWithEnvers();

            return cfg;
        }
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
}
