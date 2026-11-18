using Ecom.API.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.AddObservability();
builder.AddApiLayer();
builder.Services.AddPersistence(builder.Configuration, builder.Environment);
builder.Services.AddIdentityAndAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddApplicationServices(builder.Configuration);
builder.Services.AddBackgroundWorkers(builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseEcomPipeline();
app.MapEcomEndpoints();
await app.InitializeDatabaseAsync();

await app.RunAsync();

public partial class Program;
