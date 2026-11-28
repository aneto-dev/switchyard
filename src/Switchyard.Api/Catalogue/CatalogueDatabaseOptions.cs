namespace Switchyard.Api.Catalogue;

public sealed class CatalogueDatabaseOptions
{
    public const string ConnectionStringName = "Catalogue";

    public string ConnectionString { get; set; } = string.Empty;
}
