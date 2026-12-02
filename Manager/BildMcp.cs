using System.Diagnostics;

namespace LokalKI.Tray;

/// <summary>
/// Bild-MCP als Dauerdienst: ComfyUI-MCP\comfy_mcp.py --http auf Port 9294 (auch vom Notebook erreichbar, Schutz per API-Key).
/// Läuft zusammen mit llama-swap: startet, wenn llama-swap läuft, und endet mit ihm. Gehört wie llama-swap zum Job-Objekt,
/// endet also auch, wenn der Local KI Manager hart beendet wird. Stürzt er ab, wird er nach kurzer Pause neu gestartet.
/// </summary>
internal sealed class BildMcp : IDisposable
{
    public const int Port = 9294;

    private static string Python => Pfade.Python;
    private static string Skript => Path.Combine(Pfade.Mcp, "comfy_mcp.py");
    private static string LogDatei => Pfade.Log("comfy-mcp.log");

    private readonly string key;
    private readonly HttpClient http = new() { BaseAddress = new Uri($"http://127.0.0.1:{Port}"), Timeout = TimeSpan.FromSeconds(2) };
    private readonly object logSperre = new();
    private Process? prozess;
    private StreamWriter? log;
    private DateTime naechsterVersuch = DateTime.MinValue;
    private DateTime gestartetAm;
    private int fehlstarts;

    public BildMcp(string key) => this.key = key;

    public bool Laeuft => prozess is { HasExited: false };
    public bool Bereit { get; private set; }
    public string? Fehler { get; private set; }

    /// <summary>Jeden Takt: an llama-swap angleichen (starten/stoppen) und prüfen, ob der Dienst antwortet.</summary>
    public async Task AbgleichenAsync(bool soll)
    {
        if (!soll)
        {
            if (prozess != null) Stoppen();
            Bereit = false;
            Fehler = null;
            fehlstarts = 0;
            naechsterVersuch = DateTime.MinValue;
            return;
        }
        if (!Laeuft)
        {
            Bereit = false;
            if (prozess != null)   // ungeplant beendet
            {
                int code = -1;
                try { code = prozess.ExitCode; } catch { }
                Fehler = $"beendet (Code {code}) – Details in Data\\Logs\\comfy-mcp.log";
                prozess.Dispose();
                prozess = null;
            }
            if (DateTime.Now >= naechsterVersuch) Starten();
            return;
        }
        Bereit = await GesundAsync();
        if (Bereit)
        {
            Fehler = null;
            if (DateTime.Now - gestartetAm > TimeSpan.FromMinutes(1)) fehlstarts = 0;
        }
    }

    /// <summary>Von Hand neu starten (Menü), z. B. nach Änderungen an comfy_mcp.py.</summary>
    public void NeuStarten()
    {
        Stoppen();
        fehlstarts = 0;
        Fehler = null;
        naechsterVersuch = DateTime.MinValue;
    }

    private async Task<bool> GesundAsync()
    {
        try
        {
            using HttpResponseMessage r = await http.GetAsync("/health");
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private void Starten()
    {
        // Nach Fehlstarts länger warten: 5 s, 10 s, … höchstens 60 s
        fehlstarts++;
        naechsterVersuch = DateTime.Now.AddSeconds(Math.Min(60, 5 * fehlstarts));
        if (!File.Exists(Python)) { Fehler = "Python von ComfyUI fehlt: " + Python; return; }
        if (!File.Exists(Skript)) { Fehler = "comfy_mcp.py fehlt: " + Skript; return; }
        try
        {
            lock (logSperre)
            {
                log?.Dispose();
                var info = new FileInfo(LogDatei);
                bool anhaengen = info.Exists && info.Length < 1_000_000;   // Absturzgrund bleibt beim Neustart erhalten
                log = new StreamWriter(LogDatei, anhaengen, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                log.WriteLine($"===== Start {DateTime.Now:dd.MM.yyyy HH:mm:ss} (Port {Port}) =====");
            }
            var psi = new ProcessStartInfo(Python)
            {
                WorkingDirectory = Path.GetDirectoryName(Skript)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            // -I: keine fremden Pakete/Umgebung, -X utf8: Umlaute im Log
            foreach (string a in new[] { "-I", "-X", "utf8", Skript, "--http", "--port", Port.ToString() })
                psi.ArgumentList.Add(a);
            if (key.Length > 0) psi.Environment["SWAP_KEY"] = key;   // nur für diesen Prozess, auch wenn der Key nur in config.yaml steht

            var p = new Process { StartInfo = psi };
            DataReceivedEventHandler schreiben = (_, e) =>
            {
                if (e.Data == null) return;
                lock (logSperre) { try { log?.WriteLine(e.Data); } catch { } }
            };
            p.OutputDataReceived += schreiben;
            p.ErrorDataReceived += schreiben;
            p.Start();
            Job.Aufnehmen(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            prozess = p;
            gestartetAm = DateTime.Now;
        }
        catch (Exception ex)
        {
            Fehler = "startet nicht: " + ex.Message;
        }
    }

    public void Stoppen()
    {
        Bereit = false;
        Process? p = prozess;
        prozess = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }   // samt ffmpeg, falls gerade aktiv
        try { p.WaitForExit(3000); } catch { }
        p.Dispose();
        lock (logSperre)
        {
            try { log?.WriteLine($"===== Ende {DateTime.Now:dd.MM.yyyy HH:mm:ss} ====="); } catch { }
            log?.Dispose();
            log = null;
        }
    }

    public void Dispose()
    {
        Stoppen();
        http.Dispose();
    }
}
