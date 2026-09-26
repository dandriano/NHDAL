using NHDAL.Json;
using NHDAL.EAV.Entities;
using Npgsql;
using NpgsqlTypes;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Data;
using System.Text.Json;

namespace NHDAL.Tests
{
    [TestFixture]
    public sealed class JsonTypeTests
    {
        [TestCase(NpgsqlDbType.Json)]
        [TestCase(NpgsqlDbType.Jsonb)]
        public void Json_parameters_keep_their_postgres_type_for_null_and_non_null_values(NpgsqlDbType expectedType)
        {
            JsonType<List<ConditionalRule>> userType = expectedType == NpgsqlDbType.Json
                ? new JsonType<List<ConditionalRule>>()
                : new JsonbType<List<ConditionalRule>>();
            var rule = new ConditionalRule
            {
                When = new Dictionary<string, ConditionalPredicate>
                {
                    ["model"] = new ConditionalPredicate { Operator = "Equals", Value = JsonSerializer.SerializeToElement("EA-23v") }
                },
                Override = new Dictionary<string, JsonElement>
                {
                    ["display"] = JsonSerializer.SerializeToElement("Special edition")
                }
            };

            using var command = new NpgsqlCommand();
            command.Parameters.Add(new NpgsqlParameter());
            userType.NullSafeSet(command, null, 0, null!);

            Assert.Multiple(() =>
            {
                Assert.That(command.Parameters[0].NpgsqlDbType, Is.EqualTo(expectedType));
                Assert.That(command.Parameters[0].Value, Is.EqualTo(DBNull.Value));
            });

            userType.NullSafeSet(command, new List<ConditionalRule>(), 0, null!);

            Assert.Multiple(() =>
            {
                Assert.That(command.Parameters[0].NpgsqlDbType, Is.EqualTo(expectedType));
                Assert.That(command.Parameters[0].Value, Is.EqualTo("[]"));
            });

            userType.NullSafeSet(command, new List<ConditionalRule> { rule }, 0, null!);

            Assert.Multiple(() =>
            {
                Assert.That(command.Parameters[0].NpgsqlDbType, Is.EqualTo(expectedType));
                Assert.That((string)command.Parameters[0].Value, Does.Contain("EA-23v"));
                Assert.That((string)command.Parameters[0].Value, Does.Contain("Special edition"));
            });
        }

        [Test]
        public void Mutable_user_type_contract_snapshots_and_compares_values_by_content()
        {
            var userType = new JsonbType<List<ConditionalRule>>();
            var value = new List<ConditionalRule>
            {
                new ConditionalRule
                {
                    When = new Dictionary<string, ConditionalPredicate>
                    {
                        ["active"] = new ConditionalPredicate { Operator = "Exists" }
                    },
                    Override = new Dictionary<string, JsonElement>
                    {
                        ["display"] = JsonSerializer.SerializeToElement("Enabled")
                    }
                }
            };

            var deepCopy = (List<ConditionalRule>)userType.DeepCopy(value)!;
            var disassembled = (string)userType.Disassemble(value);
            var assembled = (List<ConditionalRule>)userType.Assemble(disassembled, owner: null!);
            var replaced = (List<ConditionalRule>)userType.Replace(value, target: deepCopy, owner: null!);

            Assert.Multiple(() =>
            {
                Assert.That(userType.Equals(value, deepCopy), Is.True);
                Assert.That(userType.GetHashCode(value), Is.EqualTo(userType.GetHashCode(deepCopy)));
                Assert.That(userType.IsMutable, Is.True);
                Assert.That(deepCopy, Is.Not.SameAs(value));
                Assert.That(disassembled, Does.Contain("Enabled"));
                Assert.That(assembled, Is.Not.SameAs(value));
                Assert.That(replaced, Is.SameAs(value));
            });

            value[0].Override["display"] = JsonSerializer.SerializeToElement("Changed");

            Assert.Multiple(() =>
            {
                Assert.That(deepCopy[0].Override["display"].GetString(), Is.EqualTo("Enabled"));
                Assert.That(assembled[0].Override["display"].GetString(), Is.EqualTo("Enabled"));
                Assert.That(replaced[0].Override["display"].GetString(), Is.EqualTo("Changed"));
                Assert.That(userType.Equals(value, deepCopy), Is.False);
            });
        }

        [Test]
        public void Json_and_jsonb_types_declare_distinct_postgres_parameter_types()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new JsonType<List<ConditionalRule>>().SqlTypes[0].DbType, Is.EqualTo(DbType.Object));
                Assert.That(((NpgsqlType)new JsonType<List<ConditionalRule>>().SqlTypes[0]).NpgDbType, Is.EqualTo(NpgsqlDbType.Json));
                Assert.That(((NpgsqlType)new JsonbType<List<ConditionalRule>>().SqlTypes[0]).NpgDbType, Is.EqualTo(NpgsqlDbType.Jsonb));
            });
        }
    }
}
