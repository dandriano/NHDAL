using NHDAL.Json;
using NHibernate.Mapping.ByCode;
using NHibernate.Mapping.ByCode.Conformist;
using NHibernate.Type;
using System;
using System.Collections.Generic;

namespace NHDAL.EAV.Maps
{
    public class EntityAttributeMap : ClassMapping<Entities.EntityAttribute>
    {
        public EntityAttributeMap()
        {
            Table("\"entity_attributes\"");
            Schema("\"public\"");
            Lazy(true);
            OptimisticLock(OptimisticLockMode.Version);
            DynamicUpdate(true);

            Id(x => x.Id, map => { map.Column("\"id\""); map.Generator(new NativeGuidGeneratorDef()); map.UnsavedValue(Guid.Empty); });
            Version(x => x.Timestamp, map =>
            {
                map.Column("\"version\"");
                map.Generated(VersionGeneration.Never);
                map.Type(new DateTimeType());
                map.UnsavedValue(DateTime.MinValue);
            });
            ManyToOne(x => x.EntityType, map => { map.Column("\"entity_id\""); map.Cascade(Cascade.None); });
            ManyToOne(x => x.Attribute, map => { map.Column("\"attribute_id\""); map.Cascade(Cascade.None); });
            Property(x => x.IsAllowed, map => map.Column("\"is_allowed\""));
            Property(x => x.Cardinality, map => map.Column("\"cardinality\""));
            // Rules remain one JSONB document; list changes do not require a relational schema change.
            Property(x => x.ConditionalRules, map =>
            {
                map.Column(c =>
                {
                    c.Name("\"conditional_rules\"");
                    c.SqlType("jsonb");
                });
                map.Type<JsonbType<List<Entities.ConditionalRule>>>();
                map.NotNullable(true);
            });
        }
    }
}
