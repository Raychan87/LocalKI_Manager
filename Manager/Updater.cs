using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

internal enum Tool { LlamaSwap, LlamaCpp, ComfyUI, Ffmpeg, Strata }

internal sealed record VersionRow(Tool Tool, string Name, string? Installed, string? IsNew, string? Error);

/// <summary>
/// Versionen von llama-swap, llama.cpp, ComfyUI, ffmpeg und Strata ermitteln, mit GitHub vergleichen, aktualisieren –
/// und fehlende Teile neu installieren. Pflicht sind llama-swap und llama.cpp, der Rest ist optional.
/// Vor jedem Update werden die betroffenen Modelle entladen bzw. llama-swap beendet.
/// </summary>
internal sealed class Updater : IDisposable
{
    private readonly HttpClient gh = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient dl = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly Dictionary<Tool, VersionRow> state = new();
    private bool checking;

    public Tool? Running { get; private set; }
    public string? ProgressInfo { get; private set; }
    public DateTime CheckedAt { get; private set; } = DateTime.MinValue;

    private static readonly (Tool W, string Name, string Repo)[] Items =
    {
        (Tool.LlamaSwap, "llama-swap", "mostlygeek/llama-swap"),
        (Tool.LlamaCpp, "llama.cpp", "ggml-org/llama.cpp"),
        (Tool.ComfyUI, "ComfyUI", "comfyanonymous/ComfyUI"),
        (Tool.Ffmpeg, "ffmpeg", "GyanD/codexffmpeg"),
        (Tool.Strata, "Strata", "Niko1221/Strata"),
    };

    public static IEnumerable<Tool> All => Items.Select(x => x.W);
    public static bool Required(Tool w) => w is Tool.LlamaSwap or Tool.LlamaCpp;
    private static string FfmpegExe => Path.Combine(Paths.Root, "Tools", "ffmpeg", "bin", "ffmpeg.exe");
    private static string WorkFolder => Path.Combine(Paths.Root, "Tools", "_installation");   // gleiche Platte wie Tools\: Verschieben statt Kopieren

    /// <summary>Schnelle Prüfung ohne Programmstart: ist das Teil installiert?</summary>
    public static bool Exists(Tool w) => w switch
    {
        Tool.LlamaSwap => File.Exists(Path.Combine(Paths.SwapFolder, "llama-swap.exe")),
        Tool.LlamaCpp => Setup.LlamaCppPresent(),
        Tool.ComfyUI => Setup.ComfyPresent(),
        Tool.Ffmpeg => File.Exists(FfmpegExe),
        Tool.Strata => Setup.StrataPresent(),
        _ => false,
    };

