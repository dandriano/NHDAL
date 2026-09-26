using NHDAL.Interfaces;
using System;
using System.Collections.Generic;

namespace NHDAL.EAV.Entities
{
    /// <summary>Represents a persisted instance of an entity type within a project.</summary>
    public class EntityRecord : IEntity<Guid>
    {
        /// <summary>Gets the record identifier.</summary>
        public virtual Guid Id { get; init; } = Guid.Empty;

        /// <summary>Gets the optimistic-lock version maintained by NHibernate.</summary>
        public virtual DateTime Timestamp { get; protected set; }

        /// <summary>Gets or sets the identifier of the project containing this record.</summary>
        public virtual Guid ProjectId { get; set; }

        /// <summary>Gets or sets the entity type instantiated by this record.</summary>
        public virtual Entity EntityType { get; set; } = null!;

        /// <summary>Gets or sets attribute values stored in the <c>attribute_map</c> JSONB column.</summary>
        public virtual ISet<AttributeRecord> AttributeMap { get; set; } = new HashSet<AttributeRecord>();

        /// <summary>Gets or sets relation values stored in the <c>relation_map</c> JSONB column.</summary>
        public virtual ISet<EntityRecordRelation> RelationMap { get; set; } = new HashSet<EntityRecordRelation>();
    }

    /// <summary>Stores a value for an attribute catalog entry on an entity record.</summary>
    public class AttributeRecord
    {
        /// <summary>Gets the identifier of this stored attribute value.</summary>
        public virtual Guid Id { get; init; } = Guid.NewGuid();

        /// <summary>Gets or sets the identifier of the corresponding <see cref="Attribute"/> catalog entry.</summary>
        public virtual Guid AttributeId { get; set; } = Guid.Empty;

        /// <summary>Gets or sets the value stored for the attribute.</summary>
        public virtual string Value { get; set; } = string.Empty;
    }

    /// <summary>Stores a reference value from one entity record to another.</summary>
    public class EntityRecordRelation
    {
        /// <summary>Gets the identifier of this relation value.</summary>
        public virtual Guid Id { get; init; } = Guid.NewGuid();

        /// <summary>Gets or sets the identifier of the reference attribute.</summary>
        public virtual Guid AttributeId { get; set; }

        /// <summary>Gets or sets the identifier of the related entity record.</summary>
        public virtual Guid RelatedRecordId { get; set; }

        public EntityRecordRelation() { }

        /// <summary>Creates a relation value to a related record.</summary>
        /// <param name="attributeId">The identifier of the reference attribute.</param>
        /// <param name="relatedRecord">The related entity record.</param>
        public EntityRecordRelation(Guid attributeId, EntityRecord relatedRecord)
        {
            ArgumentNullException.ThrowIfNull(relatedRecord);
            AttributeId = attributeId;
            RelatedRecordId = relatedRecord.Id;
        }

        /// <summary>Creates a relation value to a related record identifier.</summary>
        public EntityRecordRelation(Guid attributeId, Guid relatedRecordId)
        {
            AttributeId = attributeId;
            RelatedRecordId = relatedRecordId;
        }
    }
}
