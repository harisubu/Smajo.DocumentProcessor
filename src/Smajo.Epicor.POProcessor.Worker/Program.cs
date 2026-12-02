using Smajo.Epicor.POProcessor.Application;
using Smajo.Epicor.POProcessor.Infrastructure;
using Smajo.Epicor.POProcessor.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddApplication(builder.Configuration);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHostedService<DocumentProcessingWorker>();
builder.Services.AddHostedService<IntegrationWorker>();

var host = builder.Build();
host.Run();
