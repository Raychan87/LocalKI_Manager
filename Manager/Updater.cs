using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

internal enum Werkzeug { LlamaSwap, LlamaCpp, ComfyUI, Ffmpeg, Strata }

internal sealed record VersionsZeile(Werkzeug Werkzeug, string Name, string? Installiert, string? Neu, string? Fehler);

/// <summary>
/// Versionen von llama-swap, llama.cpp, ComfyUI, ffmpeg und Strata ermitteln, mit GitHub vergleichen, aktualisieren –
/// und fehlende Teile neu installieren. Pflicht sind llama-swap und llama.cpp, der Rest ist optional.
/// Vor jedem Update werden die betroffenen Modelle entladen bzw. llama-swap beendet.
/// </summary>
internal sealed class Updater : IDisposable
{
    private readonly HttpClient gh = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient dl = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly Dictionary<Werkzeug, VersionsZeile> stand = new();
    private bool prueftGerade;

    public Werkzeug? Laeuft { get; private set; }
    public string? Fortschritt { get; private set; }
    public DateTime GeprueftAm { get; private set; } = DateTime.MinValue;

    private static readonly (Werkzeug W, string Name, string Repo)[] Liste =
    {
        (Werkzeug.LlamaSwap, "llama-swap", "mostlygeek/llama-swap"),
        (Werkzeug.LlamaCpp, "llama.cpp", "ggml-org/llama.cpp"),
        (Werkzeug.ComfyUI, "ComfyUI", "comfyanonymous/ComfyUI"),
        (Werkzeug.Ffmpeg, "ffmpeg", "GyanD/codexffmpeg"),
        (Werkzeug.Strata, "Strata", "Niko1221/Strata"),
    };

    public static IEnumerable<Werkzeug> Alle => Liste.Select(x => x.W);
    public static bool Pflicht(Werkzeug w) => w is Werkzeug.LlamaSwap or Werkzeug.LlamaCpp;
    private static string FfmpegExe => Path.Combine(Pfade.Root, "Tools", "ffmpeg", "bin", "ffmpeg.exe");
    private static string Arbeitsordner => Path.Combine(Pfade.Root, "Tools", "_installation");   // gleiche Platte wie Tools\: Verschieben statt Kopieren

    /// <summary>Schnelle Prüfung ohne Programmstart: ist das Teil installiert?</summary>
    public static bool Vorhanden(Werkzeug w) => w switch
    {
        Werkzeug.LlamaSwap => File.Exists(Path.Combine(Pfade.SwapOrdner, "llama-swap.exe")),
        Werkzeug.LlamaCpp => Einrichtung.LlamaCppDa(),
        Werkzeug.ComfyUI => Einrichtung.ComfyDa(),
        Werkzeug.Ffmpeg => File.Exists(FfmpegExe),
        Werkzeug.Strata => Einrichtung.StrataDa(),
        _ => false,
    };

    /// <summary>Kurzbeschreibung für den Einrichtungsdialog.</summary>
    public static string Beschreibung(Werkzeug w) => w switch
    {
        Werkzeug.LlamaSwap => "schaltet die Modelle um (Port 9292) – Pflicht, ca. 20 MB",
        Werkzeug.LlamaCpp => "führt GGUF-Modelle aus (CUDA 13) – Pflicht, ca. 600 MB",
        Werkzeug.ComfyUI => "Bilder erzeugen, für den Bild-MCP – ca. 2 GB Download, entpackt ca. 6 GB",
        Werkzeug.Ffmpeg => "für animierte WEBM-Sticker – ca. 115 MB",
        Werkzeug.Strata => "schnelle Code-/Agent-Modelle, wird fest installiert; Modell danach selbst einrichten (docs\\install.de.md, Schritt 4)",
        _ => "",
    };

    public Updater()
    {
        gh.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Local_KI_Manager", "1.0"));
        gh.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        dl.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Local_KI_Manager", "1.0"));
    }

    public void Dispose()
    {
        gh.Dispose();
        dl.Dispose();
    }

    public IReadOnlyList<VersionsZeile> Zeilen =>
        Liste.Select(x => stand.TryGetValue(x.W, out VersionsZeile? z) ? z : new VersionsZeile(x.W, x.Name, null, null, null)).ToList();

    public string NameVon(Werkzeug w) => Liste.First(x => x.W == w).Name;

