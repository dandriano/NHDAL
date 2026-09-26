using NHDAL.EAV.Entities;
using NHDAL.Misc;
using NHDAL.Tests.Domains.Relative.Entities;
using NUnit.Framework;
using System.Linq;

namespace NHDAL.Tests
{
    [TestFixture]
    public sealed class ConfigurationMappingTests
    {
        [Test]
        public void Configuration_maps_library_and_application_entities_but_not_json_payload_dtos()
        {
            var configuration = new UnitOfWorkFactoryOptions
            {
                AssemblyName = typeof(ConfigurationMappingTests).Assembly.GetName().Name!
            }.ToConfiguration();
            var mappedTypes = configuration.ClassMappings.Select(mapping => mapping.MappedClass).ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(mappedTypes, Does.Contain(typeof(Entity)));
                Assert.That(mappedTypes, Does.Contain(typeof(EntityAttribute)));
                Assert.That(mappedTypes, Does.Contain(typeof(EntityRecord)));
                Assert.That(mappedTypes, Does.Contain(typeof(Post)));
                Assert.That(mappedTypes, Does.Not.Contain(typeof(AttributeRecord)));
                Assert.That(mappedTypes, Does.Not.Contain(typeof(EntityRecordRelation)));
            });
        }
    }
}
