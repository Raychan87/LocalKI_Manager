using System.Globalization;
using System.Text.Json;

namespace LokalKI.Tray;

/// <summary>Kleine, nachsichtige JSON-Helfer (fehlende Felder ergeben null statt Ausnahme).</summary>
internal static class Json
{
    public static JsonElement? Feld(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null)
            return v;
        return null;
    }

    public static string? Text(JsonElement e, string name)
    {
        JsonElement? v = Feld(e, name);
        if (v is null) return null;
        return v.Value.ValueKind switch
        {
            JsonValueKind.String => v.Value.GetString(),
            JsonValueKind.Number => v.Value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    public static double? Zahl(JsonElement e, string name)
    {
        JsonElement? v = Feld(e, name);
        if (v is null) return null;
        double d;
        if (v.Value.ValueKind == JsonValueKind.Number && v.Value.TryGetDouble(out d)) return d;
        if (v.Value.ValueKind == JsonValueKind.String &&
            double.TryParse(v.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    public static string[] Liste(JsonElement e, string name)
    {
        JsonElement? v = Feld(e, name);
        if (v is null) return Array.Empty<string>();
        if (v.Value.ValueKind == JsonValueKind.String) return new[] { v.Value.GetString() ?? "" };
        if (v.Value.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        var liste = new List<string>();
        foreach (JsonElement x in v.Value.EnumerateArray())
            if (x.ValueKind == JsonValueKind.String) liste.Add(x.GetString() ?? "");
        return liste.ToArray();
    }
}
