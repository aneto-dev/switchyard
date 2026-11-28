using System.Reflection;
using Switchyard.Catalogue.Application.Products;
using Switchyard.Catalogue.Infrastructure.Persistence;
using Xunit;

namespace Switchyard.Architecture.Tests;

public sealed class CatalogueBoundaryTests
{
    private static readonly string[] OtherContexts =
    [
        "Switchyard.Ordering",
        "Switchyard.Inventory",
        "Switchyard.Payments",
        "Switchyard.Fulfilment",
        "Switchyard.Returns"
    ];

    [Fact]
    public void CatalogueApplicationDoesNotReferenceInfrastructureFrameworksOrOtherContexts()
    {
        AssertDoesNotReference(
            typeof(ICatalogueProductQueries).Assembly,
            [
                "Microsoft.AspNetCore",
                "Microsoft.EntityFrameworkCore",
                "Npgsql",
                "Switchyard.Api",
                "Switchyard.Catalogue.Infrastructure",
                .. OtherContexts
            ]);
    }

    [Fact]
    public void CatalogueInfrastructureReferencesApplicationButNotApiOrOtherContexts()
    {
        var assembly = typeof(CatalogueDbContext).Assembly;

        Assert.Contains("Switchyard.Catalogue.Application", GetReferenceNames(assembly));

        AssertDoesNotReference(assembly, ["Microsoft.AspNetCore", "Switchyard.Api", .. OtherContexts]);
    }

    private static void AssertDoesNotReference(Assembly assembly, string[] forbiddenPrefixes)
    {
        var references = GetReferenceNames(assembly);

        foreach (var forbiddenPrefix in forbiddenPrefixes)
        {
            Assert.DoesNotContain(
                references,
                reference => reference.StartsWith(forbiddenPrefix, StringComparison.Ordinal));
        }
    }

    private static string[] GetReferenceNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name)
                .Where(name => name is not null)
                .Cast<string>()
                .ToArray();
}
