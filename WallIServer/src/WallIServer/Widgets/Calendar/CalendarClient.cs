using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace WallIServer.Widgets.Calendar;

/// <summary>Fetches calendars from their links.</summary>
public sealed class CalendarClient(IHttpClientFactory http, TimeProvider time) : ICalendarSource
{
    public const string HttpClientName = "calendar";
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>
    /// The address that is fetched. <c>webcal</c> only says that it is a calendar, and a link to the web page of
    /// a public Google calendar names the calendar.
    /// </summary>
    internal static string Address(string link)
    {
        const string webcal = "webcal://";
        if (link.StartsWith(webcal, StringComparison.OrdinalIgnoreCase)) return "https://" + link[webcal.Length..];
        return GoogleCalendarId(link) is { } id
            ? $"https://calendar.google.com/calendar/ical/{Uri.EscapeDataString(id)}/public/basic.ics"
            : link;
    }

    /// <summary>The id in <c>…?cid=</c> ("add this calendar", in Base64 or plain) or <c>…/embed?src=</c>, else null.</summary>
    private static string? GoogleCalendarId(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Host != "calendar.google.com") return null;
        var query = QueryHelpers.ParseQuery(uri.Query);
        var id = query.TryGetValue("cid", out var cid) ? cid[0] : query.TryGetValue("src", out var src) ? src[0] : null;
        if (string.IsNullOrEmpty(id)) return null;
        if (id.Contains('@')) return id;
        try { id = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(id.TrimEnd('='))); }
        catch (FormatException) { return null; }
        return id.Contains('@') ? id : null;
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
