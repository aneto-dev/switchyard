namespace Switchyard.Api.Access;

public sealed class AccessDatabaseOptions
{
    public const string ConnectionStringName = "Access";

    public string ConnectionString { get; set; } = string.Empty;
}
