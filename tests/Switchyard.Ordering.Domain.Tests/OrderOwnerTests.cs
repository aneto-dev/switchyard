using Switchyard.Ordering.Domain.Orders;
using Xunit;

namespace Switchyard.Ordering.Domain.Tests;

public sealed class OrderOwnerTests
{
    [Theory]
    [InlineData("demo:3f2c1d0e-9b8a-4c7d-8e6f-5a4b3c2d1e0f")]
    [InlineData("entra:00000000-0000-0000-0000-000000000001")]
    [InlineData("  demo:abc  ")]
    public void AcceptsSchemeAndSubject(string reference)
    {
        Assert.Equal(reference.Trim(), new OrderOwner(reference).Reference);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-scheme")]
    [InlineData(":subject")]
    [InlineData("demo:")]
    [InlineData("Demo:abc")]
    [InlineData("demo:has space")]
    public void RejectsReferencesWithoutALowercaseSchemeAndSubject(string reference)
    {
        Assert.Throws<ArgumentException>(() => new OrderOwner(reference));
    }

    [Fact]
    public void RejectsOverlongReferences()
    {
        Assert.Throws<ArgumentException>(() => new OrderOwner("demo:" + new string('a', OrderOwner.MaxLength)));
    }
}
