namespace Local_KI_Translate;

/// <summary>Modellliste von llama-swap (gemeinsam für Hauptfenster, Einstellungen und Popup).</summary>
internal static class ModelList
{
    public static List<ModelInfo> Items { get; private set; } = new();
    public static string? Error { get; private set; }

    public static event Action? Changed;

    /// <summary>Liste holen. Fehlt das eingestellte Modell, wird das passende TranslateGemma gewählt.</summary>
    public static async Task LoadAsync(LlmClient llm, Settings settings)
    {
        try
        {
            Items = await llm.ModelsAsync();
            Error = null;
            if (Items.Count > 0 && !Items.Any(m => m.Id == settings.Model)
                && Items.FirstOrDefault(m => m.Id.Contains("translategemma", StringComparison.OrdinalIgnoreCase)) is ModelInfo tg)
            {
                settings.Model = tg.Id;
                settings.Save();
            }
        }
        catch (Exception ex)
        {
            Error = ex is HttpRequestException or TaskCanceledException
                ? "llama-swap nicht erreichbar – läuft der Local KI Manager? Adresse prüfen."
                : ex.Message;
        }
        Changed?.Invoke();
    }

    public static string DisplayName(string id) => Items.FirstOrDefault(m => m.Id == id)?.Name ?? id;
}

/// <summary>Fehlermeldungen beim Übersetzen in verständliche Sätze fassen.</summary>
internal static class Errors
{
    public static string Describe(Exception ex) => ex switch
    {
        HttpRequestException => "llama-swap nicht erreichbar (läuft der Local KI Manager? Adresse in den Einstellungen).",
        TaskCanceledException => "Zeitüberschreitung – llama-swap antwortet nicht.",
        LlmException { Status: 404 } f => "Modell nicht gefunden (Einstellungen → Modell). " + f.Message,
        _ => ex.Message,
    };
}
