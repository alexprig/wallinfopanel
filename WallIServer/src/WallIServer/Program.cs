using WallIServer;
using WallIServer.Boards;
using WallIServer.Endpoints;
using WallIServer.Security;
using WallIServer.Storage;
using WallIServer.Widgets;
using WallIServer.Widgets.Calendar;
using WallIServer.Widgets.Signal;
using WallIServer.Widgets.Weather;

WrongSettings.ExitWithCode();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<WallIServerOptions>()
    .Bind(builder.Configuration.GetSection(WallIServerOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DeviceStore>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton<PictureStore>();
builder.Services.AddSingleton<IParameterSource, ClockParameters>();
builder.Services.AddSingleton<IParameterSource, BoardParameters>();
builder.Services.AddSingleton<ParameterCatalog>();
builder.Services.AddSingleton<WidgetCatalog>();
builder.Services.AddSingleton<WidgetSettingsStore>();
builder.Services.AddSingleton<BoardService>();
builder.Services.AddSingleton<DefaultBoard>();
builder.Services.AddHttpClient(OpenMeteoClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<IWeatherSource, OpenMeteoClient>();
builder.Services.AddSingleton<WeatherCache>();
builder.Services.AddSingleton<IWidget, WeatherWidget>();
builder.Services.AddHostedService<WeatherRefresher>();
builder.Services.AddHttpClient(CalendarClient.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    client.MaxResponseContentBufferSize = CalendarClient.MaxBytes;
}).RemoveAllLoggers(); // they would log the link, which gives access to the calendar
builder.Services.AddSingleton<ICalendarSource, CalendarClient>();
builder.Services.AddSingleton<CalendarCache>();
builder.Services.AddSingleton<IWidget, CalendarWidget>();
builder.Services.AddHostedService<CalendarRefresher>();
builder.Services.AddSingleton<IWidget, SignalWidget>();
builder.Services.AddSingleton<AdminApiKeyFilter>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Configuration[ListenAddress.ConfigKey] is { } url && ListenAddress.Problem(url) is { } problem)
{
    throw new WrongSettingException(problem);
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi(); // /openapi/v1.json
}

// Setup page: /setup/ → wwwroot/setup/index.html
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Browsers ask every time (304 if unchanged), so an upgrade never mixes old and new scripts.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});
app.MapGet("/", () => Results.Redirect("/setup/")).ExcludeFromDescription();

app.MapPanelEndpoint();
app.MapServerInfoEndpoint();
app.MapAdminEndpoints();
app.MapBoardEndpoints();
app.MapWidgetEndpoints();

app.Run();

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
