using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace PantryGo.Web.Services;

/// <summary>
/// Encodes/decodes the Order-Now QR payload exactly as the Power Pages scripts did:
/// <c>?d=base64url(utf8("BuildingID=..&amp;Building=..&amp;FloorID=..&amp;Floor=..&amp;RoomID=..&amp;Room=..&amp;PantryID=..&amp;Pantry=..&amp;LocationType=.."))</c>
/// (no padding, '+' → '-', '/' → '_'). Keeping the format means codes printed from the old
/// site keep working once their host name points at this application.
/// </summary>
public static class QrPayload
{
    /// <summary>Whitelisted parameters in their fixed order (from the Room list QR script).</summary>
    public static readonly string[] AllowedParams =
        ["BuildingID", "Building", "FloorID", "Floor", "RoomID", "Room", "PantryID", "Pantry", "LocationType"];

    public static string Encode(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var lookup = values
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value!, StringComparer.OrdinalIgnoreCase);
        var pairs = AllowedParams
            .Where(lookup.ContainsKey)
            .Select(name => Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(lookup[name]));
        var query = string.Join("&", pairs);
        return Base64UrlTextEncoder.Encode(Encoding.UTF8.GetBytes(query));
    }

    /// <summary>Decodes a <c>d</c> value into its parameters; returns null if it is not valid base64url/UTF-8.</summary>
    public static Dictionary<string, string>? Decode(string? d)
    {
        if (string.IsNullOrWhiteSpace(d) || d.Length > 4000) return null;
        try
        {
            // Tolerate standard base64 whose "+" was turned into a space by query-string decoding.
            var bytes = Base64UrlTextEncoder.Decode(d.Trim().Replace(' ', '+'));
            var text = new UTF8Encoding(false, true).GetString(bytes);
            return ParseQuery(text);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or DecoderFallbackException)
        {
            return null;
        }
    }

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var parsed = QueryHelpers.ParseQuery(query.StartsWith('?') ? query : "?" + query);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in parsed)
        {
            if (!result.ContainsKey(key)) result[key] = value.ToString();
        }
        return result;
    }

    /// <summary>
    /// Resolves the location parameters from a request query: <c>d</c> takes precedence, otherwise
    /// the plain parameters are used (the source kept that fallback for manual testing).
    /// </summary>
    public static Dictionary<string, string> FromRequestQuery(IQueryCollection query)
    {
        if (query.TryGetValue("d", out var d) && Decode(d.ToString()) is { } decoded)
            return decoded;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in AllowedParams)
        {
            if (query.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v)) result[name] = v.ToString();
        }
        return result;
    }
}
