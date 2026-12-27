using System.Diagnostics;
using OpenTelemetry.Trace;

namespace Switchyard.Observability;

// Keeps every trace that starts with real work. A database call with no parent is a Worker polling an
// empty queue, which would otherwise bury the useful traces.
public sealed class RootSpanSampler : Sampler
{
    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
        new(samplingParameters.Kind == ActivityKind.Client
            ? SamplingDecision.Drop
            : SamplingDecision.RecordAndSample);
}
