using Microsoft.Extensions.Options;
using NHDAL.Interfaces;
using NHDAL.Misc;
using NHibernate;
using NHibernate.Tool.hbm2ddl;
using System;
using System.Diagnostics.CodeAnalysis;

namespace NHDAL
{
    /// <summary>
    /// Threread-safe factory for creating <see cref="IUnitOfWork"/> instances 
    /// backed by NHibernate sessions. 
    /// </summary>
    public class UnitOfWorkFactory : IUnitOfWorkFactory, IDisposable
    {
        private readonly IDisposable? _optionsToken;
        private UnitOfWorkFactoryOptions _options;
        private ISessionFactory _sessionFactory;

        public UnitOfWorkFactory(IOptionsMonitor<UnitOfWorkFactoryOptions> options)
        {
            _options = options.CurrentValue;
            _optionsToken = options.OnChange(ReBuildSessionFactory);
            _sessionFactory = _options.ToConfiguration().BuildSessionFactory();
        }

        private void ReBuildSessionFactory(UnitOfWorkFactoryOptions options)
        {
            if (_options.Equals(options))
                return;

            _sessionFactory = options.ToConfiguration().BuildSessionFactory();
            _options = options;
        }

        public IUnitOfWork OpenUnitOfWork()
            => new UnitOfWork(_sessionFactory.OpenSession());

        public bool TryOpenUnitOfWork([MaybeNullWhen(false)] out IUnitOfWork pc)
        {
            try
            {
                pc = OpenUnitOfWork();
                return true;
            }
            catch
            {
                pc = null;
                return false;
            }
        }
        public void BuildSchema()
        {
            new SchemaExport(_options.ToConfiguration()).Create(false, true);
        }

        public void Dispose()
        {
            _sessionFactory.Dispose();
            _optionsToken?.Dispose();
        }
    }
}
