using NHDAL.Interfaces;
using System;
using System.Collections.Generic;

namespace NHDAL.EAV.Entities
{
    /// <summary>Defines an entity type in the EAV catalog.</summary>
    public class Entity : IEntity<Guid>
    {
        /// <summary>Gets the entity type identifier.</summary>
        public virtual Guid Id { get; init; } = Guid.Empty;

        /// <summary>Gets the optimistic-lock version maintained by NHibernate.</summary>
        public virtual DateTime Timestamp { get; protected set; }

        /// <summary>Gets or sets a description of the entity type.</summary>
        public virtual string Description { get; set; } = string.Empty;

        /// <summary>Gets or sets the entity type name.</summary>
        public virtual string Name { get; set; } = string.Empty;

        /// <summary>Gets or sets the parent entity type whose metadata this type inherits.</summary>
        public virtual Entity? ParentEntity { get; set; }

        /// <summary>Gets or sets the records instantiated from this entity type.</summary>
        public virtual ISet<EntityRecord> EntityRecords { get; set; } = new HashSet<EntityRecord>();

        /// <summary>Gets or sets metadata associations declared by this entity type.</summary>
        public virtual ISet<EntityAttribute> EntityAttributes { get; set; } = new HashSet<EntityAttribute>();
    }
}
