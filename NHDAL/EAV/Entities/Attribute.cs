using NHDAL.Interfaces;
using System;

namespace NHDAL.EAV.Entities
{
    /// <summary>Defines a scalar value that can be stored on records of an entity type.</summary>
    public class Attribute : IEntity<Guid>
    {
        /// <summary>Gets the attribute definition identifier.</summary>
        public virtual Guid Id { get; init; } = Guid.Empty;

        /// <summary>Gets the optimistic-lock version maintained by NHibernate.</summary>
        public virtual DateTime Timestamp { get; protected set; }

        /// <summary>Gets or sets the attribute's name.</summary>
        public virtual string Name { get; set; } = string.Empty;

        /// <summary>Gets or sets the declared type of values stored for this attribute.</summary>
        public virtual string ValueType { get; set; } = string.Empty;

        /// <summary>Gets or sets a description of the attribute.</summary>
        public virtual string Description { get; set; } = string.Empty;

        /// <summary>Gets or sets the display name of the attribute.</summary>
        public virtual string DisplayName { get; set; } = string.Empty;

        /// <summary>Gets or sets the target entity type when this attribute stores references.</summary>
        public virtual Entity? TargetEntityType { get; set; }
    }
}
