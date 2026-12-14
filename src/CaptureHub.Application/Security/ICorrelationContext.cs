namespace CaptureHub.Application.Security;

/// <summary>The ID that ties a request's log lines, Problem Details body and audit events together (the trace ID).</summary>
public interface ICorrelationContext
{
    string Id { get; }
}

public sealed class CorrelationContext : ICorrelationContext
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
}
