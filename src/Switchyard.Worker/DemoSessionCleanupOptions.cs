namespace Switchyard.Worker;

public sealed record DemoSessionCleanupOptions
{
    public DemoSessionCleanupOptions(int batchSize, TimeSpan pollInterval)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        if (pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pollInterval),
                "Demo session cleanup poll interval must be positive.");
        }

        BatchSize = batchSize;
        PollInterval = pollInterval;
    }

    public int BatchSize { get; }

    public TimeSpan PollInterval { get; }
}
