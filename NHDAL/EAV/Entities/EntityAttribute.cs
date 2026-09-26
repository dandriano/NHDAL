using NHDAL.Interfaces;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NHDAL.EAV.Entities
{
    /// <summary>Defines whether an attribute applies to an entity type and how references behave.</summary>
    public class EntityAttribute : IEntity<Guid>
    {
        public virtual Guid Id { get; init; } = Guid.Empty;
        public virtual DateTime Timestamp { get; protected set; }
        public virtual Entity EntityType { get; set; } = null!;
        public virtual Attribute Attribute { get; set; } = null!;
        public virtual bool IsAllowed { get; set; } = true;
        public virtual string Cardinality { get; set; } = "Many";
        public virtual IList<ConditionalRule> ConditionalRules { get; set; } = new List<ConditionalRule>();
    }

    /// <summary>A conditional value override for one entity-attribute association.</summary>
    public class ConditionalRule
    {
        [JsonPropertyName("when")]
        public virtual IDictionary<string, ConditionalPredicate> When { get; set; }
            = new Dictionary<string, ConditionalPredicate>(StringComparer.Ordinal);

        /// <summary>Contains exactly one entry: the association's attribute code and derived value.</summary>
        [JsonPropertyName("override")]
        public virtual IDictionary<string, JsonElement> Override { get; set; }
            = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }

    /// <summary>A typed comparison against another attribute's value.</summary>
    public class ConditionalPredicate
    {
        [JsonPropertyName("operator")]
        public virtual string Operator { get; set; } = string.Empty;
        [JsonPropertyName("value")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public virtual JsonElement Value { get; set; }
    }
}
