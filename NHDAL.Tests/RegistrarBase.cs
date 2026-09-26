using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Threading.Tasks;


namespace NHDAL.Tests
{
    /// <summary>
    /// Base class for registrars.
    /// </summary>
    public class RegistrarBase
    {
        protected ServiceProvider _serviceProvider = null!;

        public virtual async Task OneTimeSetup()
        {
            var services = new ServiceCollection();
            var config = new ConfigurationBuilder()
                            .SetBasePath(System.IO.Directory.GetCurrentDirectory())
                            .AddJsonFile("db.json", optional: false, reloadOnChange: true)
                            .Build();

            services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

            services.Configure<UnitOfWorkFactoryOptions>(config.GetSection(nameof(UnitOfWorkFactoryOptions)));
            // transient between tests, testing dispose
            services.AddTransient<UnitOfWorkFactory>();

            _serviceProvider = services.BuildServiceProvider();
        }
        public virtual async Task OneTimeTearDown()
        {
            _serviceProvider.Dispose();
        }
    }
}
