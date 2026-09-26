using NHDAL.Interfaces;
using NHDAL.EAV;
using NHDAL.EAV.Entities;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace NHDAL.Tests
{
    [TestFixture]
    public sealed class EavMaterializationContextTests
    {
        private static readonly Guid _projectId = Guid.Parse("90000000-0000-0000-0000-000000000001");

        [Test]
        public void Loads_only_project_scoped_records_and_inherited_metadata_by_attribute_id()
        {
            var parent = Entity("Parent");
            var child = Entity("Child", parent);
            var target = Entity("Target");
            var targetChild = Entity("TargetChild", target);
            var count = Attribute("count", "int");
            var note = Attribute("note", "string");
            var links = Reference("links", target);
            var declarations = new[]
            {
                Declare(parent, count, cardinality: "IgnoredForScalar"), Declare(parent, links, cardinality: "Many"), Declare(child, note)
            };
            var related = new EntityRecord { Id = Id(101), ProjectId = _projectId, EntityType = targetChild };
            var root = new EntityRecord { Id = Id(100), ProjectId = _projectId, EntityType = child };
            root.AttributeMap.Add(new AttributeRecord { AttributeId = count.Id, Value = "37" });
            root.AttributeMap.Add(new AttributeRecord { AttributeId = note.Id, Value = "catalog driven" });
            root.RelationMap.Add(new EntityRecordRelation(links.Id, related.Id));
            root.AttributeMap.Add(new AttributeRecord { AttributeId = Id(199), Value = "preserve" });
            var unrelated = new EntityRecord { Id = Id(102), ProjectId = _projectId, EntityType = target };
            var otherProject = new EntityRecord { Id = related.Id, ProjectId = Id(999), EntityType = target };
            var uow = CreateUow(new[] { parent, child, target, targetChild }, declarations, new[] { root, related, unrelated, otherProject });

            var materializer = new EavMaterializationContext(uow, _projectId);
            var entity = materializer.Load(root.Id);
            materializer.Fetch(entity, links.Id);

            Assert.Multiple(() =>
            {
                Assert.That(entity.GetValue<int>(count.Id), Is.EqualTo(37));
                Assert.That(entity.GetValue<string>(note.Id), Is.EqualTo("catalog driven"));
                Assert.That(entity.GetReferences(links.Id).Single().Id, Is.EqualTo(related.Id));
                Assert.That(entity.GetReferences(links.Id).Single().EntityTypeId, Is.EqualTo(targetChild.Id));
                Assert.That(entity.Values.ContainsKey(Id(199)), Is.False);
            });
        }

        [Test]
        public void Repeated_loads_reuse_context_identity_and_separate_materializers_are_independent()
        {
            var type = Entity("Identity");
            var record = new EntityRecord { Id = Id(110), ProjectId = _projectId, EntityType = type };
            var uow = CreateUow(new[] { type }, Array.Empty<EntityAttribute>(), new[] { record });
            var firstContext = new EavMaterializationContext(uow, _projectId);
            var first = firstContext.Load(record.Id);

            var repeated = firstContext.Load(record.Id);
            var independent = new EavMaterializationContext(uow, _projectId).Load(record.Id);

            Assert.Multiple(() =>
            {
                Assert.That(repeated, Is.SameAs(first));
                Assert.That(independent, Is.Not.SameAs(first));
            });
        }

        [Test]
        public void FetchMany_batches_targets_and_reuses_shared_instances_and_fetch_cache()
        {
            var sourceType = Entity("BatchSource");
            var targetType = Entity("BatchTarget");
            var reference = Reference("targets", targetType);
            var first = new EntityRecord { Id = Id(120), ProjectId = _projectId, EntityType = sourceType };
            var second = new EntityRecord { Id = Id(121), ProjectId = _projectId, EntityType = sourceType };
            var shared = new EntityRecord { Id = Id(122), ProjectId = _projectId, EntityType = targetType };
            first.RelationMap.Add(new EntityRecordRelation(reference.Id, shared.Id));
            second.RelationMap.Add(new EntityRecordRelation(reference.Id, shared.Id));
            var uow = CreateUow(new[] { sourceType, targetType }, new[] { Declare(sourceType, reference) }, new[] { first, second, shared });
            var proxy = (UowProxy)(object)uow;
            var context = new EavMaterializationContext(uow, _projectId);
            var firstEntity = context.Load(first.Id);
            var secondEntity = context.Load(second.Id);
            Assert.That(firstEntity.References.ContainsKey(reference.Id), Is.False);
            var queriesBeforeFetch = proxy.RecordQueries;

            var fetched = context.FetchMany(new[] { firstEntity, secondEntity }, reference.Id);
            var queriesAfterFetch = proxy.RecordQueries;
            var repeated = context.FetchMany(new[] { firstEntity, secondEntity }, reference.Id);

            Assert.Multiple(() =>
            {
                Assert.That(queriesAfterFetch - queriesBeforeFetch, Is.EqualTo(1));
                Assert.That(proxy.RecordQueries, Is.EqualTo(queriesAfterFetch));
                Assert.That(fetched[first.Id].Single(), Is.SameAs(fetched[second.Id].Single()));
                Assert.That(repeated[first.Id].Single(), Is.SameAs(fetched[first.Id].Single()));
            });
        }

        [Test]
        public void Save_recurses_through_loaded_cycles_and_persists_each_changed_record_once()
        {
            var type = Entity("CyclicNode");
            var value = Attribute("value", "string");
            var next = Reference("next", type);
            var first = new EntityRecord { Id = Id(130), ProjectId = _projectId, EntityType = type };
            var second = new EntityRecord { Id = Id(131), ProjectId = _projectId, EntityType = type };
            first.RelationMap.Add(new EntityRecordRelation(next.Id, second.Id));
            second.RelationMap.Add(new EntityRecordRelation(next.Id, first.Id));
            second.AttributeMap.Add(new AttributeRecord { AttributeId = value.Id, Value = "before" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, value), Declare(type, next) }, new[] { first, second });
            var proxy = (UowProxy)(object)uow;
            var context = new EavMaterializationContext(uow, _projectId);
            var firstEntity = context.Load(first.Id);
            var secondEntity = context.Fetch(firstEntity, next.Id).Single();
            Assert.That(context.Fetch(secondEntity, next.Id).Single(), Is.SameAs(firstEntity));
            secondEntity.SetValue(value.Id, "after");

            context.Save(firstEntity);

            Assert.Multiple(() =>
            {
                Assert.That(second.AttributeMap.Single(item => item.AttributeId == value.Id).Value, Is.EqualTo("after"));
                Assert.That(proxy.MergedRecords.Count(record => record.Id == first.Id), Is.Zero);
                Assert.That(proxy.MergedRecords.Count(record => record.Id == second.Id), Is.EqualTo(1));
            });
        }

        [TestCase("project")]
        [TestCase("type")]
        [TestCase("cardinality")]
        [TestCase("attribute")]
        public void Save_rejects_invalid_graph_without_applying_any_record_changes(string failure)
        {
            var sourceType = Entity("ValidatedSource");
            var targetType = Entity("ValidatedTarget");
            var wrongType = Entity("WrongTarget");
            var note = Attribute("note", "string");
            var reference = Reference("target", targetType);
            var declaration = Declare(sourceType, reference, cardinality: "One");
            var root = new EntityRecord { Id = Id(140), ProjectId = _projectId, EntityType = sourceType };
            root.AttributeMap.Add(new AttributeRecord { AttributeId = note.Id, Value = "before" });
            var validTarget = new EntityRecord { Id = Id(141), ProjectId = _projectId, EntityType = targetType };
            var secondTarget = new EntityRecord { Id = Id(142), ProjectId = _projectId, EntityType = targetType };
            var wrongTarget = new EntityRecord { Id = Id(143), ProjectId = _projectId, EntityType = wrongType };
            var otherProjectTarget = new EntityRecord { Id = validTarget.Id, ProjectId = Id(900), EntityType = targetType };
            var uow = CreateUow(new[] { sourceType, targetType, wrongType },
                new[] { Declare(sourceType, note), declaration },
                new[] { root, validTarget, secondTarget, wrongTarget, otherProjectTarget });
            var context = new EavMaterializationContext(uow, _projectId);
            var entity = context.Load(root.Id);
            entity.SetValue(note.Id, "after");
            var targets = failure switch
            {
                "project" => new[] { new EavMaterializationContext(uow, otherProjectTarget.ProjectId).Load(otherProjectTarget.Id) },
                "type" => new[] { context.Load(wrongTarget.Id) },
                "cardinality" => new[] { context.Load(validTarget.Id), context.Load(secondTarget.Id) },
                _ => Array.Empty<MaterializedRecord>()
            };
            if (failure == "attribute")
                entity.SetValue(Id(149), "invalid");
            else
                entity.SetReferences(reference.Id, targets);
            var oldRelations = root.RelationMap.Select(item => (item.AttributeId, item.RelatedRecordId)).ToArray();

            Assert.Throws<InvalidOperationException>(() => context.Save(entity));

            Assert.Multiple(() =>
            {
                Assert.That(root.AttributeMap.Single(item => item.AttributeId == note.Id).Value, Is.EqualTo("before"));
                Assert.That(root.RelationMap.Select(item => (item.AttributeId, item.RelatedRecordId)), Is.EqualTo(oldRelations));
                Assert.That(((UowProxy)(object)uow).MergedRecords, Is.Empty);
            });
        }

        [Test]
        public void Save_updates_only_edited_payload_and_a_fresh_materializer_reloads_it()
        {
            var type = Entity("Document");
            var name = Attribute("name", "string");
            var unknownId = Id(299);
            var record = new EntityRecord { Id = Id(200), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = name.Id, Value = "before" });
            record.AttributeMap.Add(new AttributeRecord { AttributeId = unknownId, Value = "untouched" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, name) }, new[] { record });
            var materializer = new EavMaterializationContext(uow, _projectId);
            var entity = materializer.Load(record.Id);
            entity.SetValue(name.Id, "after");

            materializer.Save(entity);
            var reloaded = new EavMaterializationContext(uow, _projectId).Load(record.Id);

            Assert.Multiple(() =>
            {
                Assert.That(reloaded.GetValue<string>(name.Id), Is.EqualTo("after"));
                Assert.That(record.AttributeMap.Single(item => item.AttributeId == unknownId).Value, Is.EqualTo("untouched"));
                Assert.That(((UowProxy)(object)uow).Merged, Is.SameAs(record));
            });
        }

        [Test]
        public void References_use_attribute_ids_and_accept_target_descendants()
        {
            var sourceType = Entity("Source");
            var targetType = Entity("Target");
            var targetChild = Entity("TargetChild", targetType);
            var alternateTarget = new EntityRecord { Id = Id(302), ProjectId = _projectId, EntityType = targetType };
            var firstReference = Reference("first", targetType);
            var secondReference = Reference("second", targetType);
            var target = new EntityRecord { Id = Id(301), ProjectId = _projectId, EntityType = targetChild };
            var source = new EntityRecord { Id = Id(300), ProjectId = _projectId, EntityType = sourceType };
            source.RelationMap.Add(new EntityRecordRelation(firstReference.Id, target.Id));
            source.RelationMap.Add(new EntityRecordRelation(secondReference.Id, target.Id));
            var unrelatedReferenceId = Id(399);
            source.RelationMap.Add(new EntityRecordRelation(unrelatedReferenceId, Id(398)));
            var uow = CreateUow(new[] { sourceType, targetType, targetChild },
                new[] { Declare(sourceType, firstReference), Declare(sourceType, secondReference) }, new[] { source, target, alternateTarget });

            var materializer = new EavMaterializationContext(uow, _projectId);
            var entity = materializer.Load(source.Id);
            materializer.Fetch(entity, firstReference.Id);
            entity.SetReferences(firstReference.Id, new[] { materializer.Load(alternateTarget.Id) });
            materializer.Save(entity);
            var reloadedMaterializer = new EavMaterializationContext(uow, _projectId);
            var reloaded = reloadedMaterializer.Load(source.Id);
            reloadedMaterializer.Fetch(reloaded, firstReference.Id);
            reloadedMaterializer.Fetch(reloaded, secondReference.Id);

            Assert.Multiple(() =>
            {
                Assert.That(reloaded.GetReferences(firstReference.Id).Single().Id, Is.EqualTo(alternateTarget.Id));
                Assert.That(reloaded.GetReferences(secondReference.Id).Single().Id, Is.EqualTo(target.Id));
                Assert.That(source.RelationMap.Any(item => item.AttributeId == unrelatedReferenceId), Is.True);
            });
        }

        [Test]
        public void Singular_cardinality_and_project_scope_are_enforced()
        {
            var sourceType = Entity("Source");
            var targetType = Entity("Target");
            var reference = Reference("target", targetType);
            var source = new EntityRecord { Id = Id(400), ProjectId = _projectId, EntityType = sourceType };
            source.RelationMap.Add(new EntityRecordRelation(reference.Id, Id(401)));
            source.RelationMap.Add(new EntityRecordRelation(reference.Id, Id(402)));
            var uow = CreateUow(new[] { sourceType, targetType }, new[] { Declare(sourceType, reference, cardinality: "One") }, new[] { source });

            Assert.Throws<InvalidOperationException>(() => new EavMaterializationContext(uow, _projectId).Load(source.Id));
            Assert.Throws<KeyNotFoundException>(() => new EavMaterializationContext(uow, Id(800)).Load(source.Id));
        }

        [Test]
        public void Inherited_attribute_names_cannot_be_redeclared()
        {
            var parent = Entity("Parent");
            var child = Entity("Child", parent);
            var inherited = Attribute("title", "string");
            var replacement = Attribute("title", "string");
            var record = new EntityRecord { Id = Id(500), ProjectId = _projectId, EntityType = child };
            var uow = CreateUow(new[] { parent, child },
                new[] { Declare(parent, inherited), Declare(child, replacement) }, new[] { record });

            Assert.Throws<InvalidOperationException>(() => new EavMaterializationContext(uow, _projectId).Load(record.Id));
        }

        [Test]
        public void Disallowed_attributes_cannot_be_materialized_when_the_record_contains_a_value()
        {
            var type = Entity("Restricted");
            var value = Attribute("locked", "string");
            var declaration = Declare(type, value);
            declaration.IsAllowed = false;
            var record = new EntityRecord { Id = Id(550), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = value.Id, Value = "forbidden" });
            var uow = CreateUow(new[] { type }, new[] { declaration }, new[] { record });

            Assert.Throws<InvalidOperationException>(() => new EavMaterializationContext(uow, _projectId).Load(record.Id));
        }

        [Test]
        public void Conditional_rules_serialize_and_reload_from_json()
        {
            var rules = new List<ConditionalRule>
            {
                Rule(new Dictionary<string, ConditionalPredicate>
                {
                    ["model"] = Predicate("Equals", "EA-23v"),
                    ["active"] = Predicate("Exists")
                }, "display", "Special")
            };

            var serialized = JsonSerializer.Serialize(rules);
            var reloaded = JsonSerializer.Deserialize<List<ConditionalRule>>(serialized)!;

            Assert.Multiple(() =>
            {
                Assert.That(reloaded, Has.Count.EqualTo(1));
                Assert.That(reloaded[0].When["model"].Operator, Is.EqualTo("Equals"));
                Assert.That(reloaded[0].When["model"].Value.GetString(), Is.EqualTo("EA-23v"));
                Assert.That(reloaded[0].When["active"].Value.ValueKind, Is.EqualTo(JsonValueKind.Undefined));
                Assert.That(reloaded[0].Override["display"].GetString(), Is.EqualTo("Special"));
            });
        }

        [Test]
        public void Conditional_rules_support_all_operators_with_declared_types()
        {
            var cases = new (string Operator, string Type, string? Actual, object? Expected, bool Matches)[]
            {
                ("Equals", "int", "5", 5, true),
                ("NotEquals", "int", "5", 6, true),
                ("Exists", "int", "5", null, true),
                ("NotExists", "int", null, null, true),
                ("<", "int", "5", 6, true),
                ("<=", "int", "5", 5, true),
                (">", "int", "7", 6, true),
                (">=", "int", "7", 7, true),
                ("Contains", "string", "alpha-beta", "beta", true),
                ("StartsWith", "string", "alpha-beta", "alpha", true),
                ("Contains", "string", "alpha-beta", "BETA", false)
            };

            for (var i = 0; i < cases.Length; i++)
            {
                var test = cases[i];
                var type = Entity($"Operators{i}");
                var input = Attribute("input", test.Type);
                var output = Attribute("output", "string");
                var outputDeclaration = Declare(type, output);
                outputDeclaration.ConditionalRules.Add(Rule(
                    new Dictionary<string, ConditionalPredicate> { ["input"] = Predicate(test.Operator, test.Expected) },
                    "output", "derived"));
                var record = new EntityRecord { Id = Id(610 + i), ProjectId = _projectId, EntityType = type };
                if (test.Actual is not null)
                    record.AttributeMap.Add(new AttributeRecord { AttributeId = input.Id, Value = test.Actual });
                record.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "stored" });
                var uow = CreateUow(new[] { type }, new[] { Declare(type, input), outputDeclaration }, new[] { record });

                var materialized = new EavMaterializationContext(uow, _projectId).Load(record.Id);

                Assert.That(materialized.GetValue<string>(output.Id), Is.EqualTo(test.Matches ? "derived" : "stored"), test.Operator);
            }
        }

        [Test]
        public void Conditional_rules_and_predicates_are_alternatives_and_and_conditions()
        {
            var type = Entity("Conditional");
            var flag = Attribute("flag", "string");
            var count = Attribute("count", "int");
            var output = Attribute("output", "string");
            var outputDeclaration = Declare(type, output);
            outputDeclaration.ConditionalRules.Add(Rule(new Dictionary<string, ConditionalPredicate>
            {
                ["flag"] = Predicate("Equals", "on"),
                ["count"] = Predicate(">=", 5)
            }, "output", "first"));
            outputDeclaration.ConditionalRules.Add(Rule(new Dictionary<string, ConditionalPredicate>
            {
                ["flag"] = Predicate("Equals", "off")
            }, "output", "second"));

            var matching = new EntityRecord { Id = Id(640), ProjectId = _projectId, EntityType = type };
            matching.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "on" });
            matching.AttributeMap.Add(new AttributeRecord { AttributeId = count.Id, Value = "5" });
            matching.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "stored" });
            var fallback = new EntityRecord { Id = Id(641), ProjectId = _projectId, EntityType = type };
            fallback.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "on" });
            fallback.AttributeMap.Add(new AttributeRecord { AttributeId = count.Id, Value = "4" });
            fallback.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "fallback" });
            var alternate = new EntityRecord { Id = Id(642), ProjectId = _projectId, EntityType = type };
            alternate.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "off" });
            alternate.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "stored" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, flag), Declare(type, count), outputDeclaration }, new[] { matching, fallback, alternate });
            var materializer = new EavMaterializationContext(uow, _projectId);

            var derived = materializer.Load(matching.Id);
            var original = matching.AttributeMap.Single(item => item.AttributeId == output.Id).Value;
            materializer.Save(derived);

            Assert.Multiple(() =>
            {
                Assert.That(derived.GetValue<string>(output.Id), Is.EqualTo("first"));
                Assert.That(new EavMaterializationContext(uow, _projectId).Load(fallback.Id).GetValue<string>(output.Id), Is.EqualTo("fallback"));
                Assert.That(new EavMaterializationContext(uow, _projectId).Load(alternate.Id).GetValue<string>(output.Id), Is.EqualTo("second"));
                Assert.That(matching.AttributeMap.Single(item => item.AttributeId == output.Id).Value, Is.EqualTo(original));
            });
        }

        [Test]
        public void Writes_to_rule_driven_attributes_persist_the_assignment_but_reload_still_applies_the_rule()
        {
            var type = Entity("WritableConditional");
            var flag = Attribute("flag", "string");
            var output = Attribute("output", "string");
            var outputDeclaration = Declare(type, output);
            outputDeclaration.ConditionalRules.Add(Rule(
                new Dictionary<string, ConditionalPredicate> { ["flag"] = Predicate("Equals", "on") },
                "output",
                "derived"));
            var record = new EntityRecord { Id = Id(645), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "on" });
            record.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "stored" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, flag), outputDeclaration }, new[] { record });
            var context = new EavMaterializationContext(uow, _projectId);
            var entity = context.Load(record.Id);
            Assert.That(entity.GetValue<string>(output.Id), Is.EqualTo("derived"));
            entity.SetValue(output.Id, "assigned");

            context.Save(entity);
            var reloaded = new EavMaterializationContext(uow, _projectId).Load(record.Id);

            Assert.Multiple(() =>
            {
                Assert.That(record.AttributeMap.Single(item => item.AttributeId == output.Id).Value, Is.EqualTo("assigned"));
                Assert.That(reloaded.GetValue<string>(output.Id), Is.EqualTo("derived"));
            });
        }

        [Test]
        public void Conditional_rules_reject_unknown_codes_type_mismatches_unsupported_operators_and_bad_overrides()
        {
            AssertInvalidRule("unknown", "string", Predicate("Equals", "x"), new Dictionary<string, JsonElement> { ["output"] = Json("derived") });
            AssertInvalidRule("input", "int", Predicate("Equals", "5"), new Dictionary<string, JsonElement> { ["output"] = Json("derived") });
            AssertInvalidRule("input", "string", Predicate("Matches", "x"), new Dictionary<string, JsonElement> { ["output"] = Json("derived") });
            AssertInvalidRule("input", "string", Predicate("Equals", "x"), new Dictionary<string, JsonElement> { ["output"] = Json(7) });
            AssertInvalidRule("input", "string", Predicate("Equals", "x"), new Dictionary<string, JsonElement>
            {
                ["output"] = Json("derived"),
                ["other"] = Json("extra")
            });
        }

        [Test]
        public void Conditional_rules_reject_multiple_matches()
        {
            var type = Entity("AmbiguousRules");
            var flag = Attribute("flag", "string");
            var output = Attribute("output", "string");
            var declaration = Declare(type, output);
            declaration.ConditionalRules.Add(Rule(new Dictionary<string, ConditionalPredicate> { ["flag"] = Predicate("Equals", "on") }, "output", "first"));
            declaration.ConditionalRules.Add(Rule(new Dictionary<string, ConditionalPredicate> { ["flag"] = Predicate("Equals", "on") }, "output", "second"));
            var record = new EntityRecord { Id = Id(655), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "on" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, flag), declaration }, new[] { record });

            Assert.Throws<InvalidOperationException>(() => new EavMaterializationContext(uow, _projectId).Load(record.Id));
        }

        [Test]
        public void Conditional_rule_edits_merge_through_uow_and_are_seen_by_a_fresh_materializer()
        {
            var type = Entity("EditableRules");
            var flag = Attribute("flag", "string");
            var output = Attribute("output", "string");
            var declaration = Declare(type, output);
            declaration.ConditionalRules.Add(Rule(new Dictionary<string, ConditionalPredicate> { ["flag"] = Predicate("Equals", "on") }, "output", "first"));
            var record = new EntityRecord { Id = Id(660), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = flag.Id, Value = "on" });
            record.AttributeMap.Add(new AttributeRecord { AttributeId = output.Id, Value = "stored" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, flag), declaration }, new[] { record });

            Assert.That(new EavMaterializationContext(uow, _projectId).Load(record.Id).GetValue<string>(output.Id), Is.EqualTo("first"));
            declaration.ConditionalRules = new List<ConditionalRule>
            {
                Rule(new Dictionary<string, ConditionalPredicate> { ["flag"] = Predicate("Equals", "off") }, "output", "second")
            };
            uow.Merge(declaration);

            Assert.That(new EavMaterializationContext(uow, _projectId).Load(record.Id).GetValue<string>(output.Id), Is.EqualTo("stored"));
        }

        private static void AssertInvalidRule(string code, string inputType, ConditionalPredicate predicate, IDictionary<string, JsonElement> overrides)
        {
            var type = Entity("InvalidRule");
            var input = Attribute("input", inputType);
            var output = Attribute("output", "string");
            var declaration = Declare(type, output);
            declaration.ConditionalRules.Add(new ConditionalRule
            {
                When = new Dictionary<string, ConditionalPredicate> { [code] = predicate },
                Override = overrides
            });
            var record = new EntityRecord { Id = Id(650), ProjectId = _projectId, EntityType = type };
            record.AttributeMap.Add(new AttributeRecord { AttributeId = input.Id, Value = inputType == "int" ? "5" : "x" });
            var uow = CreateUow(new[] { type }, new[] { Declare(type, input), declaration }, new[] { record });

            Assert.Throws<InvalidOperationException>(() => new EavMaterializationContext(uow, _projectId).Load(record.Id));
        }

        private static ConditionalRule Rule(IDictionary<string, ConditionalPredicate> when, string overrideCode, object overrideValue)
            => new ConditionalRule()
            {
                When = when,
                Override = new Dictionary<string, JsonElement> { [overrideCode] = Json(overrideValue) }
            };

        private static ConditionalPredicate Predicate(string op, object? value = null)
            => new ConditionalPredicate() { Operator = op, Value = value is null ? default : Json(value) };

        private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

        private static IUnitOfWork CreateUow(IEnumerable<Entity> entities, IEnumerable<EntityAttribute> declarations, IEnumerable<EntityRecord> records)
        {
            var proxy = DispatchProxy.Create<IUnitOfWork, UowProxy>();
            var implementation = (UowProxy)(object)proxy;
            implementation.Entities.AddRange(entities);
            implementation.Declarations.AddRange(declarations);
            implementation.Records.AddRange(records);
            return proxy;
        }

        private static Entity Entity(string name, Entity? parent = null)
            => new Entity() { Id = Guid.NewGuid(), Name = name, ParentEntity = parent };

        private static NHDAL.EAV.Entities.Attribute Attribute(string name, string valueType)
            => new NHDAL.EAV.Entities.Attribute() { Id = Guid.NewGuid(), Name = name, ValueType = valueType };

        private static NHDAL.EAV.Entities.Attribute Reference(string name, Entity target)
            => new NHDAL.EAV.Entities.Attribute() { Id = Guid.NewGuid(), Name = name, ValueType = "reference", TargetEntityType = target };

        private static EntityAttribute Declare(Entity entity, NHDAL.EAV.Entities.Attribute attribute, string cardinality = "Many")
            => new EntityAttribute() { Id = Guid.NewGuid(), EntityType = entity, Attribute = attribute, Cardinality = cardinality };

        private static Guid Id(int tail) => Guid.Parse($"90000000-0000-0000-0000-{tail:D12}");

        public class UowProxy : DispatchProxy
        {
            public List<Entity> Entities { get; } = new List<Entity>();
            public List<EntityAttribute> Declarations { get; } = new List<EntityAttribute>();
            public List<EntityRecord> Records { get; } = new List<EntityRecord>();
            public List<EntityRecord> MergedRecords { get; } = new List<EntityRecord>();
            public object? Merged { get; private set; }
            public int RecordQueries { get; private set; }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod?.Name == nameof(IUnitOfWork.Query))
                {
                    var type = targetMethod.GetGenericArguments()[0];
                    if (type == typeof(Entity)) return Entities.AsQueryable();
                    if (type == typeof(EntityAttribute)) return Declarations.AsQueryable();
                    if (type == typeof(EntityRecord))
                    {
                        RecordQueries++;
                        return Records.AsQueryable();
                    }
                    throw new NotSupportedException($"No in-memory set for '{type.Name}'.");
                }
                if (targetMethod?.Name == nameof(IUnitOfWork.Merge))
                {
                    Merged = args![0];
                    if (args[0] is EntityRecord record)
                        MergedRecords.Add(record);
                    if (args[0] is EntityAttribute declaration)
                    {
                        var index = Declarations.FindIndex(item => item.Id == declaration.Id);
                        if (index >= 0) Declarations[index] = declaration;
                        else Declarations.Add(declaration);
                    }
                    return args[0];
                }
                throw new NotSupportedException($"Unexpected unit of work call '{targetMethod?.Name}'.");
            }
        }
    }
}
