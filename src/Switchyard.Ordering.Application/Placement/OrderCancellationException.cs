namespace Switchyard.Ordering.Application.Placement;

public sealed class OrderCancellationException : Exception
{
    public OrderCancellationException(string message)
        : base(message)
    {
    }
}