    // ------------------------------------------------------------------ Pruefen

    public async Task PruefenAsync()
    {
        if (prueftGerade || Laeuft != null) return;
        prueftGerade = true;
        try
        {
            foreach (var (w, name, repo) in Liste)
            {
                string? inst = null, neu = null, fehler = null;
                try { inst = await InstalliertAsync(w); } catch (Exception ex) { fehler = ex.Message; }
                try
                {
                    // "latest" = stabiler Release (bei llama.cpp v1.x, nicht die taeglichen bNNNNN-Builds)
                    string? tag = (await ReleaseAsync(repo))?.Tag;
                    bool alterBuild = w == Werkzeug.LlamaCpp && inst != null && inst.StartsWith('b');
                    if (tag != null && (inst == null || alterBuild || Vergleich(tag, inst) > 0)) neu = tag;
                }
                catch (Exception ex) { fehler ??= "GitHub: " + ex.Message; }
                stand[w] = new VersionsZeile(w, name, inst, neu, fehler);
            }
            GeprueftAm = DateTime.Now;
        }
        finally { prueftGerade = false; }
    }

    private static async Task<string?> InstalliertAsync(Werkzeug w)
    {
        Match m;
        switch (w)
        {
            case Werkzeug.LlamaSwap:
                string exe = Path.Combine(Pfade.SwapOrdner, "llama-swap.exe");
                if (!File.Exists(exe)) return null;
                string a = await AusgabeAsync(exe, "--version");
                m = Regex.Match(a, @"version[:\s]+v?(\d+(?:\.\d+)*)", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(a, @"\bv?(\d+(?:\.\d+)+|\d{2,})\b");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Werkzeug.LlamaCpp:
                string srv = Path.Combine(Pfade.LlamaCpp, "llama-server.exe");
                if (!File.Exists(srv)) return null;
                string b = await AusgabeAsync(srv, "--version");
                // neu: "version: 1.0.0 (build 12360, commit abc)"   alt: "version: 7123 (abc123)"
                m = Regex.Match(b, @"(?m)^\s*version:\s*v?(\d+\.\d+\.\d+)\s*\(build\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success) return $"v{m.Groups[1].Value} (b{m.Groups[2].Value})";
                m = Regex.Match(b, @"(?m)^\s*version:\s*v?(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                if (m.Success) return "v" + m.Groups[1].Value;
                m = Regex.Match(b, @"(?m)^\s*version:\s*b?(\d+)\s*\(", RegexOptions.IgnoreCase);
                return m.Success ? "b" + m.Groups[1].Value : null;

            case Werkzeug.ComfyUI:
                string py = Path.Combine(Pfade.ComfyUI, "ComfyUI", "comfyui_version.py");
                if (!File.Exists(py)) return null;
                m = Regex.Match(await File.ReadAllTextAsync(py), "__version__\\s*=\\s*\"([^\"]+)\"");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Werkzeug.Ffmpeg:
                if (!File.Exists(FfmpegExe)) return null;
                m = Regex.Match(await AusgabeAsync(FfmpegExe, "-version"), @"ffmpeg version (\d+(?:\.\d+)*)");
                return m.Success ? m.Groups[1].Value : null;

            case Werkzeug.Strata:
                if (!Einrichtung.StrataDa()) return null;
                string c = await AusgabeAsync("cmd.exe", "/c strata --version");
                m = Regex.Match(c, @"(\d+\.\d+\.\d+)");
                return m.Success ? "v" + m.Groups[1].Value : null;
        }
        return null;
    }

    private sealed record Release(string Tag, string Text, List<(string Name, string Url, long Groesse)> Dateien);

    private Task<Release?> ReleaseAsync(string repo) => ReleaseAsync(repo, "latest");

    private async Task<Release?> ReleaseAsync(string repo, string welche)
    {
        string pfad = welche == "latest" ? "releases/latest" : "releases/tags/" + Uri.EscapeDataString(welche);
        string text = await gh.GetStringAsync($"https://api.github.com/repos/{repo}/{pfad}");
        using JsonDocument doc = JsonDocument.Parse(text);
        string? tag = Json.Text(doc.RootElement, "tag_name");
        if (tag == null) return null;
        var dateien = new List<(string, string, long)>();
        if (Json.Feld(doc.RootElement, "assets") is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
            foreach (JsonElement a in arr.EnumerateArray())
                dateien.Add((Json.Text(a, "name") ?? "", Json.Text(a, "browser_download_url") ?? "",
                             (long)(Json.Zahl(a, "size") ?? 0)));
        return new Release(tag, Json.Text(doc.RootElement, "body") ?? "", dateien);
    }

    /// <summary>Versionen vergleichen: nur die Zahlen zaehlen (v0.47.0, b7123, v205).</summary>
    public static int Vergleich(string a, string b)
    {
        int[] x = Regex.Matches(a, @"\d+").Select(m => int.Parse(m.Value)).ToArray();
        int[] y = Regex.Matches(b, @"\d+").Select(m => int.Parse(m.Value)).ToArray();
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int u = i < x.Length ? x[i] : 0, v = i < y.Length ? y[i] : 0;
            if (u != v) return u.CompareTo(v);
        }
        return 0;
    }

    // ------------------------------------------------------------------ Aktualisieren

    /// <summary>
    /// Aktualisiert ein Werkzeug bzw. installiert es, wenn es fehlt. null = erfolgreich, sonst Fehlertext.
    /// swapStarten: danach llama-swap (neu) starten. Der Einrichtungsdialog installiert mehrere Teile und startet erst am Ende.
    /// </summary>
    public async Task<string?> AktualisierenAsync(Werkzeug w, SwapClient swap, bool swapStarten = true)
    {
        if (Laeuft != null) return "Es läuft schon ein Update.";
        Laeuft = w;
        bool neu = !Vorhanden(w);
        try
        {
            switch (w)
            {
                case Werkzeug.LlamaSwap: await LlamaSwapAsync(swap, swapStarten); break;
                case Werkzeug.LlamaCpp: await LlamaCppAsync(swap, swapStarten); break;
                case Werkzeug.ComfyUI: if (neu) await ComfyInstallierenAsync(); else await ComfyAsync(swap); break;
                case Werkzeug.Ffmpeg: await FfmpegAsync(); break;
                case Werkzeug.Strata: if (neu) await StrataInstallierenAsync(); else await StrataAsync(swap); break;
            }
            // Neu installiertes ComfyUI/Strata: llama-swap neu starten, damit deren Modelle nicht mehr ausgeblendet sind
            if (neu && swapStarten && (w is Werkzeug.ComfyUI or Werkzeug.Strata) && File.Exists(Path.Combine(Pfade.SwapOrdner, "llama-swap.exe")))
            {
                Fortschritt = "starte llama-swap neu …";
                await AllesStoppenAsync(swap);
                SwapClient.Starten();
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
        finally
        {
            Laeuft = null;
            Fortschritt = null;
            GeprueftAm = DateTime.MinValue;   // danach neu pruefen
        }
    }

    private async Task LlamaSwapAsync(SwapClient swap, bool starten)
    {
        Release rel = await ReleaseAsync("mostlygeek/llama-swap") ?? throw new Exception("kein Release gefunden");
        var datei = rel.Dateien.FirstOrDefault(d => d.Name.Contains("windows_amd64") && d.Name.EndsWith(".zip"));
        if (datei.Url == null) throw new Exception("keine Windows-Datei im Release " + rel.Tag);
        string zip = await LadenAsync(datei.Url, datei.Name, datei.Groesse);
        string tmp = Entpacken(zip);
        string neu = Directory.GetFiles(tmp, "llama-swap.exe", SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new Exception("llama-swap.exe nicht im ZIP");

        Fortschritt = "beende llama-swap …";
        await AllesStoppenAsync(swap);
        string ziel = Path.Combine(Pfade.SwapOrdner, "llama-swap.exe");
        Directory.CreateDirectory(Pfade.SwapOrdner);
        if (File.Exists(ziel)) File.Copy(ziel, ziel + ".alt", true);          // Sicherung der alten Version
        File.Copy(neu, ziel, true);
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(neu)!))   // Lizenz und Hinweise mitnehmen
            if (!f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                File.Copy(f, Path.Combine(Pfade.SwapOrdner, Path.GetFileName(f)), true);
        Directory.Delete(tmp, true);
        if (!starten) return;
        Fortschritt = "starte llama-swap …";
        SwapClient.Starten();
    }

    private async Task LlamaCppAsync(SwapClient swap, bool starten)
    {
        Release rel = await ReleaseAsync("ggml-org/llama.cpp") ?? throw new Exception("kein Release gefunden");
        // Stabile Releases (v1.x) haben oft keine fertigen Programme, sondern verweisen auf den passenden
        // Build (bNNNNN). Dann die Dateien aus diesem Build nehmen.
        if (!rel.Dateien.Any(d => d.Name.Contains("-bin-win-cuda-13")))
        {
            Match b = Regex.Match(rel.Text, @"\bb(\d{4,6})\b");
            if (b.Success)
            {
                Fortschritt = $"suche Build b{b.Groups[1].Value} …";
                Release? build = await ReleaseAsync("ggml-org/llama.cpp", "b" + b.Groups[1].Value);
                if (build != null) rel = build with { Tag = $"{rel.Tag} (b{b.Groups[1].Value})" };
            }
        }
        // gleiche Sorte wie installiert: Windows, CUDA 13, x64 (+ passende CUDA-Laufzeit)
        var haupt = rel.Dateien.Where(d => Regex.IsMatch(d.Name, @"^llama-.*-bin-win-cuda-13[\d.]*-x64\.zip$"))
                               .OrderByDescending(d => d.Name).FirstOrDefault();
        var cudart = rel.Dateien.Where(d => Regex.IsMatch(d.Name, @"^cudart-.*win-cuda-13[\d.]*-x64\.zip$"))
                                .OrderByDescending(d => d.Name).FirstOrDefault();
        if (haupt.Url == null)
            throw new Exception($"Im Release {rel.Tag} gibt es keinen Windows-CUDA-13-Build. Dateien: "
                                + string.Join(", ", rel.Dateien.Select(d => d.Name).Where(n => n.Contains("win")).Take(8)));
        string zip1 = await LadenAsync(haupt.Url, haupt.Name, haupt.Groesse);
        string? zip2 = cudart.Url != null ? await LadenAsync(cudart.Url, cudart.Name, cudart.Groesse) : null;

        Fortschritt = "beende llama-swap …";
        await AllesStoppenAsync(swap);
        foreach (Process p in Process.GetProcessesByName("llama-server")) { try { p.Kill(); } catch { } p.Dispose(); }
        await Task.Delay(1500);

        string ordner = Pfade.LlamaCpp;
        string alt = ordner + "_alt";
        string neu = ordner + "_neu";
        if (Directory.Exists(neu)) Directory.Delete(neu, true);
        Fortschritt = "entpacke llama.cpp …";
        ZipFile.ExtractToDirectory(zip1, neu, true);
        if (zip2 != null) ZipFile.ExtractToDirectory(zip2, neu, true);
        if (!File.Exists(Path.Combine(neu, "llama-server.exe")))
            throw new Exception("llama-server.exe fehlt im neuen Build, alte Version bleibt");
        if (Directory.Exists(ordner))
        {
            if (Directory.Exists(alt)) Directory.Delete(alt, true);
            Directory.Move(ordner, alt);                // Sicherung: llama.cpp_alt
        }
        Directory.Move(neu, ordner);
        File.Delete(zip1);
        if (zip2 != null) File.Delete(zip2);
        if (!starten) return;
        Fortschritt = "starte llama-swap …";
        SwapClient.Starten();
    }

    private async Task ComfyAsync(SwapClient swap)
    {
        Fortschritt = "entlade ComfyUI …";
        if (SwapClient.ProzessLaeuft()) await swap.EntladenAsync("comfyui_auto");
        await Task.Delay(3000);
        string upd = Path.Combine(Pfade.ComfyUI, "update");
        Fortschritt = "ComfyUI wird aktualisiert (Konsolenfenster) …";
        // Stabile Version (letzter Release-Tag), danach fehlende Python-Pakete nachinstallieren
        int code = await SichtbarAsync("cmd.exe",
            "/c title ComfyUI-Update && update_comfyui_stable.bat nopause && " +
            "..\\python_embeded\\python.exe -s -m pip install -r ..\\ComfyUI\\requirements.txt", upd);
        if (code != 0) throw new Exception($"Update-Skript endete mit Code {code}");
    }

    private async Task StrataAsync(SwapClient swap)
    {
        Fortschritt = "beende Strata …";
        if (SwapClient.ProzessLaeuft()) await swap.EntladenAsync();
        else await Task.Run(() => SwapClient.Ausfuehren("cmd.exe", "/c strata launch --stop", 30000));
        Fortschritt = "Strata wird aktualisiert (Konsolenfenster) …";
        int code = await SichtbarAsync("cmd.exe", "/c title Strata-Update && strata update", Pfade.Root);
        if (code != 0) throw new Exception($"strata update endete mit Code {code}");
    }

    // ------------------------------------------------------------------ Neu installieren

    /// <summary>ComfyUI Portable (NVIDIA) aus dem GitHub-Release nach Tools\ComfyUI, dazu der Zusatzknoten der Rezepte.</summary>
    private async Task ComfyInstallierenAsync()
    {
        const string name = "ComfyUI_windows_portable_nvidia.7z";
        Release rel = await ReleaseAsync("comfyanonymous/ComfyUI") ?? throw new Exception("kein Release gefunden");
        var datei = rel.Dateien.FirstOrDefault(d => d.Name == name);
        if (datei.Url == null) throw new Exception($"{name} fehlt im Release {rel.Tag}");
        string archiv = await LadenAsync(datei.Url, datei.Name, datei.Groesse);

        string aus = Path.Combine(Arbeitsordner, "ComfyUI_entpackt");
        if (Directory.Exists(aus)) Directory.Delete(aus, true);
        Directory.CreateDirectory(aus);
        Fortschritt = "entpacke ComfyUI … (einige Minuten)";
        // Windows-eigenes tar (bsdtar) kann 7z – kein 7-Zip nötig
        int code = await ProzessAsync(Path.Combine(Environment.SystemDirectory, "tar.exe"), $"-xf \"{archiv}\" -C \"{aus}\"");
        if (code != 0) throw new Exception($"Entpacken fehlgeschlagen (tar Code {code}). Windows 10 kann evtl. kein 7z – dann {name} von Hand nach Tools\\ComfyUI entpacken.");
        string quelle = Directory.GetDirectories(aus).FirstOrDefault(d => Directory.Exists(Path.Combine(d, "python_embeded")))
                        ?? throw new Exception("python_embeded nicht im Archiv gefunden");
        if (Directory.Exists(Pfade.ComfyUI)) Directory.Move(Pfade.ComfyUI, Pfade.ComfyUI + "_alt_" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.Move(quelle, Pfade.ComfyUI);
        Directory.Delete(aus, true);
        File.Delete(archiv);

        // Zusatzknoten, den Rezepte brauchen (Hochskalieren in Kacheln); eigene Knoten verknüpft Knoten.Pruefen
        await KnotenVonGitHubAsync("Mooshieblob1/ComfyUI-MooshieTiledDiffusion", "ComfyUI-MooshieTiledDiffusion");
        Knoten.Pruefen();
    }

    /// <summary>ComfyUI-Knoten als ZIP vom GitHub-Repo (Standardzweig) nach custom_nodes\name.</summary>
    private async Task KnotenVonGitHubAsync(string repo, string name)
    {
        string ziel = Path.Combine(Pfade.ComfyUI, "ComfyUI", "custom_nodes", name);
        if (Directory.Exists(ziel)) return;
        Fortschritt = $"lade Knoten {name} …";
        string zip = await LadenAsync($"https://api.github.com/repos/{repo}/zipball", name + ".zip", 0);
        string tmp = Entpacken(zip);
        string inhalt = Directory.GetDirectories(tmp).FirstOrDefault() ?? tmp;   // GitHub packt alles in <repo>-<commit>\
        Directory.Move(inhalt, ziel);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
    }

    /// <summary>ffmpeg (essentials, gyan.dev) nach Tools\ffmpeg – neu oder als Update (alte Version: ffmpeg_alt).</summary>
    private async Task FfmpegAsync()
    {
        Release rel = await ReleaseAsync("GyanD/codexffmpeg") ?? throw new Exception("kein Release gefunden");
        var datei = rel.Dateien.FirstOrDefault(d => Regex.IsMatch(d.Name, @"^ffmpeg-.*-essentials_build\.zip$"));
        if (datei.Url == null) throw new Exception("keine essentials-ZIP im Release " + rel.Tag);
        string zip = await LadenAsync(datei.Url, datei.Name, datei.Groesse);
        Fortschritt = "entpacke ffmpeg …";
        string tmp = Entpacken(zip);
        string quelle = Directory.GetDirectories(tmp).FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "ffmpeg.exe")))
                        ?? throw new Exception("bin\\ffmpeg.exe nicht im ZIP");
        string ziel = Path.GetDirectoryName(Path.GetDirectoryName(FfmpegExe))!;
        if (Directory.Exists(ziel))
        {
            string alt = ziel + "_alt";
            if (Directory.Exists(alt)) Directory.Delete(alt, true);
            Directory.Move(ziel, alt);
        }
        Directory.Move(quelle, ziel);
        Directory.Delete(tmp, true);
    }

    /// <summary>Strata mit dem offiziellen Installationsskript (sichtbares Fenster). Modelle richtet der Nutzer danach ein.</summary>
    private async Task StrataInstallierenAsync()
    {
        Fortschritt = "Strata wird installiert (Konsolenfenster) …";
        int code = await SichtbarAsync("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -Command \"irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex; " +
            "Write-Host ''; Write-Host 'Fertig. Modell einrichten: siehe docs\\install.de.md, Schritt 4 (Datenordner Data\\Strata).'; Read-Host 'Enter schliesst das Fenster'\"",
            Pfade.Root);
        Einrichtung.PfadAuffrischen();
        if (!Einrichtung.StrataDa()) throw new Exception($"Strata ist nach der Installation nicht zu finden (Code {code}).");
    }

    private static async Task AllesStoppenAsync(SwapClient swap)
    {
        if (SwapClient.ProzessLaeuft())
        {
            await swap.EntladenAsync();
            await Task.Delay(2000);
            SwapClient.Beenden();
            await Task.Delay(1500);
        }
    }

    // ------------------------------------------------------------------ Hilfen

    private async Task<string> LadenAsync(string url, string name, long groesse)
    {
        string ordner = Arbeitsordner;
        Directory.CreateDirectory(ordner);
        string ziel = Path.Combine(ordner, name);
        using HttpResponseMessage r = await dl.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        long gesamt = r.Content.Headers.ContentLength ?? groesse;
        await using Stream quelle = await r.Content.ReadAsStreamAsync();
        await using FileStream fs = File.Create(ziel);
        var puffer = new byte[1 << 20];
        long gelesen = 0;
        int n;
        while ((n = await quelle.ReadAsync(puffer)) > 0)
        {
            await fs.WriteAsync(puffer.AsMemory(0, n));
            gelesen += n;
            Fortschritt = gesamt > 0 ? $"lade {name} … {100 * gelesen / gesamt} %" : $"lade {name} … {gelesen >> 20} MB";
        }
        return ziel;
    }

    private static string Entpacken(string zip)
    {
        string ziel = Path.Combine(Arbeitsordner, Path.GetFileNameWithoutExtension(zip));
        if (Directory.Exists(ziel)) Directory.Delete(ziel, true);
        ZipFile.ExtractToDirectory(zip, ziel, true);
        File.Delete(zip);
        return ziel;
    }

    private static async Task<string> AusgabeAsync(string datei, string argumente, int ms = 20000)
    {
        using Process p = Process.Start(new ProcessStartInfo(datei, argumente)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        }) ?? throw new Exception(datei + " startet nicht");
        Task<string> o = p.StandardOutput.ReadToEndAsync(), e = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(ms);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } }
        return await o + "\n" + await e;
    }

    /// <summary>Programm unsichtbar ausführen und auf das Ende warten (ohne Zeitlimit, z. B. Entpacken).</summary>
    private static async Task<int> ProzessAsync(string datei, string argumente)
    {
        using Process p = Process.Start(new ProcessStartInfo(datei, argumente)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new Exception(datei + " startet nicht");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    /// <summary>Konsolenfenster sichtbar starten (Fortschritt fuer den Nutzer) und auf das Ende warten.</summary>
    private static async Task<int> SichtbarAsync(string datei, string argumente, string ordner)
    {
        using Process p = Process.Start(new ProcessStartInfo(datei, argumente)
        {
            UseShellExecute = true,
            WorkingDirectory = ordner,
            WindowStyle = ProcessWindowStyle.Normal,
        }) ?? throw new Exception(datei + " startet nicht");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }
}
