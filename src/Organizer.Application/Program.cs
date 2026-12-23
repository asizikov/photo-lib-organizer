using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Organizer.Application.DependencyInjection;

// EXIF extraction and file timestamp operations still block worker threads.
ThreadPool.SetMinThreads(100, 100);

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddApplication(builder.Configuration);
var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("Starting Photo Organizer");

await host.RunAsync();

logger.LogInformation("Finished Photo Organizer");