using NHibernate;
using NHibernate.Engine;
using NHibernate.SqlTypes;
using NHibernate.UserTypes;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Data;
using System.Data.Common;
using System.Text.Json;

namespace NHDAL.Json
{
    /// <summary>
    /// Maps a CLR DTO to a PostgreSQL JSON value using an NHibernate user type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each value is stored as one JSON document. Collections such as the EAV attribute and rule
    /// sets remain JSON arrays in their existing JSONB columns; adding or removing items does not
    /// require a relational schema change.
    /// </para>
    /// <para>
    /// The mapped values are mutable. <see cref="IsMutable"/> and <see cref="DeepCopy(object?)"/>
    /// let NHibernate retain a pre-change snapshot and detect in-place additions, removals, and edits.
    /// </para>
    /// <para>
    /// During merge, <see cref="Replace(object, object, object)"/> reuses the detached JSON value
    /// reference to avoid another full serialization and deserialization. Use the entity returned
    /// by <c>UnitOfWork.Merge</c> as the working entity, following NHibernate's merge lifecycle.
    /// </para>
    /// </remarks>
    public class JsonType<T> : IUserType where T : class
    {
        public virtual SqlType[] SqlTypes => new[] {
            new NpgsqlType(DbType.Object, NpgsqlDbType.Json)
        };

        public Type ReturnedType => typeof(T);

        /// <summary>Gets whether mapped JSON values can be modified in place.</summary>
        /// <remarks>Must remain true for EAV collections so NHibernate detects in-place changes.</remarks>
        public bool IsMutable => true;

        // Second-level cache representation is a JSON string, reconstructed as a fresh DTO.
        public object Assemble(object cached, object owner)
        {
            if (cached is null)
                return null!;

            return cached is string serialized
                ? JsonSerializer.Deserialize<T>(serialized)!
                : DeepCopy(cached)!;
        }

        /// <summary>Creates an independent snapshot of a mapped JSON value.</summary>
        /// <remarks>Copy cost scales with the full payload size and allocates a second object graph.</remarks>
        public object? DeepCopy(object? value)
        {
            if (value is not T source)
                return null;

            // Snapshot cost is proportional to the full JSON payload and allocates a second object graph.
            return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(source));
        }

        // Keep cache values independent of the mutable DTO graph.
        public object Disassemble(object value)
        {
            return JsonSerializer.Serialize((T)value);
        }

        public new bool Equals(object? x, object? y)
        {
            if (ReferenceEquals(x, y))
                return true;
            if (x is null || y is null)
                return false;

            return JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);
        }

        public int GetHashCode(object? x)
        {
            if (x is null)
                return 0;

            return JsonSerializer.Serialize(x).GetHashCode();
        }

        public object? NullSafeGet(DbDataReader rs, string[] names, ISessionImplementor session, object owner)
        {
            var value = NHibernateUtil.String.NullSafeGet(rs, names[0], session, owner) as string;
            if (!string.IsNullOrEmpty(value))
                return JsonSerializer.Deserialize<T>(value);

            return null;
        }

        public virtual void NullSafeSet(DbCommand cmd, object? value, int index, ISessionImplementor session)
        {
            var parameter = (NpgsqlParameter)cmd.Parameters[index];
            if (SqlTypes[0] is NpgsqlType type)
                parameter.NpgsqlDbType = type.NpgDbType;

            parameter.Value = value is null
                ? DBNull.Value
                : JsonSerializer.Serialize((T)value);
        }

        /// <summary>
        /// Provides the source value when NHibernate merges a detached entity.
        /// </summary>
        /// <remarks>
        /// Reuses the source reference to avoid serializing and deserializing the full JSON payload
        /// during merge. Callers should use the persistent entity returned by the unit of work as
        /// their working instance.
        /// </remarks>
        public object Replace(object original, object target, object owner)
        {
            // Reuse avoids another full-payload serialize/deserialize (O(payload size) time and allocations).
            return original;
        }
    }

    /// <summary>Stores the serialized DTO as one JSON document and binds it as PostgreSQL jsonb.</summary>
    public class JsonbType<T> : JsonType<T> where T : class
    {
        public override SqlType[] SqlTypes => new SqlType[] {
            new NpgsqlType(DbType.Binary, NpgsqlDbType.Jsonb)
        };
    }
}
