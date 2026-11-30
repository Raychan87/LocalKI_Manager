using System.Text.Json;

namespace LokalKI.Tray;

/// <summary>Gemessener Grafikspeicher je Modell („Laden &amp; messen“), in Data\vram-messungen.json.</summary>
internal static class VramMessungen
{
    internal sealed record Messung(double Gb, string Cmd, DateTime Zeit, double Sekunden);

    private static string Datei => Path.Combine(Pfade.Root, "Data", "vram-messungen.json");

    public static Dictionary<string, Messung> Alle()
    {
        try
        {
            if (File.Exists(Datei))
                return JsonSerializer.Deserialize<Dictionary<string, Messung>>(File.ReadAllText(Datei)) ?? new();
        }
        catch { }
        return new();
    }

    public static Messung? Von(string id) => Alle().GetValueOrDefault(id);

    public static void Merken(string id, Messung m)
    {
        var alle = Alle();
        alle[id] = m;
        Speichern(alle);
    }

    public static void Vergessen(string id)
    {
        var alle = Alle();
        if (alle.Remove(id)) Speichern(alle);
    }

    private static void Speichern(Dictionary<string, Messung> alle)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Datei)!);
            File.WriteAllText(Datei, JsonSerializer.Serialize(alle, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
