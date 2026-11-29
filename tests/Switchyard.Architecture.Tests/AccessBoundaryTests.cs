using System.Reflection;
using Switchyard.Access.Application.DemoSessions;
using Switchyard.Access.Infrastructure.Persistence;
using Xunit;

namespace Switchyard.Architecture.Tests;

public sealed class AccessBoundaryTests
{
    private static readonly string[] OtherContexts =
    [
        "Switchyard.Ordering",
        "Switchyard.Inventory",
        "Switchyard.Payments",
        "Switchyard.Fulfilment",
        "Switchyard.Returns",
        "Switchyard.Catalogue"
    ];

    [Fact]
    public void AccessApplicationDoesNotReferenceInfrastructureFrameworksOrOtherContexts()
    {
        AssertDoesNotReference(
            typeof(DemoSessionService).Assembly,
            [
                "Microsoft.AspNetCore",
                "Microsoft.EntityFrameworkCore",
                "Npgsql",
                "Switchyard.Api",
                "Switchyard.Access.Infrastructure",
                .. OtherContexts
            ]);
    }

    [Fact]
    public void AccessInfrastructureReferencesApplicationButNotApiOrOtherContexts()
    {
        var assembly = typeof(AccessDbContext).Assembly;

        Assert.Contains("Switchyard.Access.Application", GetReferenceNames(assembly));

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