    /// <summary>Kurzbeschreibung für den Einrichtungsdialog.</summary>
    public static string Description(Tool w) => w switch
    {
        Tool.LlamaSwap => "schaltet die Modelle um (Port 9292) – Pflicht, ca. 20 MB",
        Tool.LlamaCpp => "führt GGUF-Modelle aus (CUDA 13) – Pflicht, ca. 600 MB",
        Tool.ComfyUI => "Bilder erzeugen, für den Bild-MCP – ca. 2 GB Download, entpackt ca. 6 GB",
        Tool.Ffmpeg => "für animierte WEBM-Sticker – ca. 115 MB",
        Tool.Strata => "schnelle Code-/Agent-Modelle, wird fest installiert; Modell danach selbst einrichten (docs\\install.de.md, Schritt 4)",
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

    public IReadOnlyList<VersionRow> Lines =>
        Items.Select(x => state.TryGetValue(x.W, out VersionRow? z) ? z : new VersionRow(x.W, x.Name, null, null, null)).ToList();

    public string GetName(Tool w) => Items.First(x => x.W == w).Name;

    // ------------------------------------------------------------------ Pruefen

    public async Task CheckAsync()
    {
        if (checking || Running != null) return;
        checking = true;
        try
        {
            foreach (var (w, name, repo) in Items)
            {
                string? inst = null, updated = null, error = null;
                try { inst = await InstalledAsync(w); } catch (Exception ex) { error = ex.Message; }
                try
                {
                    // "latest" = stabiler Release (bei llama.cpp v1.x, nicht die taeglichen bNNNNN-Builds)
                    string? tag = (await ReleaseAsync(repo))?.Tag;
                    bool oldBuild = w == Tool.LlamaCpp && inst != null && inst.StartsWith('b');
                    if (tag != null && (inst == null || oldBuild || Compare(tag, inst) > 0)) updated = tag;
                }
                catch (Exception ex) { error ??= "GitHub: " + ex.Message; }
                state[w] = new VersionRow(w, name, inst, updated, error);
            }
            CheckedAt = DateTime.Now;
        }
        finally { checking = false; }
    }

    private static async Task<string?> InstalledAsync(Tool w)
    {
        Match m;
        switch (w)
        {
            case Tool.LlamaSwap:
                string exe = Path.Combine(Paths.SwapFolder, "llama-swap.exe");
                if (!File.Exists(exe)) return null;
                string a = await OutputAsync(exe, "--version");
                m = Regex.Match(a, @"version[:\s]+v?(\d+(?:\.\d+)*)", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(a, @"\bv?(\d+(?:\.\d+)+|\d{2,})\b");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Tool.LlamaCpp:
                string srv = Path.Combine(Paths.LlamaCpp, "llama-server.exe");
                if (!File.Exists(srv)) return null;
                string b = await OutputAsync(srv, "--version");
                // neu: "version: 1.0.0 (build 12360, commit abc)"   alt: "version: 7123 (abc123)"
                m = Regex.Match(b, @"(?m)^\s*version:\s*v?(\d+\.\d+\.\d+)\s*\(build\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success) return $"v{m.Groups[1].Value} (b{m.Groups[2].Value})";
                m = Regex.Match(b, @"(?m)^\s*version:\s*v?(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
                if (m.Success) return "v" + m.Groups[1].Value;
                m = Regex.Match(b, @"(?m)^\s*version:\s*b?(\d+)\s*\(", RegexOptions.IgnoreCase);
                return m.Success ? "b" + m.Groups[1].Value : null;

            case Tool.ComfyUI:
                string py = Path.Combine(Paths.ComfyUI, "ComfyUI", "comfyui_version.py");
                if (!File.Exists(py)) return null;
                m = Regex.Match(await File.ReadAllTextAsync(py), "__version__\\s*=\\s*\"([^\"]+)\"");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Tool.Ffmpeg:
                if (!File.Exists(FfmpegExe)) return null;
                m = Regex.Match(await OutputAsync(FfmpegExe, "-version"), @"ffmpeg version (\d+(?:\.\d+)*)");
                return m.Success ? m.Groups[1].Value : null;

            case Tool.Strata:
                if (!Setup.StrataPresent()) return null;
                string c = await OutputAsync("cmd.exe", "/c strata --version");
                m = Regex.Match(c, @"(\d+\.\d+\.\d+)");
                return m.Success ? "v" + m.Groups[1].Value : null;
        }
        return null;
    }

    private sealed record Release(string Tag, string Text, List<(string Name, string Url, long Size)> Files);

    private Task<Release?> ReleaseAsync(string repo) => ReleaseAsync(repo, "latest");

    private async Task<Release?> ReleaseAsync(string repo, string which)
    {
        string path = which == "latest" ? "releases/latest" : "releases/tags/" + Uri.EscapeDataString(which);
        string text = await gh.GetStringAsync($"https://api.github.com/repos/{repo}/{path}");
        using JsonDocument doc = JsonDocument.Parse(text);
        string? tag = Json.Text(doc.RootElement, "tag_name");
        if (tag == null) return null;
        var files = new List<(string, string, long)>();
        if (Json.Field(doc.RootElement, "assets") is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
            foreach (JsonElement a in arr.EnumerateArray())
                files.Add((Json.Text(a, "name") ?? "", Json.Text(a, "browser_download_url") ?? "",
                             (long)(Json.Number(a, "size") ?? 0)));
        return new Release(tag, Json.Text(doc.RootElement, "body") ?? "", files);
    }

    /// <summary>Versionen vergleichen: nur die Zahlen zaehlen (v0.47.0, b7123, v205).</summary>
    public static int Compare(string a, string b)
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
    public async Task<string?> RefreshAsync(Tool w, SwapClient swap, bool startSwap = true)
    {
        if (Running != null) return "Es läuft schon ein Update.";
        Running = w;
        bool updated = !Exists(w);
        try
        {
            switch (w)
            {
                case Tool.LlamaSwap: await LlamaSwapAsync(swap, startSwap); break;
                case Tool.LlamaCpp: await LlamaCppAsync(swap, startSwap); break;
                case Tool.ComfyUI: if (updated) await InstallComfyAsync(); else await ComfyAsync(swap); break;
                case Tool.Ffmpeg: await FfmpegAsync(); break;
                case Tool.Strata: if (updated) await InstallStrataAsync(); else await StrataAsync(swap); break;
            }
            // Neu installiertes ComfyUI/Strata: llama-swap neu starten, damit deren Modelle nicht mehr ausgeblendet sind
            if (updated && startSwap && (w is Tool.ComfyUI or Tool.Strata) && File.Exists(Path.Combine(Paths.SwapFolder, "llama-swap.exe")))
            {
                ProgressInfo = "starte llama-swap neu …";
                await StopAllAsync(swap);
                SwapClient.Launch();
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
        finally
        {
            Running = null;
            ProgressInfo = null;
            CheckedAt = DateTime.MinValue;   // danach neu pruefen
        }
    }

    private async Task LlamaSwapAsync(SwapClient swap, bool start)
    {
        Release rel = await ReleaseAsync("mostlygeek/llama-swap") ?? throw new Exception("kein Release gefunden");
        var file = rel.Files.FirstOrDefault(d => d.Name.Contains("windows_amd64") && d.Name.EndsWith(".zip"));
        if (file.Url == null) throw new Exception("keine Windows-Datei im Release " + rel.Tag);
        string zip = await LoadAsync(file.Url, file.Name, file.Size);
        string tmp = Extract(zip);
        string updated = Directory.GetFiles(tmp, "llama-swap.exe", SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new Exception("llama-swap.exe nicht im ZIP");

        ProgressInfo = "beende llama-swap …";
        await StopAllAsync(swap);
        string target = Path.Combine(Paths.SwapFolder, "llama-swap.exe");
        Directory.CreateDirectory(Paths.SwapFolder);
        if (File.Exists(target)) File.Copy(target, target + ".alt", true);          // Sicherung der alten Version
        File.Copy(updated, target, true);
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(updated)!))   // Lizenz und Hinweise mitnehmen
            if (!f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                File.Copy(f, Path.Combine(Paths.SwapFolder, Path.GetFileName(f)), true);
        Directory.Delete(tmp, true);
        if (!start) return;
        ProgressInfo = "starte llama-swap …";
        SwapClient.Launch();
    }

    private async Task LlamaCppAsync(SwapClient swap, bool start)
    {
        Release rel = await ReleaseAsync("ggml-org/llama.cpp") ?? throw new Exception("kein Release gefunden");
        // Stabile Releases (v1.x) haben oft keine fertigen Programme, sondern verweisen auf den passenden
        // Build (bNNNNN). Dann die Dateien aus diesem Build nehmen.
        if (!rel.Files.Any(d => d.Name.Contains("-bin-win-cuda-13")))
        {
            Match b = Regex.Match(rel.Text, @"\bb(\d{4,6})\b");
            if (b.Success)
            {
                ProgressInfo = $"suche Build b{b.Groups[1].Value} …";
                Release? build = await ReleaseAsync("ggml-org/llama.cpp", "b" + b.Groups[1].Value);
                if (build != null) rel = build with { Tag = $"{rel.Tag} (b{b.Groups[1].Value})" };
            }
        }
        // gleiche Sorte wie installiert: Windows, CUDA 13, x64 (+ passende CUDA-Laufzeit)
        var main = rel.Files.Where(d => Regex.IsMatch(d.Name, @"^llama-.*-bin-win-cuda-13[\d.]*-x64\.zip$"))
                               .OrderByDescending(d => d.Name).FirstOrDefault();
        var cudart = rel.Files.Where(d => Regex.IsMatch(d.Name, @"^cudart-.*win-cuda-13[\d.]*-x64\.zip$"))
                                .OrderByDescending(d => d.Name).FirstOrDefault();
        if (main.Url == null)
            throw new Exception($"Im Release {rel.Tag} gibt es keinen Windows-CUDA-13-Build. Dateien: "
                                + string.Join(", ", rel.Files.Select(d => d.Name).Where(n => n.Contains("win")).Take(8)));
        string zip1 = await LoadAsync(main.Url, main.Name, main.Size);
        string? zip2 = cudart.Url != null ? await LoadAsync(cudart.Url, cudart.Name, cudart.Size) : null;

        ProgressInfo = "beende llama-swap …";
        await StopAllAsync(swap);
        foreach (Process p in Process.GetProcessesByName("llama-server")) { try { p.Kill(); } catch { } p.Dispose(); }
        await Task.Delay(1500);

        string folder = Paths.LlamaCpp;
        string old = folder + "_alt";
        string updated = folder + "_neu";
        if (Directory.Exists(updated)) Directory.Delete(updated, true);
        ProgressInfo = "entpacke llama.cpp …";
        ZipFile.ExtractToDirectory(zip1, updated, true);
        if (zip2 != null) ZipFile.ExtractToDirectory(zip2, updated, true);
        if (!File.Exists(Path.Combine(updated, "llama-server.exe")))
            throw new Exception("llama-server.exe fehlt im neuen Build, alte Version bleibt");
        if (Directory.Exists(folder))
        {
            if (Directory.Exists(old)) Directory.Delete(old, true);
            Directory.Move(folder, old);                // Sicherung: llama.cpp_alt
        }
        Directory.Move(updated, folder);
        File.Delete(zip1);
        if (zip2 != null) File.Delete(zip2);
        if (!start) return;
        ProgressInfo = "starte llama-swap …";
        SwapClient.Launch();
    }

    private async Task ComfyAsync(SwapClient swap)
    {
        ProgressInfo = "entlade ComfyUI …";
        if (SwapClient.ProcessRunning()) await swap.UnloadAsync("comfyui_auto");
        await Task.Delay(3000);
        string upd = Path.Combine(Paths.ComfyUI, "update");
        ProgressInfo = "ComfyUI wird aktualisiert (Konsolenfenster) …";
        // Stabile Version (letzter Release-Tag), danach fehlende Python-Pakete nachinstallieren
        int code = await VisibleAsync("cmd.exe",
            "/c title ComfyUI-Update && update_comfyui_stable.bat nopause && " +
            "..\\python_embeded\\python.exe -s -m pip install -r ..\\ComfyUI\\requirements.txt", upd);
        if (code != 0) throw new Exception($"Update-Skript endete mit Code {code}");
    }

    private async Task StrataAsync(SwapClient swap)
    {
        ProgressInfo = "beende Strata …";
        if (SwapClient.ProcessRunning()) await swap.UnloadAsync();
        else await Task.Run(() => SwapClient.Run("cmd.exe", "/c strata launch --stop", 30000));
        ProgressInfo = "Strata wird aktualisiert (Konsolenfenster) …";
        int code = await VisibleAsync("cmd.exe", "/c title Strata-Update && strata update", Paths.Root);
        if (code != 0) throw new Exception($"strata update endete mit Code {code}");
    }

    // ------------------------------------------------------------------ Neu installieren

    /// <summary>ComfyUI Portable (NVIDIA) aus dem GitHub-Release nach Tools\ComfyUI, dazu der Zusatzknoten der Rezepte.</summary>
    private async Task InstallComfyAsync()
    {
        const string name = "ComfyUI_windows_portable_nvidia.7z";
        Release rel = await ReleaseAsync("comfyanonymous/ComfyUI") ?? throw new Exception("kein Release gefunden");
        var file = rel.Files.FirstOrDefault(d => d.Name == name);
        if (file.Url == null) throw new Exception($"{name} fehlt im Release {rel.Tag}");
        string archive = await LoadAsync(file.Url, file.Name, file.Size);

        string disabled = Path.Combine(WorkFolder, "ComfyUI_entpackt");
        if (Directory.Exists(disabled)) Directory.Delete(disabled, true);
        Directory.CreateDirectory(disabled);
        ProgressInfo = "entpacke ComfyUI … (einige Minuten)";
        // Windows-eigenes tar (bsdtar) kann 7z – kein 7-Zip nötig
        int code = await ProcessAsync(Path.Combine(Environment.SystemDirectory, "tar.exe"), $"-xf \"{archive}\" -C \"{disabled}\"");
        if (code != 0) throw new Exception($"Entpacken fehlgeschlagen (tar Code {code}). Windows 10 kann evtl. kein 7z – dann {name} von Hand nach Tools\\ComfyUI entpacken.");
        string source = Directory.GetDirectories(disabled).FirstOrDefault(d => Directory.Exists(Path.Combine(d, "python_embeded")))
                        ?? throw new Exception("python_embeded nicht im Archiv gefunden");
        if (Directory.Exists(Paths.ComfyUI)) Directory.Move(Paths.ComfyUI, Paths.ComfyUI + "_alt_" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.Move(source, Paths.ComfyUI);
        Directory.Delete(disabled, true);
        File.Delete(archive);

        // Zusatzknoten, den Rezepte brauchen (Hochskalieren in Kacheln); eigene Knoten verknüpft Knoten.Pruefen
        await NodesFromGitHubAsync("Mooshieblob1/ComfyUI-MooshieTiledDiffusion", "ComfyUI-MooshieTiledDiffusion");
        CustomNodes.Check();
    }

    /// <summary>ComfyUI-Knoten als ZIP vom GitHub-Repo (Standardzweig) nach custom_nodes\name.</summary>
    private async Task NodesFromGitHubAsync(string repo, string name)
    {
        string target = Path.Combine(Paths.ComfyUI, "ComfyUI", "custom_nodes", name);
        if (Directory.Exists(target)) return;
        ProgressInfo = $"lade Knoten {name} …";
        string zip = await LoadAsync($"https://api.github.com/repos/{repo}/zipball", name + ".zip", 0);
        string tmp = Extract(zip);
        string content = Directory.GetDirectories(tmp).FirstOrDefault() ?? tmp;   // GitHub packt alles in <repo>-<commit>\
        Directory.Move(content, target);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
    }

    /// <summary>ffmpeg (essentials, gyan.dev) nach Tools\ffmpeg – neu oder als Update (alte Version: ffmpeg_alt).</summary>
    private async Task FfmpegAsync()
    {
        Release rel = await ReleaseAsync("GyanD/codexffmpeg") ?? throw new Exception("kein Release gefunden");
        var file = rel.Files.FirstOrDefault(d => Regex.IsMatch(d.Name, @"^ffmpeg-.*-essentials_build\.zip$"));
        if (file.Url == null) throw new Exception("keine essentials-ZIP im Release " + rel.Tag);
        string zip = await LoadAsync(file.Url, file.Name, file.Size);
        ProgressInfo = "entpacke ffmpeg …";
        string tmp = Extract(zip);
        string source = Directory.GetDirectories(tmp).FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "ffmpeg.exe")))
                        ?? throw new Exception("bin\\ffmpeg.exe nicht im ZIP");
        string target = Path.GetDirectoryName(Path.GetDirectoryName(FfmpegExe))!;
        if (Directory.Exists(target))
        {
            string old = target + "_alt";
            if (Directory.Exists(old)) Directory.Delete(old, true);
            Directory.Move(target, old);
        }
        Directory.Move(source, target);
        Directory.Delete(tmp, true);
    }

    /// <summary>Strata mit dem offiziellen Installationsskript (sichtbares Fenster). Modelle richtet der Nutzer danach ein.</summary>
    private async Task InstallStrataAsync()
    {
        ProgressInfo = "Strata wird installiert (Konsolenfenster) …";
        int code = await VisibleAsync("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -Command \"irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex; " +
            "Write-Host ''; Write-Host 'Fertig. Modell einrichten: siehe docs\\install.de.md, Schritt 4 (Datenordner Data\\Strata).'; Read-Host 'Enter schliesst das Fenster'\"",
            Paths.Root);
        Setup.RefreshPath();
        if (!Setup.StrataPresent()) throw new Exception($"Strata ist nach der Installation nicht zu finden (Code {code}).");
    }

    private static async Task StopAllAsync(SwapClient swap)
    {
        if (SwapClient.ProcessRunning())
        {
            await swap.UnloadAsync();
            await Task.Delay(2000);
            SwapClient.Exit();
            await Task.Delay(1500);
        }
    }

    // ------------------------------------------------------------------ Hilfen

    private async Task<string> LoadAsync(string url, string name, long size)
    {
        string folder = WorkFolder;
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, name);
        using HttpResponseMessage r = await dl.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        long total = r.Content.Headers.ContentLength ?? size;
        await using Stream source = await r.Content.ReadAsStreamAsync();
        await using FileStream fs = File.Create(target);
        var buffer = new byte[1 << 20];
        long readBytes = 0;
        int n;
        while ((n = await source.ReadAsync(buffer)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, n));
            readBytes += n;
            ProgressInfo = total > 0 ? $"lade {name} … {100 * readBytes / total} %" : $"lade {name} … {readBytes >> 20} MB";
        }
        return target;
    }

    private static string Extract(string zip)
    {
        string target = Path.Combine(WorkFolder, Path.GetFileNameWithoutExtension(zip));
        if (Directory.Exists(target)) Directory.Delete(target, true);
        ZipFile.ExtractToDirectory(zip, target, true);
        File.Delete(zip);
        return target;
    }

    private static async Task<string> OutputAsync(string file, string arguments, int ms = 20000)
    {
        using Process p = Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        }) ?? throw new Exception(file + " startet nicht");
        Task<string> o = p.StandardOutput.ReadToEndAsync(), e = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(ms);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } }
        return await o + "\n" + await e;
    }

    /// <summary>Programm unsichtbar ausführen und auf das Ende warten (ohne Zeitlimit, z. B. Entpacken).</summary>
    private static async Task<int> ProcessAsync(string file, string arguments)
    {
        using Process p = Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new Exception(file + " startet nicht");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    /// <summary>Konsolenfenster sichtbar starten (Fortschritt fuer den Nutzer) und auf das Ende warten.</summary>
    private static async Task<int> VisibleAsync(string file, string arguments, string folder)
    {
        using Process p = Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = folder,
            WindowStyle = ProcessWindowStyle.Normal,
        }) ?? throw new Exception(file + " startet nicht");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }
}
