using System;

namespace NHDAL;
public class UnitOfWorkFactoryOptions : IEquatable<UnitOfWorkFactoryOptions>
{
    public string Secret { get; set; } = string.Empty;
    public string Username { get; set; } = "postgres";
    public string Host { get; set; } = "127.0.0.1";
    public string Port { get; set; } = "5432";
    public string Database { get; set; } = "test";
    public string AssemblyName { get; set; } = string.Empty;
    public string ApplicationName { get; set; } = string.Empty;

    public bool Equals(UnitOfWorkFactoryOptions? other)
    {
        if (other is null)
            return false;

        return Secret == other.Secret
                && Username == other.Username
                && Host == other.Host
                && Port == other.Port
                && Database == other.Database
                && AssemblyName == other.AssemblyName
                && ApplicationName == other.ApplicationName;
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as UnitOfWorkFactoryOptions);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Secret, Username, Host, Port, Database, AssemblyName); // , ApplicationName);
    }
}