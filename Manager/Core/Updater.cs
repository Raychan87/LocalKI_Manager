using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

internal enum Tool { LlamaSwap, LlamaCpp, ComfyUI, Ffmpeg, Strata, ExLlama }

internal sealed record VersionRow(Tool Tool, string Name, string? Installed, string? IsNew, string? Error);

/// <summary>
/// Versionen von llama-swap, llama.cpp, ComfyUI, ffmpeg, Strata und exllamav3 ermitteln, mit GitHub vergleichen, aktualisieren –
/// und fehlende Teile neu installieren. Pflicht ist nur llama-swap, der Rest ist optional.
/// Vor jedem Update werden die betroffenen Modelle entladen bzw. llama-swap beendet.
/// </summary>
internal sealed partial class Updater : IDisposable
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
        (Tool.ExLlama, "exllamav3", "theroyallab/tabbyAPI"),   // über TabbyAPI; Version = die von TabbyAPI vorgegebene exllamav3
    };

    public static IEnumerable<Tool> All => Items.Select(x => x.W);
    public static bool Required(Tool w) => w is Tool.LlamaSwap;
    /// <summary>ffmpeg: Windows in Tools\ffmpeg (vom Manager geladen), Linux aus dem Systempaket (im PATH).</summary>
    private static string? FfmpegExe => OperatingSystem.IsWindows()
        ? Path.Combine(Paths.Root, "Tools", "ffmpeg", "bin", "ffmpeg.exe")
        : Setup.FindInPath("ffmpeg");
    private static string WorkFolder => Path.Combine(Paths.Root, "Tools", "_installation");   // gleiche Platte wie Tools\: Verschieben statt Kopieren

    /// <summary>Kann der Manager das Teil selbst installieren? (Linux: ffmpeg kommt aus dem Systempaket.)</summary>
    public static bool Installable(Tool w) => OperatingSystem.IsWindows() || w != Tool.Ffmpeg;

    /// <summary>Schnelle Prüfung ohne Programmstart: ist das Teil installiert?</summary>
    public static bool Exists(Tool w) => w switch
    {
        Tool.LlamaSwap => File.Exists(SwapClient.Exe),
        Tool.LlamaCpp => Setup.LlamaCppPresent(),
        Tool.ComfyUI => Setup.ComfyPresent(),
        Tool.Ffmpeg => FfmpegExe is string f && File.Exists(f),
        Tool.Strata => Setup.StrataPresent(),
        Tool.ExLlama => Setup.TabbyPresent(),
        _ => false,
    };

    /// <summary>Kurzbeschreibung für den Einrichtungsdialog.</summary>
    public static string Description(Tool w) => OperatingSystem.IsWindows()
        ? w switch
        {
            Tool.LlamaSwap => "schaltet die Modelle um (Port 9292) – Pflicht, ca. 20 MB",
            Tool.LlamaCpp => "führt GGUF-Modelle aus (CUDA 13) – ca. 600 MB",
            Tool.ComfyUI => "Bilder erzeugen, für den Bild-MCP – ca. 2 GB Download, entpackt ca. 6 GB",
            Tool.Ffmpeg => "für animierte WEBM-Sticker – ca. 115 MB",
            Tool.Strata => "schnelle Code-/Agent-Modelle, wird fest installiert; Modell danach selbst einrichten (docs\\install-windows.de.md, Schritt 4)",
            Tool.ExLlama => "führt EXL3-Modelle aus (nur NVIDIA) – TabbyAPI mit eigener Python-Umgebung (PyTorch mit CUDA) per uv, Konsolenfenster, ca. 6 GB",
            _ => "",
        }
        : w switch
        {
            Tool.LlamaSwap => "schaltet die Modelle um (Port 9292) – Pflicht, ca. 20 MB",
            Tool.LlamaCpp => "führt GGUF-Modelle aus (CUDA 13 oder 12 je nach Treiber, ohne NVIDIA Vulkan) – ca. 600 MB",
            Tool.ComfyUI => "Bilder erzeugen, für den Bild-MCP – per git mit eigener Python-Umgebung (PyTorch mit CUDA), ca. 6 GB; braucht git und python3-venv",
            Tool.Ffmpeg => "für animierte WEBM-Sticker – Systempaket: sudo apt install ffmpeg",
            Tool.Strata => "schnelle Code-/Agent-Modelle, Installation mit dem install.sh von Strata (Terminalfenster); Modell danach selbst einrichten",
            Tool.ExLlama => "führt EXL3-Modelle aus (nur NVIDIA) – TabbyAPI mit eigener Python-Umgebung (PyTorch mit CUDA) per uv, Terminalfenster, ca. 6 GB",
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

    public string GetName(Tool w) => ToolName(w);
    public static string ToolName(Tool w) => Items.First(x => x.W == w).Name;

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
                if (!Installable(w)) { state[w] = new VersionRow(w, name, inst, null, error); continue; }   // Systempaket
                try
                {
                    // "latest" = stabiler Release (bei llama.cpp v1.x, nicht die taeglichen bNNNNN-Builds);
                    // exllamav3: die Version, die TabbyAPI gerade vorgibt (TabbyAPI selbst hat keine Releases)
                    string? tag = w == Tool.ExLlama ? await ExLlama.LatestAsync(gh) : (await ReleaseAsync(repo))?.Tag;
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
                string exe = SwapClient.Exe;
                if (!File.Exists(exe)) return null;
                string a = await OutputAsync(exe, "--version");
                m = Regex.Match(a, @"version[:\s]+v?(\d+(?:\.\d+)*)", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(a, @"\bv?(\d+(?:\.\d+)+|\d{2,})\b");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Tool.LlamaCpp:
                string srv = Path.Combine(Paths.LlamaCpp, Platform.Exe("llama-server"));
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
                if (FfmpegExe is not string ff || !File.Exists(ff)) return null;
                m = Regex.Match(await OutputAsync(ff, "-version"), @"ffmpeg version n?(\d+(?:\.\d+)*)");
                return m.Success ? m.Groups[1].Value : null;

            case Tool.Strata:
                if (!Setup.StrataPresent()) return null;
                string c = await OutputAsync(Platform.Shell("strata --version"));
                m = Regex.Match(c, @"(\d+\.\d+\.\d+)");
                return m.Success ? "v" + m.Groups[1].Value : null;

            case Tool.ExLlama:
                return Setup.TabbyPresent() ? ExLlama.InstalledVersion() ?? "?" : null;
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
                case Tool.Ffmpeg:
                    if (!Installable(w)) throw new Exception("ffmpeg kommt unter Linux aus dem Systempaket: sudo apt install ffmpeg");
                    await FfmpegAsync();
                    break;
                case Tool.Strata: if (updated) await InstallStrataAsync(); else await StrataAsync(swap); break;
                case Tool.ExLlama: await TabbyAsync(swap, updated); break;
            }
            // Neu installiertes ComfyUI/Strata/exllamav3 (und llama.cpp ohne Neustart): llama-swap neu starten,
            // damit deren Modelle nicht mehr ausgeblendet sind
            if (updated && startSwap && (w is Tool.ComfyUI or Tool.Strata or Tool.ExLlama) && File.Exists(SwapClient.Exe))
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
        // Windows: …_windows_amd64.zip, Linux: …_linux_amd64.tar.gz
        var file = OperatingSystem.IsWindows()
            ? rel.Files.FirstOrDefault(d => d.Name.Contains("windows_amd64") && d.Name.EndsWith(".zip"))
            : rel.Files.FirstOrDefault(d => d.Name.Contains("linux_amd64") && d.Name.EndsWith(".tar.gz"));
        if (file.Url == null) throw new Exception($"keine {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}-Datei im Release " + rel.Tag);
        string archive = await LoadAsync(file.Url, file.Name, file.Size);
        string tmp = Extract(archive);
        string exeName = Platform.Exe("llama-swap");
        string updated = Directory.GetFiles(tmp, exeName, SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new Exception(exeName + " nicht im Archiv");

        ProgressInfo = "beende llama-swap …";
        await StopAllAsync(swap);
        string target = SwapClient.Exe;
        Directory.CreateDirectory(Paths.SwapFolder);
        if (File.Exists(target)) File.Copy(target, target + ".alt", true);          // Sicherung der alten Version
        File.Copy(updated, target, true);
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(updated)!))   // Lizenz und Hinweise mitnehmen
            if (!string.Equals(Path.GetFileName(f), exeName, StringComparison.OrdinalIgnoreCase))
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
        string system = OperatingSystem.IsWindows() ? "win" : "ubuntu";
        if (!rel.Files.Any(d => d.Name.Contains($"-bin-{system}-")))
        {
            Match b = Regex.Match(rel.Text, @"\bb(\d{4,6})\b");
            if (b.Success)
            {
                ProgressInfo = $"suche Build b{b.Groups[1].Value} …";
                Release? build = await ReleaseAsync("ggml-org/llama.cpp", "b" + b.Groups[1].Value);
                if (build != null) rel = build with { Tag = $"{rel.Tag} (b{b.Groups[1].Value})" };
            }
        }
        // Windows: wie installiert CUDA 13, x64 (+ passende CUDA-Laufzeit).
        // Linux: nach Treiber – CUDA 13 bzw. 12 (+ CUDA-Laufzeit), ohne NVIDIA-Treiber Vulkan.
        (string mainPattern, string? cudartPattern, string variant) = await LlamaVariantAsync();
        var main = rel.Files.Where(d => Regex.IsMatch(d.Name, mainPattern)).OrderByDescending(d => d.Name).FirstOrDefault();
        var cudart = cudartPattern == null ? default
            : rel.Files.Where(d => Regex.IsMatch(d.Name, cudartPattern)).OrderByDescending(d => d.Name).FirstOrDefault();
        if (main.Url == null)
            throw new Exception($"Im Release {rel.Tag} gibt es keinen Build „{variant}“. Dateien: "
                                + string.Join(", ", rel.Files.Select(d => d.Name).Where(n => n.Contains(system)).Take(8)));
        string archive1 = await LoadAsync(main.Url, main.Name, main.Size);
        string? archive2 = cudart.Url != null ? await LoadAsync(cudart.Url, cudart.Name, cudart.Size) : null;

        ProgressInfo = "beende llama-swap …";
        await StopAllAsync(swap);
        foreach (Process p in Process.GetProcessesByName("llama-server")) { Platform.Terminate(p, 3000); p.Dispose(); }
        await Task.Delay(1500);

        string folder = Paths.LlamaCpp;
        string old = folder + "_alt";
        string updated = folder + "_neu";
        string serverName = Platform.Exe("llama-server");
        if (Directory.Exists(updated)) Directory.Delete(updated, true);
        ProgressInfo = "entpacke llama.cpp …";
        ExtractTo(archive1, updated);
        // Die Linux-Archive enthalten einen Unterordner: das Programm samt Bibliotheken nach oben holen
        string? server = Directory.GetFiles(updated, serverName, SearchOption.AllDirectories).FirstOrDefault();
        if (server == null) throw new Exception(serverName + " fehlt im neuen Build, alte Version bleibt");
        string binFolder = Path.GetDirectoryName(server)!;
        if (!string.Equals(binFolder, updated, StringComparison.Ordinal))
        {
            string moved = updated + "_bin";
            if (Directory.Exists(moved)) Directory.Delete(moved, true);
            Directory.Move(binFolder, moved);
            Directory.Delete(updated, true);
            Directory.Move(moved, updated);
        }
        if (archive2 != null)
        {
            if (OperatingSystem.IsWindows()) ExtractTo(archive2, updated);
            else
            {
                // CUDA-Laufzeit (libcudart, libcublas …) neben llama-server legen, egal in welchem Unterordner sie liegt
                string rt = updated + "_cudart";
                if (Directory.Exists(rt)) Directory.Delete(rt, true);
                ExtractTo(archive2, rt);
                foreach (string f in Directory.GetFiles(rt, "*", SearchOption.AllDirectories))
                    File.Move(f, Path.Combine(updated, Path.GetFileName(f)), true);
                Directory.Delete(rt, true);
            }
        }
        if (Directory.Exists(folder))
        {
            if (Directory.Exists(old)) Directory.Delete(old, true);
            Directory.Move(folder, old);                // Sicherung: llama.cpp_alt
        }
        Directory.Move(updated, folder);
        File.Delete(archive1);
        if (archive2 != null) File.Delete(archive2);
        if (!start) return;
        ProgressInfo = "starte llama-swap …";
        SwapClient.Launch();
    }

    /// <summary>
    /// Welcher llama.cpp-Build: Muster für das Hauptarchiv, für die CUDA-Laufzeit (null = keine) und ein Name für Meldungen.
    /// </summary>
    private static async Task<(string Main, string? Cudart, string Name)> LlamaVariantAsync()
    {
        if (OperatingSystem.IsWindows())
            return (@"^llama-.*-bin-win-cuda-13[\d.]*-x64\.zip$", @"^cudart-.*win-cuda-13[\d.]*-x64\.zip$", "Windows CUDA 13");
        (int Major, int Minor)? cuda = await SystemInfo.DriverCudaAsync();
        if (cuda is { Major: >= 13 })
            return (@"^llama-.*-bin-ubuntu-cuda-13[\d.]*-x64\.tar\.gz$", @"^cudart-.*ubuntu-cuda-13[\d.]*-x64\.tar\.gz$", "Linux CUDA 13");
        if (cuda is { Major: 12 })
            return (@"^llama-.*-bin-ubuntu-cuda-12[\d.]*-x64\.tar\.gz$", @"^cudart-.*ubuntu-cuda-12[\d.]*-x64\.tar\.gz$", "Linux CUDA 12");
        return (@"^llama-.*-bin-ubuntu-vulkan-x64\.tar\.gz$", null, "Linux Vulkan");
    }

    /// <summary>PyTorch-Paketquelle für ComfyUI unter Linux, passend zum NVIDIA-Treiber.</summary>
    private static async Task<string> TorchIndexAsync()
    {
        (int Major, int Minor)? cuda = await SystemInfo.DriverCudaAsync();
        return cuda is { Major: >= 13 } ? "https://download.pytorch.org/whl/cu130"
             : cuda is { Major: 12 } ? "https://download.pytorch.org/whl/cu128"
             : "https://download.pytorch.org/whl/cpu";
    }

    private async Task ComfyAsync(SwapClient swap)
    {
        ProgressInfo = "entlade ComfyUI …";
        if (SwapClient.ProcessRunning()) await swap.UnloadAsync("comfyui_auto");
        await Task.Delay(3000);
        if (!OperatingSystem.IsWindows())
        {
            // Linux: auf den neuesten Release-Tag wechseln, danach fehlende Python-Pakete nachinstallieren
            Release rel = await ReleaseAsync("comfyanonymous/ComfyUI") ?? throw new Exception("kein Release gefunden");
            ProgressInfo = "ComfyUI wird aktualisiert (Terminalfenster) …";
            string tag = Platform.Quote(rel.Tag);
            int c = await Platform.TerminalAsync(
                "set -e\n" +
                "cd ComfyUI\n" +
                $"git fetch --depth 1 origin tag {tag}\n" +
                $"git checkout -f {tag}\n" +
                "../venv/bin/python -m pip install -r requirements.txt",
                "ComfyUI-Update", Paths.ComfyUI, Paths.Log("comfyui-update.log"));
            if (c != 0) throw new Exception($"Update endete mit Code {c} (Protokoll: Data/Logs/comfyui-update.log, falls kein Terminal da war)");
            return;
        }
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
        else await Task.Run(() => Platform.StopStrata(30000));
        ProgressInfo = OperatingSystem.IsWindows() ? "Strata wird aktualisiert (Konsolenfenster) …" : "Strata wird aktualisiert (Terminalfenster) …";
        int code = await Platform.TerminalAsync("strata update", "Strata-Update", Paths.Root, Paths.Log("strata-update.log"));
        if (code != 0) throw new Exception($"strata update endete mit Code {code}");
    }

    // ------------------------------------------------------------------ Neu installieren

    /// <summary>ComfyUI Portable (NVIDIA) aus dem GitHub-Release nach Tools\ComfyUI, dazu der Zusatzknoten der Rezepte.</summary>
    private async Task InstallComfyAsync()
    {
        if (!OperatingSystem.IsWindows()) { await InstallComfyLinuxAsync(); return; }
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
        bool leftover = ComfyIsLeftover();   // Rest einer Deinstallation: Modelle, eigene Knoten usw. übernehmen
        string? aside = Directory.Exists(Paths.ComfyUI) ? Paths.ComfyUI + "_alt_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") : null;
        if (aside != null) Directory.Move(Paths.ComfyUI, aside);
        Directory.Move(source, Paths.ComfyUI);
        Directory.Delete(disabled, true);
        File.Delete(archive);
        if (leftover) RestoreComfyLeftovers(aside);

        // Zusatzknoten, die Rezepte brauchen (Hochskalieren in Kacheln); eigene Knoten verknüpft CustomNodes.Check
        await RecipeNodesAsync();
        CustomNodes.Check();
    }

    /// <summary>
    /// Linux: ComfyUI (neuester Release-Tag) per git nach Tools/ComfyUI/ComfyUI, eigene Python-Umgebung in Tools/ComfyUI/venv
    /// mit PyTorch passend zum Treiber, dann die Pakete aus requirements.txt. Läuft im Terminalfenster (dauert einige Minuten).
    /// </summary>
    private async Task InstallComfyLinuxAsync()
    {
        if (Setup.FindInPath("git") == null) throw new Exception("git fehlt: sudo apt install git");
        if (Setup.FindInPath("python3") == null) throw new Exception("python3 fehlt: sudo apt install python3 python3-venv");
        Release rel = await ReleaseAsync("comfyanonymous/ComfyUI") ?? throw new Exception("kein Release gefunden");
        string index = await TorchIndexAsync();
        bool leftover = ComfyIsLeftover();   // Rest einer Deinstallation: Modelle, eigene Knoten usw. übernehmen
        string? aside = Directory.Exists(Paths.ComfyUI) ? Paths.ComfyUI + "_alt_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") : null;
        if (aside != null) Directory.Move(Paths.ComfyUI, aside);
        Directory.CreateDirectory(Paths.ComfyUI);
        ProgressInfo = "ComfyUI wird installiert (Terminalfenster, einige Minuten) …";
        int code = await Platform.TerminalAsync(
            "set -e\n" +
            $"git clone --depth 1 --branch {Platform.Quote(rel.Tag)} https://github.com/comfyanonymous/ComfyUI.git ComfyUI\n" +
            "python3 -m venv venv\n" +
            "venv/bin/python -m pip install --upgrade pip\n" +
            $"venv/bin/python -m pip install torch torchvision torchaudio --index-url {index}\n" +
            "venv/bin/python -m pip install -r ComfyUI/requirements.txt",
            "ComfyUI-Installation", Paths.ComfyUI, Paths.Log("comfyui-install.log"));
        if (code != 0 || !Setup.ComfyPresent())
            throw new Exception($"Installation endete mit Code {code}. Fehlt python3-venv? sudo apt install python3-venv " +
                                "(Protokoll: Data/Logs/comfyui-install.log, falls kein Terminal da war)");
        if (leftover) RestoreComfyLeftovers(aside);

        // Zusatzknoten, die Rezepte brauchen (Hochskalieren in Kacheln); eigene Knoten verknüpft CustomNodes.Check
        await RecipeNodesAsync();
        CustomNodes.Check();
    }

    /// <summary>Zusatzknoten der Rezepte: gekacheltes Hochskalieren (MultiDiffusion bzw. Ultimate SD Upscale mit Tile-ControlNet).</summary>
    private async Task RecipeNodesAsync()
    {
        await NodesFromGitHubAsync("Mooshieblob1/ComfyUI-MooshieTiledDiffusion", "ComfyUI-MooshieTiledDiffusion");
        await NodesFromGitHubAsync("ssitu/ComfyUI_UltimateSDUpscale", "ComfyUI_UltimateSDUpscale");
        // Das ZIP enthält das Git-Submodul nicht; bei leerem Ordner lädt der Knoten das Skript beim ersten Start selbst
        Directory.CreateDirectory(Path.Combine(Paths.ComfyUI, "ComfyUI", "custom_nodes", "ComfyUI_UltimateSDUpscale",
                                               "repositories", "ultimate_sd_upscale"));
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
        if (!OperatingSystem.IsWindows())
        {
            // Linux: install.sh von Strata laden und im Terminalfenster ausführen (kann Rückfragen stellen)
            string script = await LoadAsync("https://github.com/Niko1221/Strata/releases/latest/download/install.sh", "strata-install.sh", 0);
            ProgressInfo = "Strata wird installiert (Terminalfenster) …";
            int c = await Platform.TerminalAsync($"sh {Platform.Quote(script)}", "Strata-Installation", Paths.Root,
                                                 Paths.Log("strata-install.log"));
            try { File.Delete(script); } catch { }
            Setup.RefreshPath();
            if (!Setup.StrataPresent()) throw new Exception($"Strata ist nach der Installation nicht zu finden (Code {c}).");
            return;
        }
        ProgressInfo = "Strata wird installiert (Konsolenfenster) …";
        int code = await VisibleAsync("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -Command \"irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex; " +
            "Write-Host ''; Write-Host 'Fertig. Modell einrichten: siehe docs\\install-windows.de.md, Schritt 4 (Datenordner Data\\Strata).'; Read-Host 'Enter schliesst das Fenster'\"",
            Paths.Root);
        Setup.RefreshPath();
        if (!Setup.StrataPresent()) throw new Exception($"Strata ist nach der Installation nicht zu finden (Code {code}).");
    }

    /// <summary>
    /// exllamav3 über TabbyAPI installieren bzw. aktualisieren: uv (astral-sh/uv) nach Tools\uv, TabbyAPI (Zweig main) nach
    /// Tools\TabbyAPI, dann holt uv Python 3.12 und installiert TabbyAPI samt PyTorch (CUDA 13 bzw. 12 je nach Treiber) und
    /// exllamav3 in die venv Tools\TabbyAPI\venv. Bei einem Update bleibt die venv (nur Geändertes wird nachgeladen),
    /// der alte Quelltext liegt danach in TabbyAPI_alt. Läuft sichtbar im Konsolen- bzw. Terminalfenster.
    /// </summary>
    private async Task TabbyAsync(SwapClient swap, bool install)
    {
        (int Major, int Minor)? cuda = await SystemInfo.DriverCudaAsync();
        if (cuda == null)
            throw new Exception("exllamav3 braucht eine NVIDIA-Grafikkarte mit Treiber – nvidia-smi fehlt oder nennt keine CUDA-Version.");
        if (cuda is { Major: < 12 } or { Major: 12, Minor: < 8 })
            throw new Exception($"Der NVIDIA-Treiber kann nur CUDA {cuda.Value.Major}.{cuda.Value.Minor} – exllamav3 braucht mindestens CUDA 12.8. Bitte den Treiber aktualisieren.");
        string extra = cuda.Value.Major >= 13 ? "cu13" : "cu12";

        // uv: klein, wird jedes Mal frisch geladen
        Release uvRelease = await ReleaseAsync("astral-sh/uv") ?? throw new Exception("kein uv-Release gefunden");
        string uvName = OperatingSystem.IsWindows() ? "uv-x86_64-pc-windows-msvc.zip" : "uv-x86_64-unknown-linux-gnu.tar.gz";
        var uvFile = uvRelease.Files.FirstOrDefault(d => d.Name == uvName);
        if (uvFile.Url == null) throw new Exception($"{uvName} fehlt im uv-Release {uvRelease.Tag}");
        string uvTmp = Extract(await LoadAsync(uvFile.Url, uvFile.Name, uvFile.Size));
        string uvExe = Platform.Exe("uv");
        string uvSource = Directory.GetFiles(uvTmp, uvExe, SearchOption.AllDirectories).FirstOrDefault()
                          ?? throw new Exception(uvExe + " nicht im uv-Archiv");
        Directory.CreateDirectory(Paths.Uv);
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(uvSource)!))   // uv und uvx
            File.Copy(f, Path.Combine(Paths.Uv, Path.GetFileName(f)), true);
        Directory.Delete(uvTmp, true);

        // TabbyAPI: Quelltext des Zweigs main
        ProgressInfo = "lade TabbyAPI …";
        string zip = await LoadAsync("https://api.github.com/repos/theroyallab/tabbyAPI/zipball/main", "tabbyAPI.zip", 0);
        string tmp = Extract(zip);
        string source = Directory.GetDirectories(tmp).FirstOrDefault(d => File.Exists(Path.Combine(d, "main.py")))
                        ?? throw new Exception("main.py nicht im TabbyAPI-Archiv");

        if (!install)
        {
            ProgressInfo = "entlade die Modelle …";
            if (SwapClient.ProcessRunning()) await swap.UnloadAsync();
            await Task.Delay(2000);
        }
        string folder = Paths.TabbyApi, old = folder + "_alt";
        if (Directory.Exists(folder))
        {
            if (Directory.Exists(old)) Directory.Delete(old, true);
            Directory.Move(folder, old);
        }
        Directory.Move(source, folder);
        Directory.Delete(tmp, true);
        if (Directory.Exists(Path.Combine(old, "venv")))
        {
            Directory.Move(Path.Combine(old, "venv"), Path.Combine(folder, "venv"));   // Umgebung behalten
            foreach (string f in new[] { "config.yml", "api_tokens.yml" })            // eigene Einstellungen behalten
                if (File.Exists(Path.Combine(old, f))) File.Copy(Path.Combine(old, f), Path.Combine(folder, f), true);
        }

        ProgressInfo = (install ? "exllamav3 wird installiert" : "exllamav3 wird aktualisiert")
                       + (OperatingSystem.IsWindows() ? " (Konsolenfenster, einige Minuten) …" : " (Terminalfenster, einige Minuten) …");
        string check = "import torch, exllamav3, importlib.metadata as m; print(); print('exllamav3', m.version('exllamav3'), '- PyTorch', torch.__version__, '- CUDA:', torch.cuda.is_available())";
        int code;
        if (OperatingSystem.IsWindows())
        {
            // Eigene .cmd-Datei: bei Fehlern bleibt das Fenster offen
            string script = Path.Combine(WorkFolder, "tabby-install.cmd");
            string uv = Path.Combine(Paths.Uv, "uv.exe");
            await File.WriteAllTextAsync(script,
                "@echo off\r\nchcp 65001 >nul\r\n" +
                $"set \"UV_PYTHON_INSTALL_DIR={Path.Combine(Paths.Uv, "python")}\"\r\n" +
                $"set \"UV_CACHE_DIR={Path.Combine(Paths.Uv, "cache")}\"\r\n" +
                "set \"UV_PYTHON_PREFERENCE=only-managed\"\r\n" +
                $"cd /d \"{folder}\"\r\n" +
                $"if not exist venv\\Scripts\\python.exe \"{uv}\" venv --python 3.12 venv || goto error\r\n" +
                // Bis zu drei Versuche: Unter Windows meldet uv gelegentlich "Zugriff verweigert" beim Umbenennen im Cache
                // (Virenscanner prüft gerade frisch entpackte Dateien); Geladenes bleibt im Cache, der nächste Versuch ist schnell
                "set tries=0\r\n:install\r\nset /a tries+=1\r\n" +
                $"\"{uv}\" pip install --python venv\\Scripts\\python.exe \".[{extra}]\" && goto installed\r\n" +
                "if %tries% geq 3 goto error\r\n" +
                "echo.\r\necho Fehler beim Installieren - neuer Versuch in 5 Sekunden (%tries% von 3 fehlgeschlagen) ...\r\n" +
                "ping -n 6 127.0.0.1 >nul\r\ngoto install\r\n:installed\r\n" +   // 5 s warten, auch ohne Konsoleneingabe
                $"venv\\Scripts\\python.exe -c \"{check}\" || goto error\r\n" +
                "exit /b 0\r\n" +
                ":error\r\necho.\r\necho Installation fehlgeschlagen - Fenster schliesst nach Tastendruck.\r\npause >nul\r\nexit /b 1\r\n",
                new UTF8Encoding(false));
            code = await Platform.TerminalAsync($"\"{script}\"", "exllamav3-Installation", folder, Paths.Log("exllamav3-install.log"));
            try { File.Delete(script); } catch { }
        }
        else
        {
            string uv = Platform.Quote(Path.Combine(Paths.Uv, "uv"));
            code = await Platform.TerminalAsync(
                "set -e\n" +
                $"export UV_PYTHON_INSTALL_DIR={Platform.Quote(Path.Combine(Paths.Uv, "python"))}\n" +
                $"export UV_CACHE_DIR={Platform.Quote(Path.Combine(Paths.Uv, "cache"))}\n" +
                "export UV_PYTHON_PREFERENCE=only-managed\n" +
                $"[ -x venv/bin/python ] || {uv} venv --python 3.12 venv\n" +
                // bis zu drei Versuche, wie unter Windows
                "for i in 1 2 3; do\n" +
                $"  {uv} pip install --python venv/bin/python '.[{extra}]' && break\n" +
                "  [ \"$i\" = 3 ] && exit 1\n" +
                "  echo; echo \"Fehler beim Installieren - neuer Versuch in 5 Sekunden ($i von 3 fehlgeschlagen) ...\"; sleep 5\n" +
                "done\n" +
                $"venv/bin/python -c \"{check}\"",
                "exllamav3-Installation", folder, Paths.Log("exllamav3-install.log"));
        }
        if (code != 0 || !Setup.TabbyPresent() || ExLlama.InstalledVersion() == null)
            throw new Exception($"Die Installation endete mit Code {code}." +
                                (OperatingSystem.IsWindows() ? "" : " Protokoll: Data/Logs/exllamav3-install.log, falls kein Terminal da war.") +
                                (Directory.Exists(old) ? " Der alte Stand liegt in Tools\\TabbyAPI_alt." : ""));
        Directory.CreateDirectory(Paths.Exl3Models);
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

    /// <summary>Archiv (.zip oder .tar.gz) in einen neuen Ordner im Arbeitsordner entpacken und löschen.</summary>
    private static string Extract(string archive)
    {
        string name = Path.GetFileName(archive);
        name = name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? name[..^7] : Path.GetFileNameWithoutExtension(name);
        string target = Path.Combine(WorkFolder, name);
        if (Directory.Exists(target)) Directory.Delete(target, true);
        ExtractTo(archive, target);
        File.Delete(archive);
        return target;
    }

    /// <summary>.zip oder .tar.gz entpacken. Bei .tar.gz bleiben Ausführungsrechte und symbolische Links (Linux-Bibliotheken) erhalten.</summary>
    private static void ExtractTo(string archive, string target)
    {
        Directory.CreateDirectory(target);
        if (archive.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || archive.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream fs = File.OpenRead(archive);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            System.Formats.Tar.TarFile.ExtractToDirectory(gz, target, true);
        }
        else ZipFile.ExtractToDirectory(archive, target, true);
    }

    private static Task<string> OutputAsync(string file, string arguments, int ms = 20000) =>
        OutputAsync(new ProcessStartInfo(file, arguments), ms);

    private static async Task<string> OutputAsync(ProcessStartInfo psi, int ms = 20000)
    {
        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.CreateNoWindow = true;
        using Process p = Process.Start(psi) ?? throw new Exception(psi.FileName + " startet nicht");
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
