# NHDAL
## Overview

Each unit of work uses a new NH `ISession`. An `ISession` maintains a mandatory first-level cache, also called the persistence context. Within a session, each persistent identity maps to one managed object. When an entity is looked up again by identifier, NHibernate can return that object without another database load. Be aware, though, that even if an entity is persisted, `Query` or `QueryOver` may still generate SQL work (see query and second-level caches to avoid that or consider `Get` api with appropriate/specific mappings).

Stale entities that might have been altered in the database since they were last loaded pose a challenge when moving between sessions, as the new session isn’t aware of prior changes or updates elsewhere.
Key methods related to reattaching detached objects are `Merge` (`MergeAsync` / `MergeManyAsync`):
```
public T Merge<T>(T entity) where T : class
{
    try
    {
        _session.SaveOrUpdate(entity);
        return entity;
    }
    catch (NonUniqueObjectException)
    {
        return _session.Merge(entity);
    }
}
```
This approach handles both new and detached entities effectively:
- For entities not in the session, `SaveOrUpdate` attaches them and returns the input entity.
- If the session already contains an entity with the same identifier, `Merge` copies the detached state to the persistent instance and returns that instance.

Always use the entity returned by `Merge` (and the corresponding async or many-item method) as the working instance. This is especially important for JSON values, whose merge operation reuses the detached value reference.

This is sufficient for a “last write wins” strategy. For optimistic concurrency control, configure version-based locking in your mappings with `OptimisticLock(OptimisticLockMode.Version)`.

## JSON user types

`NHDAL.Json.JsonType<T>`/`JsonbType<T>` maps a CLR reference type to a PostgreSQL `json`/`jsonb` column. 

JSON values are mutable. NHibernate snapshots them by serializing and deserializing the complete value, and compares their serialized content to detect changes made in place. The second-level cache also stores a serialized representation and reconstructs a separate value. During merge, the type reuses the source value reference to avoid another full copy, so be aware.

A null reference is stored as SQL `NULL`; an empty collection is stored as an empty JSON array (`[]`). Snapshots and comparisons serialize the whole value, so their cost grows with the payload.

## EAV example

`NHDAL/EAV` contains the EAV catalog, PostgreSQL mappings, materialized records, and context API. The public entry point is `NHDAL.EAV.EavMaterializationContext`, constructed with one `IUnitOfWork` and a project ID. Use `Load`, `Fetch`, `FetchMany`, and recursive `Save` within that context; commit and rollback remain the unit of work's responsibility. Persisted EAV types are in `NHDAL.EAV.Entities`.

An `Entity` defines a possible type of domain and may inherit from another type. An `Attribute` defines a named scalar value or a target entity type for a reference. An `EntityAttribute` associates an attribute with an entity type and controls allowance, cardinality, and conditional rules. `EntityRecord` is a project-scoped instance/source of aggregation root: scalar values are stored in the `attribute_map` JSONB document, and references are stored as attribute and record IDs in `relation_map` JSONB.

Solid arrows show relational foreign keys. Dotted arrows show identifiers or codes carried inside JSONB documents rather than foreign keys.

```mermaid
flowchart LR
    Entity[entities]
    Attribute[attributes]
    EntityAttribute[entity_attributes]
    EntityRecord[entity_records]

    Entity -->|parent_entity_id, optional| Entity
    Entity -->|entity_id| EntityAttribute
    Attribute -->|attribute_id| EntityAttribute
    Entity -->|entity_id| EntityRecord
    Attribute -->|target_entity_id, optional| Entity
    EntityAttribute -.->|conditional_rules JSONB uses attribute names| Attribute
    EntityRecord -.->|relation_map JSONB stores related record IDs| EntityRecord
```

TODO: write something about optimistic concurrency, “application transaction” (Chapter 12 from official documentation) and re-parenting problems.
