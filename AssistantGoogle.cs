using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TapTapCat;

internal sealed record GoogleConnection(string ClientId, string ClientSecret, string RefreshToken, string Scope);
internal sealed record CalendarEvent(string Title, string Start, string End, string? Link);

internal sealed class AssistantGoogle(HttpClient http, AssistantStore store)
{
    private const string CalendarScope = "https://www.googleapis.com/auth/calendar.events.owned";
    private const string MailScope = "https://www.googleapis.com/auth/gmail.send";
    private const string Events = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
    private const string Token = "https://oauth2.googleapis.com/token";
    private GoogleConnection? Connection => store.ReadSetting<GoogleConnection?>("google", null, secret: true);
    internal bool IsConnected => Connection is not null;
    internal bool HasCalendar => HasScope(CalendarScope);
    internal bool HasMail => HasScope(MailScope);
    internal string? ConnectionStamp => Connection is { } connection
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connection.RefreshToken))) : null;

    private bool HasScope(string scope) => Connection?.Scope.Split(' ').Contains(scope, StringComparer.Ordinal) == true;

    internal async Task ConnectAsync(string jsonFile, CancellationToken cancellation)
    {
        using var configuration = JsonDocument.Parse(await File.ReadAllTextAsync(jsonFile, cancellation));
        if (!configuration.RootElement.TryGetProperty("installed", out var installed))
            throw new ArgumentException("Выбери JSON для OAuth-клиента типа Desktop app.");
        string id = installed.GetProperty("client_id").GetString()!;
        string secret = installed.GetProperty("client_secret").GetString()!;
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret))
            throw new ArgumentException("В настройках OAuth отсутствуют данные клиента.");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
        string state = Base64Url(RandomNumberGenerator.GetBytes(32));
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string authorization = "https://accounts.google.com/o/oauth2/v2/auth?" + Query(new()
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = $"{CalendarScope} {MailScope}", ["access_type"] = "offline", ["prompt"] = "consent",
            ["state"] = state, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
        });
        Process.Start(new ProcessStartInfo(authorization) { UseShellExecute = true });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        string code = await ReceiveCodeAsync(listener, state, deadline.Token);
        using var token = await ExchangeAsync(new()
        {
            ["client_id"] = id, ["client_secret"] = secret, ["redirect_uri"] = redirect,
            ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier
        }, cancellation);
        if (!token.RootElement.TryGetProperty("refresh_token", out var refresh))
            throw new InvalidOperationException("Google не выдал токен для постоянного подключения.");
        string scope = token.RootElement.GetProperty("scope").GetString() ?? "";
        store.WriteSetting("google", new GoogleConnection(id, secret, refresh.GetString()!, scope), secret: true);
    }

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, string state, CancellationToken cancellation)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellation);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string[] request = (await reader.ReadLineAsync(cancellation) ?? "").Split(' ');
            var parameters = request.Length == 3 && request[0] == "GET" && request[1].StartsWith("/callback?", StringComparison.Ordinal)
                ? System.Web.HttpUtility.ParseQueryString(request[1].Split('?', 2)[1]) : null;
            bool matches = parameters?["state"] == state;
            string message = matches ? "Return to Tap Tap Cat." : "Invalid callback.";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {(matches ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/plain\r\nContent-Length: {message.Length}\r\nConnection: close\r\n\r\n{message}"), cancellation);
            if (matches)
                return parameters!["code"] ?? throw new InvalidOperationException("Доступ к Google не предоставлен.");
        }
    }

    internal async Task DisconnectAsync(CancellationToken cancellation)
    {
        if (Connection is { } connection)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = connection.RefreshToken });
            using var response = await http.PostAsync("https://oauth2.googleapis.com/revoke", form, cancellation);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.BadRequest)
                throw new InvalidOperationException("Не удалось отозвать доступ Google. Повтори попытку.");
        }
        store.WriteSetting<GoogleConnection?>("google", null, secret: true);
    }

    internal async Task<List<CalendarEvent>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        string query = Query(new()
        {
            ["timeMin"] = from.ToString("O"), ["timeMax"] = to.ToString("O"), ["singleEvents"] = "true",
            ["orderBy"] = "startTime", ["maxResults"] = "50"
        });
        using var result = await SendAsync(HttpMethod.Get, Events + "?" + query, CalendarScope, null, cancellation);
        var events = new List<CalendarEvent>();
        foreach (var item in result.RootElement.GetProperty("items").EnumerateArray())
        {
            string? link = Text(item, "hangoutLink") ?? Text(item, "htmlLink");
            if (!IsGoogleLink(link))
                link = null;
            events.Add(new(Text(item, "summary") ?? "Без названия", EventTime(item, "start"), EventTime(item, "end"), link));
        }
        return events;
    }

    internal async Task<string> CreateAsync(string title, DateTimeOffset start, DateTimeOffset end,
        string[] attendees, CancellationToken cancellation)
    {
        using var result = await SendAsync(HttpMethod.Post, Events + "?sendUpdates=all", CalendarScope, new
        {
            summary = title,
            start = new { dateTime = start.ToString("O") },
            end = new { dateTime = end.ToString("O") },
            attendees = attendees.Select(email => new { email }).ToArray()
        }, cancellation);
        return Text(result.RootElement, "htmlLink") ?? "";
    }

    internal async Task<string> SendMailAsync(string[] addresses, string subject, string body, CancellationToken cancellation)
    {
        string mime = $"To: {string.Join(", ", addresses)}\r\n" +
            $"Subject: =?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(subject))}?=\r\n" +
            "MIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(body), Base64FormattingOptions.InsertLineBreaks);
        using var result = await SendAsync(HttpMethod.Post, "https://gmail.googleapis.com/gmail/v1/users/me/messages/send",
            MailScope, new { raw = Base64Url(Encoding.UTF8.GetBytes(mime)) }, cancellation);
        return result.RootElement.GetProperty("id").GetString()!;
    }

    internal static string[] ParseAddresses(string input)
    {
        var addresses = input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (addresses.Length > 20 || addresses.Any(email => email.Contains('\r') || email.Contains('\n') ||
            !MailAddress.TryCreate(email, out var address) || address.Address != email))
            throw new ArgumentException("Укажи до 20 адресов электронной почты через запятую.");
        return addresses;
    }

    internal static bool IsGoogleLink(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && (uri.Host is "meet.google.com" or "calendar.google.com" ||
            (uri.Host == "www.google.com" && uri.AbsolutePath.StartsWith("/calendar/", StringComparison.Ordinal)));

    private async Task<JsonDocument> SendAsync(HttpMethod method, string uri, string scope, object? body, CancellationToken cancellation)
    {
        var connection = Connection;
        if (connection is null || !HasScope(scope))
            throw new InvalidOperationException("Подключи Google и предоставь нужное разрешение.");
        using var token = await ExchangeAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = connection.ClientId,
            ["client_secret"] = connection.ClientSecret, ["refresh_token"] = connection.RefreshToken
        }, cancellation);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("access_token").GetString());
        if (body is not null)
            request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, cancellation);
            if ((int)response.StatusCode >= 500 && method == HttpMethod.Post)
                throw new ExternalActionUncertainException();
            return await ReadAsync(response, cancellation);
        }
        catch (Exception error) when (method == HttpMethod.Post &&
            error is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            throw new ExternalActionUncertainException();
        }
    }

    private async Task<JsonDocument> ExchangeAsync(Dictionary<string, string> parameters, CancellationToken cancellation)
    {
        using var form = new FormUrlEncodedContent(parameters);
        using var response = await http.PostAsync(Token, form, cancellation);
        return await ReadAsync(response, cancellation);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google вернул HTTP {(int)response.StatusCode}. Проверь доступ в настройках.");
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation);
    }
    private static string EventTime(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? Text(value, "dateTime") ?? Text(value, "date") ?? "" : "";
    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() : null;
    private static string Query(Dictionary<string, string> values) =>
        string.Join("&", values.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class ExternalActionUncertainException : Exception;
