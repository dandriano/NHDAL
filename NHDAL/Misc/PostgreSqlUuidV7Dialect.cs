using NHibernate.Dialect;

namespace NHDAL.Misc;

public sealed class PostgreSqlUuidV7Dialect : PostgreSQL83Dialect
{
    public override string SelectGUIDString => "select uuidv7()";
}
