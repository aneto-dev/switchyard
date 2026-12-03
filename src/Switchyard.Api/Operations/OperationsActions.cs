namespace Switchyard.Api.Operations;

// Shared by the operations action endpoints. The operator supplies a fresh action ID per click, and
// each endpoint turns it into the ID of what the action creates, so a repeated click replays
// instead of acting twice.
public sealed record OperationsActionRequest(Guid ActionId);

public sealed record OperationsActionResponse(bool Replayed);

public sealed record OperationsActionRejectedResponse(string Reason);
