using System.Text.Json.Serialization;
using Kuebiko.Api;
using Kuebiko.Api.Data;
using Kuebiko.Api.Detection;
using Kuebiko.Api.Ingestion;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddObservability();
builder.Services.Configure<DetectionOptions>(builder.Configuration.GetSection("Detection"));
builder.Services.Configure<MqttOptions>(builder.Configuration.GetSection("Mqtt"));
builder.Services.ConfigureHttpJsonOptions(json =>
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR().AddJsonProtocol(json =>
    json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddDbContextFactory<OperationsContext>((services, database) => database.UseNpgsql(
    services.GetRequiredService<IConfiguration>().GetConnectionString("Operations")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RobotRegistry>();
builder.Services.AddSingleton<Ingestor>();
builder.Services.AddSingleton<OperationsNotifier>();
builder.Services.AddHostedService(services => services.GetRequiredService<OperationsNotifier>());
builder.Services.AddSingleton<MqttWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<MqttWorker>());

var app = builder.Build();
app.MapEndpoints();
app.MapHub<OperationsHub>("/hubs/operations");
app.Run();

public partial class Program;
