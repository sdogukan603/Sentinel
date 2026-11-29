using Sentinel.Worker.Processing;
using Microsoft.EntityFrameworkCore;
using Sentinel.Core.Interfaces;
using Sentinel.Core.Services;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Repositories;
using Sentinel.Worker;
using Sentinel.Worker.Executors;

var builder = Host.CreateApplicationBuilder(args);

var connectionString =
    builder.Configuration["SENTINEL_DB_CONNECTION"]
    ?? throw new InvalidOperationException(
        "SENTINEL_DB_CONNECTION is not configured.");

builder.Services.AddDbContext<SentinelDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddScoped<IJobRepository, PostgresJobRepository>();
builder.Services.AddScoped<JobService>();

builder.Services.AddScoped<IJobExecutor, SimulatedJobExecutor>();

builder.Logging.AddFilter(
    "Microsoft.EntityFrameworkCore.Database.Command",
    LogLevel.Warning);

//JobProcessor kalýcý mutable state taþýmadýðý ve baðýmsýz dependency scope'larý oluþturduðu için singleton olarak kaydedilebilir.
//Sakýn scoped JobService veya SentinelDbContext'i doðrudan Singleton içerisine enjekte edip dependency lifetime mekanizmasýnýn anasýný sikme.
//Scoped baðýmlýlýklar IServicedScopeFactory üzerinden ihtiyaç duyulduklarý anda çözümlenmelidir.
builder.Services.AddSingleton<JobProcessor>();

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
