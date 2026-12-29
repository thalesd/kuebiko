using System.Diagnostics;
using System.Diagnostics.Metrics;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Kuebiko.Api;

/// <summary>What the API tells about itself, as opposed to about the robots.</summary>
public static class Observability
{
    private const string Name = "Kuebiko.Api";
    private static readonly Meter Meter = new(Name);

    public static readonly ActivitySource Activities = new(Name);

    public static readonly Counter<long> Messages =
        Meter.CreateCounter<long>("kuebiko.messages", description: "MQTT messages by type and result");

    /// <summary>Numbers of headerId that never came. They open no incident.</summary>
    public static readonly Counter<long> LostMessages =
        Meter.CreateCounter<long>("kuebiko.messages.lost", description: "MQTT messages that never arrived, by type");

    public static readonly Histogram<double> DetectionDelay = Meter.CreateHistogram<double>(
        "kuebiko.incident.detection_delay", "s", "Time from the stop to the opening of the incident",
        advice: new() { HistogramBucketBoundaries = [1, 2, 5, 10, 15, 16, 17, 18, 20, 30, 60] });

    /// <summary>Sends everything to the collector in OTEL_EXPORTER_OTLP_ENDPOINT, if there is one.</summary>
    public static void AddObservability(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            return;
        builder.Logging.AddOpenTelemetry(logs => logs.IncludeFormattedMessage = true);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("kuebiko-api"))
            .WithTracing(traces => traces.AddSource(Name).AddAspNetCoreInstrumentation().AddNpgsql())
            .WithMetrics(metrics => metrics.AddMeter(Name).AddAspNetCoreInstrumentation())
            .UseOtlpExporter();
    }
}
