using FactoryTraffic.Infrastructure.Persistence;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.State;
using FactoryTraffic.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("FactoryTraffic")
    ?? throw new InvalidOperationException("The FactoryTraffic database connection string is not configured.");

builder.Services.AddDbContextFactory<FactoryTrafficDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddSingleton<JunctionStateMachine>();
builder.Services.AddSingleton<MovementGroupScheduler>();
builder.Services.AddSingleton<JunctionRuntimeStore>();
builder.Services.AddSingleton<IJunctionRuntimeStore>(services =>
    services.GetRequiredService<JunctionRuntimeStore>());
builder.Services.AddScoped<ITelemetryIngestionService, TelemetryIngestionService>();
builder.Services.AddScoped<IJunctionDashboardService, JunctionDashboardService>();
builder.Services.AddScoped<IAuditHistoryService, AuditHistoryService>();
builder.Services.AddSingleton<DelayedControllerAckWorker>();
builder.Services.AddSingleton<IDelayedControllerAckScheduler>(services =>
    services.GetRequiredService<DelayedControllerAckWorker>());
builder.Services.AddHostedService(services =>
    services.GetRequiredService<DelayedControllerAckWorker>());
builder.Services.AddHostedService<JunctionTransitionWorker>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program { }
