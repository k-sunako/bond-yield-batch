using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace BondYieldBatch.Diagnostics;

/// <summary>
/// Optional OpenTelemetry export plus always-on, low-overhead stage timing for
/// this one-shot learning batch.
/// </summary>
public static class BatchTelemetry
{
    public const string ActivitySourceName = "BondYieldBatch";
    public const string MeterName = "BondYieldBatch";

    private static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");
    private static readonly Meter Meter = new(MeterName, "1.0.0");
    private static readonly Histogram<double> StageDuration = Meter.CreateHistogram<double>(
        "bond_yield.batch.stage.duration",
        unit: "ms",
        description: "Wall-clock duration of a batch processing stage.");
    private static readonly Counter<long> RequestOutcomes = Meter.CreateCounter<long>(
        "bond_yield.batch.requests",
        unit: "{request}",
        description: "Number of yield requests completed or failed by the batch.");
    private static readonly ConcurrentDictionary<string, ConcurrentBag<double>> Samples = new();

    /// <summary>
    /// Configures OTLP export only when the standard endpoint environment variable
    /// is present. Stage timings remain available in the console either way.
    /// </summary>
    public static IDisposable? ConfigureOpenTelemetry()
    {
        var endpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            Console.Error.WriteLine(
                "OpenTelemetry export is disabled; set OTEL_EXPORTER_OTLP_ENDPOINT to enable OTLP export.");
            return null;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)
            || (!string.Equals(endpointUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(endpointUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "OTEL_EXPORTER_OTLP_ENDPOINT must be an absolute HTTP or HTTPS URL.");
        }

        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME");
        if (string.IsNullOrWhiteSpace(serviceName))
            serviceName = "bond-yield-batch";

        var resource = ResourceBuilder.CreateDefault().AddService(serviceName);
        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(ActivitySourceName)
            .AddNpgsql()
            .AddOtlpExporter(options => options.Endpoint = endpointUri)
            .Build();

        try
        {
            var meterProvider = Sdk.CreateMeterProviderBuilder()
                .SetResourceBuilder(resource)
                .AddMeter(MeterName)
                .AddNpgsqlInstrumentation()
                .AddOtlpExporter(options => options.Endpoint = endpointUri)
                .Build();

            Console.Error.WriteLine(
                $"OpenTelemetry OTLP export is enabled for service '{serviceName}'.");
            return new OpenTelemetryProviders(tracerProvider, meterProvider);
        }
        catch
        {
            tracerProvider.Dispose();
            throw;
        }
    }

    public static MeasurementScope Measure(string stage) =>
        new(stage, ActivitySource.StartActivity(stage, ActivityKind.Internal));

    public static void RecordRequestOutcome(string outcome)
    {
        var tags = new TagList { { "outcome", outcome } };
        RequestOutcomes.Add(1, tags);
    }

    public static void PrintSummary(TextWriter? writer = null)
    {
        writer ??= Console.Out;
        writer.WriteLine(
            "Timing summary (application wall-clock; nested stage timings overlap):");

        foreach (var (stage, values) in Samples.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var sorted = values.ToArray();
            if (sorted.Length == 0)
                continue;

            Array.Sort(sorted);
            var totalMilliseconds = sorted.Sum();
            var p50Milliseconds = Percentile(sorted, 0.50);
            var p95Milliseconds = Percentile(sorted, 0.95);
            var maximumMilliseconds = sorted[^1];
            writer.WriteLine(FormattableString.Invariant(
                $"timing stage={stage} count={sorted.Length} total_ms={totalMilliseconds:F3} p50_ms={p50Milliseconds:F3} p95_ms={p95Milliseconds:F3} max_ms={maximumMilliseconds:F3}"));
        }
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
    {
        var index = (int)Math.Ceiling(percentile * sortedValues.Count) - 1;
        return sortedValues[Math.Clamp(index, 0, sortedValues.Count - 1)];
    }

    public sealed class MeasurementScope : IDisposable
    {
        private readonly string _stage;
        private readonly Activity? _activity;
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private string? _outcome;
        private int _disposed;

        internal MeasurementScope(string stage, Activity? activity)
        {
            _stage = stage;
            _activity = activity;
        }

        public void SetOutcome(string outcome)
        {
            _outcome = outcome;
            _activity?.SetTag("outcome", outcome);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            var elapsedMilliseconds = Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;
            var tags = new TagList { { "stage", _stage } };
            if (_outcome is not null)
                tags.Add("outcome", _outcome);

            StageDuration.Record(elapsedMilliseconds, tags);
            Samples.GetOrAdd(_stage, static _ => new ConcurrentBag<double>())
                .Add(elapsedMilliseconds);
            _activity?.SetTag("duration_ms", elapsedMilliseconds);
            _activity?.Stop();
        }
    }

    private sealed class OpenTelemetryProviders(
        TracerProvider tracerProvider,
        MeterProvider meterProvider) : IDisposable
    {
        public void Dispose()
        {
            meterProvider.Dispose();
            tracerProvider.Dispose();
        }
    }
}
