using KycDemo.Components;
using KycDemo.Signup;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents();

//builder.Services.AddHttpClient("provider", c => c.BaseAddress = new Uri("http://localhost:5015"));

// The Signup page runs on the server first, so the server also needs an HttpClient
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri("http://localhost:5015") });

builder.Services.AddSingleton<SignupQueue>();       // one shared publisher
builder.Services.AddSingleton<OperationStore>();    // one shared list of operations (in memory)
builder.Services.AddSingleton<ReplyWaiter>();       // requests waiting for their reply
builder.Services.AddHostedService<SignupWorker>();  // start the worker with the app
builder.Services.AddHostedService<ReplyConsumer>(); // read replies from signup-replies

builder.Services.AddSignalR();

// The database: EF Core + SQL Server, using the "KycDb" connection string
builder.Services.AddDbContextFactory<KycDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("KycDb")));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(KycDemo.Client._Imports).Assembly);

app.MapDemoEndpoints();

app.MapHub<SignupHub>("/hubs/signup");

app.Run();
