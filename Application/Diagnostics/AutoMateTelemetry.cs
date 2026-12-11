using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Application.Diagnostics;

/// <summary>
///     Owns the stable OpenTelemetry source names emitted by AutoMate deployment workflows.
/// </summary>
public static class AutoMateTelemetry
{
    /// <summary>Activity source for security-sensitive request outcomes.</summary>
    public static readonly ActivitySource Security = new("AutoMate.Security");

    /// <summary>Activity source for deployment collection, redaction, and terminal delivery.</summary>
    public static readonly ActivitySource Deployments = new("AutoMate.Deployments");

    /// <summary>Meter for security-sensitive request outcomes.</summary>
    public static readonly Meter SecurityMeter = new("AutoMate.Security");

    /// <summary>Meter for deployment collection and delivery health.</summary>
    public static readonly Meter DeploymentMeter = new("AutoMate.Deployments");

    /// <summary>Current count of admitted deployment operations awaiting execution.</summary>
    public static readonly UpDownCounter<long> DeploymentJobsQueued = DeploymentMeter.CreateUpDownCounter<long>(
        "automate.deployment.jobs.queued");

    /// <summary>Current count of executing deployment operations.</summary>
    public static readonly UpDownCounter<long> DeploymentJobsActive = DeploymentMeter.CreateUpDownCounter<long>(
        "automate.deployment.jobs.active");

    /// <summary>Count of admitted operations whose execution started.</summary>
    public static readonly Counter<long> DeploymentJobsStarted = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.jobs.started");

    /// <summary>Count of operations that completed successfully.</summary>
    public static readonly Counter<long> DeploymentJobsCompleted = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.jobs.completed");

    /// <summary>Count of operations that finished without success.</summary>
    public static readonly Counter<long> DeploymentJobsFailed = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.jobs.failed");

    /// <summary>Time spent queued before execution, in milliseconds, by finite scheduler lane.</summary>
    public static readonly Histogram<double> DeploymentQueueWait = DeploymentMeter.CreateHistogram<double>(
        "automate.deployment.jobs.queue_wait", "ms");

    /// <summary>Number of requests rejected by the global rate limiter.</summary>
    public static readonly Counter<long> RateLimitRejections = SecurityMeter.CreateCounter<long>(
        "automate.security.rate_limit.rejections");

    /// <summary>Number of diagnostics accepted by the bounded pipeline.</summary>
    public static readonly Counter<long> EventsReceived =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.received");

    /// <summary>Number of diagnostics delivered to a terminal transport.</summary>
    public static readonly Counter<long> EventsDelivered =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.delivered");

    /// <summary>Number of diagnostics rejected because the bounded pipeline was full.</summary>
    public static readonly Counter<long> EventsDropped =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.dropped");

    /// <summary>Number of values changed by diagnostic redaction.</summary>
    public static readonly Counter<long> ValuesRedacted =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.redacted");

    /// <summary>Number of terminal delivery failures.</summary>
    public static readonly Counter<long> DeliveryFailures =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.delivery_failures");

    /// <summary>Number of redacted diagnostics persisted for bounded replay and context construction.</summary>
    public static readonly Counter<long> EventsPersisted =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.persisted");

    /// <summary>Number of diagnostic persistence failures isolated from collection and delivery.</summary>
    public static readonly Counter<long> PersistenceFailures =
        DeploymentMeter.CreateCounter<long>("automate.deployment.diagnostics.persistence_failures");

    /// <summary>Duration of redaction and bounded diagnostic ingestion.</summary>
    public static readonly Histogram<double> IngestDuration = DeploymentMeter.CreateHistogram<double>(
        "automate.deployment.diagnostics.ingest.duration", "ms");

    /// <summary>Duration of persistence and terminal sink operations.</summary>
    public static readonly Histogram<double> SinkDuration = DeploymentMeter.CreateHistogram<double>(
        "automate.deployment.diagnostics.sink.duration", "ms");

    /// <summary>Number of redacted events waiting in the bounded dispatcher queue.</summary>
    public static readonly UpDownCounter<long> DiagnosticQueueDepth = DeploymentMeter.CreateUpDownCounter<long>(
        "automate.deployment.diagnostics.queue.depth");

    /// <summary>
    ///     Provider log age at ingestion; measures delivery freshness without source identifiers as
    ///     labels.
    /// </summary>
    public static readonly Histogram<double> DiagnosticCursorLag = DeploymentMeter.CreateHistogram<double>(
        "automate.deployment.diagnostics.cursor.lag", "s");

    /// <summary>Provider observations omitted because their durable checkpoint was already delivered.</summary>
    public static readonly Counter<long> DiagnosticDuplicates = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.diagnostics.duplicates");

    /// <summary>Collector failures grouped only by the finite source taxonomy.</summary>
    public static readonly Counter<long> CollectorErrors = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.collector.errors");

    /// <summary>Collector recovery after a provider query or subscription outage.</summary>
    public static readonly Counter<long> CollectorReconnects = DeploymentMeter.CreateCounter<long>(
        "automate.deployment.collector.reconnects");
}
