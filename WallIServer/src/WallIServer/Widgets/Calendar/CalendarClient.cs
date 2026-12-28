using System.Text;

namespace WallIServer.Widgets.Calendar;

/// <summary>Fetches calendars from their links.</summary>
public sealed class CalendarClient(IHttpClientFactory http, TimeProvider time) : ICalendarSource
{
    public const string HttpClientName = "calendar";
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>The address that is fetched: <c>webcal</c> only says that it is a calendar.</summary>
    internal static string Address(string link)
    {
        const string webcal = "webcal://";
        return link.StartsWith(webcal, StringComparison.OrdinalIgnoreCase) ? "https://" + link[webcal.Length..] : link;
    }

    public async Task<CalendarData> FetchAsync(string link, CancellationToken ct)
    {
        byte[] file;
        try
        {
            using var client = http.CreateClient(HttpClientName);
            file = await client.GetByteArrayAsync(Address(link), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // HTTP errors, the timeout and too much data
        {
            // Not the exception itself: it could name the address.
            var reason = ex is HttpRequestException { StatusCode: { } status } ? $"HTTP {(int)status}"
                : ex is HttpRequestException web ? web.HttpRequestError.ToString()
                : ex.GetType().Name;
            throw new CalendarException($"The calendar can't be fetched ({reason}).");
        }
        var now = time.GetUtcNow();
        using var reader = new StreamReader(new MemoryStream(file), Encoding.UTF8);
        return new CalendarData(now, CalendarReader.Read(await reader.ReadToEndAsync(ct), now));
    }
}
