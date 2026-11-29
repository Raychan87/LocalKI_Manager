namespace LokalKI.Chat;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // --daten <Ordner>: eigener Datenordner (Verläufe, Einstellungen, Oberfläche) – z. B. für Tests oder Bildschirmfotos
        int i = Array.IndexOf(args, "--daten");
        if (i >= 0 && i + 1 < args.Length)
        {
            Einstellungen.Ordner = Path.GetFullPath(args[i + 1]);
            Einstellungen.LokalOrdner = Path.Combine(Einstellungen.Ordner, "_lokal");
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new HauptFenster());
    }
}
