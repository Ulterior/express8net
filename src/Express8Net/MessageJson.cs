// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Globalization;
using System.Text;

namespace Express8Net;

/// <summary>Messages as JSON objects on one line, as the decoder program prints them with --json.</summary>
public static class MessageJson
{
    /// <summary>Makes the JSON object of a message.</summary>
    /// <param name="message">What was decoded.</param>
    /// <param name="file">Name of the recording, or null to leave it out.</param>
    /// <param name="index">Number of the message, or null to leave it out.</param>
    /// <param name="countries">To add who sends the message, or null.</param>
    public static string Create(Ft8Message message, string? file = null, int? index = null, Countries? countries = null)
    {
        var json = new StringBuilder("{");
        if (file is not null) json.Append($"\"file\": {Quoted(file)}, ");
        if (index is not null) json.Append(CultureInfo.InvariantCulture, $"\"index\": {index}, ");
        json.Append(CultureInfo.InvariantCulture, $"\"message\": {Quoted(message.Text)}, \"snr\": {message.Snr}, \"dt\": {Fixed(message.TimeOffset, 1)}, ");
        json.Append($"\"freq\": {Fixed(message.Frequency, 1)}, \"sync\": {Fixed(message.Sync, 1)}, \"quality\": {Fixed(message.Quality, 2)}, ");
        json.Append($"\"extra_deep\": {Bool(message.ExtraDeep)}, \"expected\": {Bool(message.Expected)}");
        if (countries is not null && Countries.SenderOf(message.Text) is { } sender)
        {
            json.Append($", \"caller\": {{\"callsign\": {Quoted(sender)}");
            if (countries.Find(sender) is { } c)
            {
                json.Append($", \"country\": {Quoted(c.Name)}, \"prefix\": {Quoted(c.Prefix)}, \"continent\": {Quoted(c.Continent)}, ");
                json.Append(CultureInfo.InvariantCulture, $"\"cq_zone\": {c.CqZone}, \"itu_zone\": {c.ItuZone}, \"latitude\": {c.Latitude:F2}, ");
                json.Append(CultureInfo.InvariantCulture, $"\"longitude\": {c.Longitude:F2}, \"utc_offset\": {c.UtcOffset}, \"wae_only\": {Bool(c.WaeOnly)}");
            }
            json.Append('}');
        }
        return json.Append('}').ToString();
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Quoted(string text)
    {
        var quoted = new StringBuilder("\"");
        foreach (char c in text)
        {
            if (c is '"' or '\\') quoted.Append('\\').Append(c);
            else if (c < ' ') quoted.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            else quoted.Append(c);
        }
        return quoted.Append('"').ToString();
    }

    /// <summary>The number with a fixed number of decimals. An exact half goes to the even digit, as in the C version.</summary>
    internal static string Fixed(float x, int decimals)
    {
        double scale = Math.Pow(DigitBase, decimals);         // the product is exact: x has only 24 bits
        return (Math.Round(x*scale, MidpointRounding.ToEven)/scale).ToString($"F{decimals}", CultureInfo.InvariantCulture);
    }
}
