using System.Text.RegularExpressions;

namespace Switchyard.Ordering.Domain.Orders;

// Who an order belongs to, as an opaque "scheme:subject" reference such as "demo:<session id>".
// Ordering does not interpret the scheme, so customer sign-in can add its own without a change here.
public sealed partial record OrderOwner
{
    public const int MaxLength = 100;

    public OrderOwner(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new ArgumentException("Owner reference is required.", nameof(reference));
        }

        var trimmed = reference.Trim();

        // Same shape as the ck_orders_owner_reference database constraint.
        if (trimmed.Length > MaxLength || !Shape().IsMatch(trimmed))
        {
            throw new ArgumentException("Owner reference must look like 'scheme:subject'.", nameof(reference));
        }

        Reference = trimmed;
    }

    public string Reference { get; }

    public override string ToString() => Reference;

    [GeneratedRegex(@"^[a-z]+:\S+$")]
    private static partial Regex Shape();
}
