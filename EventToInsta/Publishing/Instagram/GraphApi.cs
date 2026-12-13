using System.Text.Json;

namespace EventToInsta.Publishing.Instagram;

internal static class GraphApi
{
    private const int MaxChars = 300;

    /// <summary>Fehlermeldung aus <c>{"error": {"message": …, "code": …}}</c>, sonst der gekürzte Text.</summary>
    public static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object)
            {
                var message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
                var code = error.TryGetProperty("code", out var c) ? c.ToString() : null;
                return code is null ? message ?? Shorten(body) : $"{message} (Code {code})";
            }
        }
        catch (JsonException)
        {
        }
        return Shorten(body);
    }

    private static string Shorten(string body) => body.Length > MaxChars ? body[..MaxChars] + "..." : body;
}
