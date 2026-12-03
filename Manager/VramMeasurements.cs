using System.Text.Json;

namespace Local_KI_Manager;

/// <summary>Gemessener Grafikspeicher je Modell („Laden &amp; messen“), in Data\vram-measurements.json.</summary>
internal static class VramMeasurements
{
    internal sealed record Measurement(double Gb, string Cmd, DateTime ToTime, double Seconds);

    private static string FileName => Path.Combine(Paths.Root, "Data", "vram-measurements.json");

    public static Dictionary<string, Measurement> All()
    {
        try
        {
            if (File.Exists(FileName))
                return JsonSerializer.Deserialize<Dictionary<string, Measurement>>(File.ReadAllText(FileName)) ?? new();
        }
        catch { }
        return new();
    }

    public static Measurement? From(string id) => All().GetValueOrDefault(id);

    public static void Remember(string id, Measurement m)
    {
        var all = All();
        all[id] = m;
        Save(all);
    }

    public static void Forget(string id)
    {
        var all = All();
        if (all.Remove(id)) Save(all);
    }

    private static void Save(Dictionary<string, Measurement> all)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
