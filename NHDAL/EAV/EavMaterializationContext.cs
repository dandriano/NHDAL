using NHDAL.Interfaces;
using NHDAL.EAV.Entities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace NHDAL.EAV
{
    /// <summary>A runtime entity whose schema and values are identified by catalog IDs.</summary>
    public sealed class MaterializedRecord
    {
        private readonly Dictionary<Guid, object?> _values = new Dictionary<Guid, object?>();
        private readonly Dictionary<Guid, IReadOnlyList<MaterializedRecord>> _references = new Dictionary<Guid, IReadOnlyList<MaterializedRecord>>();
        private readonly HashSet<Guid> _changedValues = new HashSet<Guid>();
        private readonly HashSet<Guid> _changedReferences = new HashSet<Guid>();

        internal MaterializedRecord(EntityRecord record, IReadOnlyDictionary<Guid, EntityAttribute> metadata)
        {
            _record = record;
            _metadata = metadata;
        }

        internal EntityRecord _record { get; private set; }
        internal IReadOnlyDictionary<Guid, EntityAttribute> _metadata { get; }
        public Guid Id => _record.Id;
        public Guid ProjectId => _record.ProjectId;
        public Guid EntityTypeId => _record.EntityType.Id;
        public IReadOnlyDictionary<Guid, object?> Values => _values;
        public IReadOnlyDictionary<Guid, IReadOnlyList<MaterializedRecord>> References => _references;

        public T? GetValue<T>(Guid attributeId)
        {
            if (!_values.TryGetValue(attributeId, out var value) || value is null)
                return default;
            if (value is T typed)
                return typed;
            return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
        }

        public void SetValue(Guid attributeId, object? value)
        {
            _values[attributeId] = value;
            _changedValues.Add(attributeId);
        }

        public IReadOnlyList<MaterializedRecord> GetReferences(Guid attributeId)
            => _references.TryGetValue(attributeId, out var values) ? values : Array.Empty<MaterializedRecord>();

        public void SetReferences(Guid attributeId, IEnumerable<MaterializedRecord> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            var targets = values.ToArray();
            if (targets.Any(target => target is null))
                throw new ArgumentException("Reference targets cannot contain null values.", nameof(values));
            _references[attributeId] = targets;
            _changedReferences.Add(attributeId);
        }

        internal bool IsValueChanged(Guid id) => _changedValues.Contains(id);
        internal bool IsReferenceChanged(Guid id) => _changedReferences.Contains(id);
        internal IEnumerable<Guid> _changedAttributeIds => _changedValues.Concat(_changedReferences).Distinct();
        internal IEnumerable<KeyValuePair<Guid, IReadOnlyList<MaterializedRecord>>> _loadedReferences => _references;
        internal void SetLoadedValue(Guid id, object value) => _values[id] = value;
        internal void SetLoadedReferences(Guid id, IReadOnlyList<MaterializedRecord> values) => _references[id] = values;
        internal void SetManagedRecord(EntityRecord record) => _record = record;
    }

    /// <summary>A project-scoped EAV materialization context tied to one unit of work.</summary>
    /// <remarks>Commit and rollback remain the responsibility of the caller's unit of work.</remarks>
    public sealed class EavMaterializationContext
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly MaterializationContext _context;

        public EavMaterializationContext(IUnitOfWork unitOfWork, Guid projectId)
        {
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
            ProjectId = projectId;
            _context = new MaterializationContext(_unitOfWork, projectId);
        }

        public Guid ProjectId { get; }

        public MaterializedRecord Load(Guid recordId)
        {
            if (_context.TryGet(recordId, out var cached))
                return cached;

            var record = _unitOfWork.Query<EntityRecord>()
                .SingleOrDefault(candidate => candidate.Id == recordId && candidate.ProjectId == ProjectId);
            if (record is null)
                throw new KeyNotFoundException($"No entity record '{recordId}' exists in project '{ProjectId}'.");

            return _context.Materialize(record);
        }

        /// <summary>Loads one reference attribute on demand. Repeated calls reuse the context cache.</summary>
        public IReadOnlyList<MaterializedRecord> Fetch(MaterializedRecord entity, Guid attributeId)
        {
            ArgumentNullException.ThrowIfNull(entity);
            EnsureProject(entity);
            return _context.Fetch(entity, attributeId);
        }

        /// <summary>Loads one reference attribute for many records with a single target-record query.</summary>
        public IReadOnlyDictionary<Guid, IReadOnlyList<MaterializedRecord>> FetchMany(
            IEnumerable<MaterializedRecord> entities,
            Guid attributeId)
        {
            ArgumentNullException.ThrowIfNull(entities);
            var sources = entities.ToArray();
            foreach (var source in sources)
                EnsureProject(source);
            return _context.FetchMany(sources, attributeId);
        }

        /// <summary>Writes only edited attribute IDs and merges the backing JSONB record.</summary>
        public EntityRecord Save(MaterializedRecord entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            EnsureProject(entity);
            return _context.Save(entity);
        }

        private void EnsureProject(MaterializedRecord entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (entity.ProjectId != ProjectId)
                throw new InvalidOperationException($"Record '{entity.Id}' belongs to a different materialization context.");
        }

        private sealed class MaterializationContext
        {
            private readonly IUnitOfWork _ctx;
            private readonly Guid _projectId;
            private readonly Dictionary<Guid, MaterializedRecord> _instances = new Dictionary<Guid, MaterializedRecord>();
            private readonly Dictionary<Guid, IReadOnlyDictionary<Guid, EntityAttribute>> _metadata = new Dictionary<Guid, IReadOnlyDictionary<Guid, EntityAttribute>>();
            private readonly Dictionary<Guid, IReadOnlyList<Entity>> _chains = new Dictionary<Guid, IReadOnlyList<Entity>>();

            internal MaterializationContext(IUnitOfWork uow, Guid projectId)
            {
                _ctx = uow;
                _projectId = projectId;
            }

            internal bool TryGet(Guid recordId, out MaterializedRecord entity)
                => _instances.TryGetValue(recordId, out entity!);

            internal IReadOnlyList<MaterializedRecord> Fetch(MaterializedRecord entity, Guid attributeId)
                => FetchMany(new[] { entity }, attributeId)[entity.Id];

            internal IReadOnlyDictionary<Guid, IReadOnlyList<MaterializedRecord>> FetchMany(
                IReadOnlyList<MaterializedRecord> entities,
                Guid attributeId)
            {
                foreach (var entity in entities)
                    EnsureOwned(entity);

                var result = new Dictionary<Guid, IReadOnlyList<MaterializedRecord>>();
                var pending = new List<(MaterializedRecord Source, EntityAttribute Definition, Guid[] TargetIds)>();
                var allTargetIds = new HashSet<Guid>();
                var uniqueEntities = entities.GroupBy(entity => entity.Id).Select(group => group.First()).ToArray();

                foreach (var entity in uniqueEntities)
                {
                    if (result.ContainsKey(entity.Id))
                        continue;
                    if (!entity._metadata.TryGetValue(attributeId, out var definition))
                        throw new InvalidOperationException($"Attribute '{attributeId}' is not active on entity type '{entity.EntityTypeId}'.");
                    if (!definition.IsAllowed)
                        throw new InvalidOperationException($"Reference '{definition.Attribute.Name}' is not allowed on entity type '{definition.EntityType.Name}'.");
                    if (definition.Attribute.TargetEntityType is null)
                        throw new InvalidOperationException($"Scalar attribute '{definition.Attribute.Name}' cannot be fetched as a reference.");
                    if (entity.References.TryGetValue(attributeId, out var cached))
                    {
                        result.Add(entity.Id, cached);
                        continue;
                    }

                    var relations = entity._record.RelationMap.Where(item => item.AttributeId == attributeId).ToArray();
                    CheckCardinality(entity.Id, definition, relations.Length);
                    var targetIds = relations.Select(item => item.RelatedRecordId).ToArray();
                    if (targetIds.Distinct().Count() != targetIds.Length)
                        throw new InvalidOperationException($"Record '{entity.Id}' contains duplicate targets for reference '{definition.Attribute.Name}'.");
                    pending.Add((entity, definition, targetIds));
                    allTargetIds.UnionWith(targetIds);
                }

                var targetIdArray = allTargetIds.ToArray();
                var records = targetIdArray.Length == 0
                    ? new Dictionary<Guid, EntityRecord>()
                    : _ctx.Query<EntityRecord>()
                        .Where(candidate => candidate.ProjectId == _projectId && targetIdArray.Contains(candidate.Id))
                        .ToDictionary(candidate => candidate.Id);
                if (records.Count != allTargetIds.Count)
                {
                    var missing = allTargetIds.First(id => !records.ContainsKey(id));
                    throw new InvalidOperationException($"Related record '{missing}' is missing from project '{_projectId}'.");
                }

                foreach (var (source, definition, targetIds) in pending)
                {
                    var targetTypeId = definition.Attribute.TargetEntityType!.Id;
                    var targets = new List<MaterializedRecord>(targetIds.Length);
                    foreach (var targetId in targetIds)
                    {
                        var targetRecord = records[targetId];
                        if (!IsTargetOrDescendant(targetRecord.EntityType.Id, targetTypeId))
                            throw new InvalidOperationException($"Record '{targetId}' is not of target entity type '{targetTypeId}' or one of its descendants.");
                        targets.Add(Materialize(targetRecord));
                    }
                    source.SetLoadedReferences(attributeId, targets);
                    result.Add(source.Id, targets);
                }

                return result;
            }

            internal EntityRecord Save(MaterializedRecord root)
            {
                var visited = new HashSet<Guid>();
                var graph = new List<MaterializedRecord>();
                var stack = new Stack<MaterializedRecord>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    var entity = stack.Pop();
                    EnsureOwned(entity);
                    if (!visited.Add(entity.Id))
                        continue;
                    if (entity.Id == Guid.Empty)
                        throw new ArgumentException("Only persisted entity records can be updated.", nameof(root));
                    graph.Add(entity);
                    foreach (var loaded in entity._loadedReferences)
                        foreach (var target in loaded.Value)
                            stack.Push(target);
                }

                var plans = graph.Select(BuildSavePlan).ToList();

                // Apply only after every record and every changed edge in the graph has validated.
                foreach (var plan in plans)
                    Apply(plan);

                foreach (var plan in plans.Where(plan => plan.HasChanges))
                    plan.Entity.SetManagedRecord(_ctx.Merge(plan.Entity._record));

                return root._record;
            }

            private RecordSavePlan BuildSavePlan(MaterializedRecord entity)
            {
                var plan = new RecordSavePlan(entity);
                foreach (var changedId in entity._changedAttributeIds)
                {
                    if (!entity._metadata.TryGetValue(changedId, out var definition))
                        throw new InvalidOperationException($"Attribute '{changedId}' is not active on entity type '{entity.EntityTypeId}'.");
                    if (!definition.IsAllowed)
                        throw new InvalidOperationException($"Attribute '{definition.Attribute.Name}' is not allowed on entity type '{definition.EntityType.Name}'.");
                    if (definition.Attribute.TargetEntityType is null && entity.IsReferenceChanged(changedId))
                        throw new InvalidOperationException($"Scalar attribute '{definition.Attribute.Name}' cannot store references.");
                    if (definition.Attribute.TargetEntityType is not null && entity.IsValueChanged(changedId))
                        throw new InvalidOperationException($"Reference attribute '{definition.Attribute.Name}' cannot store a scalar value.");

                    if (entity.IsValueChanged(changedId))
                    {
                        var stored = entity._record.AttributeMap.Where(item => item.AttributeId == changedId).ToArray();
                        if (stored.Length > 1)
                            throw new InvalidOperationException($"Record '{entity.Id}' contains duplicate values for attribute '{changedId}'.");
                        var value = entity.Values[changedId];
                        plan.Values.Add(changedId, value is null ? null : ValueCodec.Write(value, definition.Attribute.ValueType));
                    }
                    else
                    {
                        if (!entity.References.TryGetValue(changedId, out var targets))
                            throw new InvalidOperationException($"Reference '{definition.Attribute.Name}' has not been loaded or assigned.");
                        CheckCardinality(entity.Id, definition, targets.Count);
                        var targetTypeId = definition.Attribute.TargetEntityType!.Id;
                        var targetIds = new List<Guid>(targets.Count);
                        var seenTargets = new HashSet<Guid>();
                        foreach (var target in targets)
                        {
                            EnsureOwned(target);
                            if (target.ProjectId != entity.ProjectId)
                                throw new InvalidOperationException("References cannot cross project boundaries.");
                            if (!seenTargets.Add(target.Id))
                                throw new InvalidOperationException($"Reference '{definition.Attribute.Name}' contains duplicate target '{target.Id}'.");
                            if (!IsTargetOrDescendant(target.EntityTypeId, targetTypeId))
                                throw new InvalidOperationException($"Record '{target.Id}' is not of target entity type '{targetTypeId}' or one of its descendants.");
                            targetIds.Add(target.Id);
                        }
                        plan.References.Add(changedId, targetIds);
                    }
                }
                return plan;
            }

            private static void Apply(RecordSavePlan plan)
            {
                foreach (var (attributeId, serialized) in plan.Values)
                {
                    var stored = plan.Entity._record.AttributeMap.Where(item => item.AttributeId == attributeId).ToArray();
                    if (serialized is null)
                    {
                        foreach (var item in stored)
                            plan.Entity._record.AttributeMap.Remove(item);
                    }
                    else if (stored.Length == 0)
                    {
                        plan.Entity._record.AttributeMap.Add(new AttributeRecord { AttributeId = attributeId, Value = serialized });
                    }
                    else
                    {
                        stored[0].Value = serialized;
                    }
                }

                foreach (var (attributeId, targetIds) in plan.References)
                {
                    foreach (var relation in plan.Entity._record.RelationMap.Where(item => item.AttributeId == attributeId).ToArray())
                        plan.Entity._record.RelationMap.Remove(relation);
                    foreach (var targetId in targetIds)
                        plan.Entity._record.RelationMap.Add(new EntityRecordRelation(attributeId, targetId));
                }
            }

            private void EnsureOwned(MaterializedRecord entity)
            {
                if (entity.ProjectId != _projectId
                    || !_instances.TryGetValue(entity.Id, out var canonical)
                    || !ReferenceEquals(entity, canonical))
                    throw new InvalidOperationException("Records used in a materialization context must be loaded by that context.");
            }

            private sealed class RecordSavePlan
            {
                internal RecordSavePlan(MaterializedRecord entity) => Entity = entity;
                internal MaterializedRecord Entity { get; }
                internal Dictionary<Guid, string?> Values { get; } = new Dictionary<Guid, string?>();
                internal Dictionary<Guid, List<Guid>> References { get; } = new Dictionary<Guid, List<Guid>>();
                internal bool HasChanges => Values.Count != 0 || References.Count != 0;
            }

            internal MaterializedRecord Materialize(EntityRecord record)
            {
                if (record.ProjectId != _projectId)
                    throw new InvalidOperationException($"Record '{record.Id}' belongs to a different project.");
                if (_instances.TryGetValue(record.Id, out var existing))
                    return existing;

                var definitions = GetMetadata(record.EntityType.Id);
                var entity = new MaterializedRecord(record, definitions);

                foreach (var (attributeId, definition) in definitions)
                {
                    var attribute = definition.Attribute;
                    var values = record.AttributeMap.Where(item => item.AttributeId == attributeId).ToList();
                    var relations = record.RelationMap.Where(item => item.AttributeId == attributeId).ToList();

                    if (!definition.IsAllowed)
                    {
                        if (values.Count != 0 || relations.Count != 0)
                            throw new InvalidOperationException($"Record '{record.Id}' stores disallowed attribute '{attribute.Name}'.");
                        continue;
                    }

                    if (attribute.TargetEntityType is null)
                    {
                        if (relations.Count != 0)
                            throw new InvalidOperationException($"Scalar attribute '{attribute.Name}' has reference payload.");
                        if (values.Count > 1)
                            throw new InvalidOperationException($"Record '{record.Id}' contains duplicate values for attribute '{attributeId}'.");
                        if (values.Count == 1)
                            entity.SetLoadedValue(attributeId, ValueCodec.Read(values[0].Value, attribute.ValueType));
                        continue;
                    }

                    if (values.Count != 0)
                        throw new InvalidOperationException($"Reference attribute '{attribute.Name}' has scalar payload.");
                    CheckCardinality(record.Id, definition, relations.Count);
                    var relatedIds = relations.Select(item => item.RelatedRecordId).Distinct().ToArray();
                    if (relatedIds.Length != relations.Count)
                        throw new InvalidOperationException($"Record '{record.Id}' contains duplicate targets for reference '{attribute.Name}'.");
                    if (attribute.TargetEntityType.Id == Guid.Empty)
                        throw new InvalidOperationException($"Reference '{attribute.Name}' has no target entity type.");
                    if (relatedIds.Length == 0)
                        entity.SetLoadedReferences(attributeId, Array.Empty<MaterializedRecord>());
                }

                ApplyConditionalOverrides(record, entity, definitions);
                _instances.Add(record.Id, entity);
                return entity;
            }

            private IReadOnlyDictionary<Guid, EntityAttribute> GetMetadata(Guid entityTypeId)
            {
                if (_metadata.TryGetValue(entityTypeId, out var cached))
                    return cached;

                var chain = LoadEntityChain(entityTypeId).Reverse().ToArray();
                var typeIds = chain.Select(type => type.Id).ToArray();
                var declarations = _ctx.Query<EntityAttribute>()
                    .Where(item => typeIds.Contains(item.EntityType.Id))
                    .ToList();

                var definitionsByAttribute = declarations.GroupBy(item => item.Attribute.Id).ToArray();
                foreach (var group in definitionsByAttribute)
                {
                    if (group.Select(item => item.EntityType.Id).Distinct().Count() > 1)
                        throw new InvalidOperationException($"Attribute '{group.First().Attribute.Name}' is redeclared in an entity descendant.");
                    if (group.Count() > 1)
                        throw new InvalidOperationException($"Attribute '{group.First().Attribute.Name}' has more than one association on entity type '{group.First().EntityType.Name}'.");
                }

                var duplicateName = definitionsByAttribute
                    .Select(group => group.First().Attribute)
                    .GroupBy(attribute => attribute.Name, StringComparer.Ordinal)
                    .FirstOrDefault(group => group.Count() > 1);
                if (duplicateName is not null)
                    throw new InvalidOperationException($"Attribute name '{duplicateName.Key}' is defined more than once in an entity inheritance chain.");

                var result = definitionsByAttribute.ToDictionary(group => group.Key, group => group.Single());
                _metadata.Add(entityTypeId, result);
                return result;
            }

            private static void ApplyConditionalOverrides(
                EntityRecord record,
                MaterializedRecord entity,
                IReadOnlyDictionary<Guid, EntityAttribute> definitions)
            {
                var attributesByCode = definitions.Values.ToDictionary(
                    definition => definition.Attribute.Name,
                    definition => definition,
                    StringComparer.Ordinal);

                foreach (var (attributeId, definition) in definitions)
                {
                    if (!definition.IsAllowed)
                        continue;
                    var rules = definition.ConditionalRules;
                    if (rules is null)
                        throw new InvalidOperationException($"Conditional rules for attribute '{definition.Attribute.Name}' cannot be null.");

                    var matchingValues = new List<object>();
                    foreach (var rule in rules)
                    {
                        ValidateRule(definition, rule, attributesByCode);
                        if (RuleMatches(rule, record, attributesByCode))
                            matchingValues.Add(ValueCodec.ReadJson(rule.Override[definition.Attribute.Name], definition.Attribute.ValueType));
                    }

                    if (matchingValues.Count > 1)
                        throw new InvalidOperationException($"More than one conditional rule matches attribute '{definition.Attribute.Name}' on record '{record.Id}'.");
                    if (matchingValues.Count == 1)
                        entity.SetLoadedValue(attributeId, matchingValues[0]);
                }
            }

            private static void ValidateRule(
                EntityAttribute definition,
                ConditionalRule? rule,
                IReadOnlyDictionary<string, EntityAttribute> attributesByCode)
            {
                if (rule is null || rule.When is null || rule.Override is null)
                    throw new InvalidOperationException($"Conditional rule for attribute '{definition.Attribute.Name}' is malformed.");
                if (definition.Attribute.TargetEntityType is not null)
                    throw new InvalidOperationException($"Reference attribute '{definition.Attribute.Name}' cannot have conditional value overrides.");
                if (rule.Override.Count != 1 || !rule.Override.ContainsKey(definition.Attribute.Name))
                    throw new InvalidOperationException($"Conditional override for attribute '{definition.Attribute.Name}' must contain exactly that attribute's code.");
                _ = ValueCodec.ReadJson(rule.Override[definition.Attribute.Name], definition.Attribute.ValueType);

                foreach (var (code, predicate) in rule.When)
                {
                    if (!attributesByCode.TryGetValue(code, out var parameter))
                        throw new InvalidOperationException($"Conditional rule for '{definition.Attribute.Name}' references unknown attribute code '{code}'.");
                    if (predicate is null)
                        throw new InvalidOperationException($"Predicate for attribute code '{code}' is malformed.");

                    var op = NormalizeOperator(predicate.Operator);
                    var needsValue = op is "Equals" or "NotEquals" or "LessThan" or "LessThanOrEqual" or "GreaterThan" or "GreaterThanOrEqual" or "Contains" or "StartsWith";
                    if (op is null)
                        throw new InvalidOperationException($"Unknown conditional operator '{predicate.Operator}'.");
                    if (needsValue && predicate.Value.ValueKind == JsonValueKind.Undefined)
                        throw new InvalidOperationException($"Operator '{predicate.Operator}' requires a value for attribute code '{code}'.");
                    if (!needsValue && predicate.Value.ValueKind != JsonValueKind.Undefined)
                        throw new InvalidOperationException($"Operator '{predicate.Operator}' does not accept a value for attribute code '{code}'.");
                    if (needsValue && parameter.Attribute.TargetEntityType is not null)
                        throw new InvalidOperationException($"Comparison operator '{op}' cannot be used with reference attribute code '{code}'.");
                    if (op is "Contains" or "StartsWith")
                    {
                        if (!string.Equals(parameter.Attribute.ValueType, "string", StringComparison.OrdinalIgnoreCase)
                            || predicate.Value.ValueKind != JsonValueKind.String)
                            throw new InvalidOperationException($"Operator '{op}' requires a string attribute and string value for code '{code}'.");
                    }
                    else if (needsValue)
                    {
                        _ = ValueCodec.ReadJson(predicate.Value, parameter.Attribute.ValueType);
                    }
                }
            }

            private static bool RuleMatches(
                ConditionalRule rule,
                EntityRecord record,
                IReadOnlyDictionary<string, EntityAttribute> attributesByCode)
                => rule.When.All(pair => PredicateMatches(pair.Key, pair.Value, record, attributesByCode));

            private static bool PredicateMatches(
                string code,
                ConditionalPredicate predicate,
                EntityRecord record,
                IReadOnlyDictionary<string, EntityAttribute> attributesByCode)
            {
                var parameter = attributesByCode[code];
                var attributeId = parameter.Attribute.Id;
                var stored = record.AttributeMap.Where(item => item.AttributeId == attributeId).ToArray();
                var relations = record.RelationMap.Where(item => item.AttributeId == attributeId).ToArray();
                if (stored.Length > 1)
                    throw new InvalidOperationException($"Record '{record.Id}' has duplicate values for condition attribute '{attributeId}'.");
                if (relations.Length > 1 && parameter.Attribute.TargetEntityType is null)
                    throw new InvalidOperationException($"Scalar condition attribute '{code}' has reference payload.");

                var exists = parameter.Attribute.TargetEntityType is null ? stored.Length == 1 : relations.Length > 0;
                var op = NormalizeOperator(predicate.Operator)!;
                if (op == "Exists") return exists;
                if (op == "NotExists") return !exists;
                if (!exists) return false;

                // Conditions use stored record values, so derived overrides cannot create order-dependent rules.
                var actual = ValueCodec.Read(stored[0].Value, parameter.Attribute.ValueType);
                var expected = ValueCodec.ReadJson(predicate.Value, parameter.Attribute.ValueType);
                if (op == "Equals") return Equals(actual, expected);
                if (op == "NotEquals") return !Equals(actual, expected);
                if (op == "Contains") return ((string)actual).Contains((string)expected, StringComparison.Ordinal);
                if (op == "StartsWith") return ((string)actual).StartsWith((string)expected, StringComparison.Ordinal);

                var comparison = ((IComparable)actual).CompareTo(expected);
                return op switch
                {
                    "LessThan" => comparison < 0,
                    "LessThanOrEqual" => comparison <= 0,
                    "GreaterThan" => comparison > 0,
                    "GreaterThanOrEqual" => comparison >= 0,
                    _ => throw new InvalidOperationException($"Unknown conditional operator '{predicate.Operator}'.")
                };
            }

            private static string? NormalizeOperator(string op) => op switch
            {
                "Equals" => "Equals",
                "NotEquals" => "NotEquals",
                "Exists" => "Exists",
                "NotExists" => "NotExists",
                "<" or "LessThan" => "LessThan",
                "<=" or "LessThanOrEqual" => "LessThanOrEqual",
                ">" or "GreaterThan" => "GreaterThan",
                ">=" or "GreaterThanOrEqual" => "GreaterThanOrEqual",
                "Contains" => "Contains",
                "StartsWith" => "StartsWith",
                _ => null
            };

            private IReadOnlyList<Entity> LoadEntityChain(Guid entityTypeId)
            {
                if (_chains.TryGetValue(entityTypeId, out var cached))
                    return cached;

                var result = new List<Entity>();
                var seen = new HashSet<Guid>();
                var current = _ctx.Query<Entity>().SingleOrDefault(entity => entity.Id == entityTypeId);
                while (current is not null)
                {
                    if (!seen.Add(current.Id))
                        throw new InvalidOperationException($"Entity inheritance contains a cycle at '{current.Id}'.");
                    result.Add(current);
                    current = current.ParentEntity;
                }
                if (result.Count == 0)
                    throw new InvalidOperationException($"Entity type '{entityTypeId}' is missing from the catalog.");
                _chains.Add(entityTypeId, result);
                return result;
            }

            private bool IsTargetOrDescendant(Guid actualTypeId, Guid targetTypeId)
                => LoadEntityChain(actualTypeId).Any(entity => entity.Id == targetTypeId);
        }

        private static void CheckCardinality(Guid recordId, EntityAttribute definition, int count)
        {
            if (definition.Cardinality == "One" && count > 1)
                throw new InvalidOperationException($"Record '{recordId}' has more than one target for singular reference '{definition.Attribute.Name}'.");
            if (definition.Cardinality is not ("One" or "Many"))
                throw new InvalidOperationException($"Unknown cardinality '{definition.Cardinality}' for attribute '{definition.Attribute.Name}'.");
        }
    }

    internal static class ValueCodec
    {
        internal static object ReadJson(JsonElement value, string valueType)
        {
            var normalizedType = valueType.ToLowerInvariant();
            var expectedKind = normalizedType switch
            {
                "string" => JsonValueKind.String,
                "bool" or "boolean" => JsonValueKind.True,
                "int" or "integer" or "int32" or "long" or "int64" or "float" or "single" or "double" or "decimal" => JsonValueKind.Number,
                "guid" or "uuid" or "datetime" => JsonValueKind.String,
                _ => throw new NotSupportedException($"Scalar value type '{valueType}' is not supported.")
            };

            var validKind = expectedKind == JsonValueKind.True
                ? value.ValueKind is JsonValueKind.True or JsonValueKind.False
                : value.ValueKind == expectedKind;
            if (!validKind)
                throw new InvalidOperationException($"JSON value '{value}' does not match declared scalar type '{valueType}'.");

            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            return Read(text, valueType);
        }

        internal static object Read(string value, string valueType)
        {
            try
            {
                return valueType.ToLowerInvariant() switch
                {
                    "string" => value,
                    "bool" or "boolean" => bool.Parse(value),
                    "int" or "integer" or "int32" => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture),
                    "long" or "int64" => long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture),
                    "float" or "single" => float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture),
                    "double" => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture),
                    "decimal" => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture),
                    "guid" or "uuid" => Guid.Parse(value),
                    "datetime" => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    _ => throw new NotSupportedException($"Scalar value type '{valueType}' is not supported.")
                };
            }
            catch (Exception exception) when (exception is FormatException or OverflowException or NotSupportedException)
            {
                throw new FormatException($"Value '{value}' cannot be read as '{valueType}'.", exception);
            }
        }

        internal static string Write(object value, string valueType)
        {
            var expected = valueType.ToLowerInvariant() switch
            {
                "string" => typeof(string),
                "bool" or "boolean" => typeof(bool),
                "int" or "integer" or "int32" => typeof(int),
                "long" or "int64" => typeof(long),
                "float" or "single" => typeof(float),
                "double" => typeof(double),
                "decimal" => typeof(decimal),
                "guid" or "uuid" => typeof(Guid),
                "datetime" => typeof(DateTime),
                _ => throw new NotSupportedException($"Scalar value type '{valueType}' is not supported.")
            };
            if (!expected.IsInstanceOfType(value))
                throw new InvalidOperationException($"A value of type '{value.GetType().Name}' cannot be stored as '{valueType}'.");
            return value switch
            {
                DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty
            };
        }
    }
}
