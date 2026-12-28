using System.Net;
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
            throw new CalendarException(Reason(ex, link)); // not the exception itself: it could name the address
        }
        var now = time.GetUtcNow();
        using var reader = new StreamReader(new MemoryStream(file), Encoding.UTF8);
        return new CalendarData(now, CalendarReader.Read(await reader.ReadToEndAsync(ct), now));
    }

    private static string Reason(Exception ex, string link) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } when GoogleCalendarId(link) is not null =>
            "Google can't find it (HTTP 404). If the calendar is private, use its secret address in iCal format, from the calendar's settings.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "There is no calendar at this address (HTTP 404).",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } web =>
            $"The calendar isn't shared with everyone who has the link (HTTP {(int)web.StatusCode!}).",
        HttpRequestException { StatusCode: { } status } => $"The calendar's server answered with an error (HTTP {(int)status}).",
        HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } =>
            $"The calendar is larger than {MaxBytes / (1024 * 1024)} MB.",
        HttpRequestException web => $"The calendar's server can't be reached ({web.HttpRequestError}).",
        OperationCanceledException => "The calendar's server didn't answer in time.",
        _ => $"The calendar can't be fetched ({ex.GetType().Name}).",
    };
}
