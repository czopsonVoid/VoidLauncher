using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.ProcessBuilder;
using Microsoft.Web.WebView2.WinForms;

static class Start
{
    // okno i WebView2 wymagają wątku STA
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new global::Main());
    }
}

partial class Main : Form
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".voidlauncher");
    static readonly string Saved = Path.Combine(Root, "konto.dat");
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly HttpClient http = new();
    MSession? session;
    bool online;
    bool busy;

    public Main()
    {
        Text = "Void Launcher"; var area = Screen.PrimaryScreen!.WorkingArea;
        ClientSize = new Size(Math.Min(1280, area.Width), Math.Min(800, area.Height));
        StartPosition = FormStartPosition.CenterScreen; FormBorderStyle = FormBorderStyle.None;
        Controls.Add(web);
        MaximizedBounds = Screen.PrimaryScreen!.WorkingArea;
        WindowState = FormWindowState.Maximized;
        Load += async (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Root);
                HttpLog.Start(line => lines.Enqueue(line));
                http.DefaultRequestHeaders.UserAgent.ParseAdd("VoidLauncher/1.1");
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Root, "webview"),
                    new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.Settings.IsNonClientRegionSupportEnabled = true;
                web.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    var message = e.WebMessageAsJson;
                    BeginInvoke(new Action(async () => await Handle(message)));
                };
                web.CoreWebView2.NavigationCompleted += async (_, _) => { Send(new { type = "ver", v = Application.ProductVersion.Split('+')[0] }); await Restore(); if (session == null) Send(new { type = "user", name = "", mode = "" }); await Update(); };
                web.CoreWebView2.Navigate(new Uri(Path.Combine(AppContext.BaseDirectory, "ui.html")).AbsoluteUri);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); Close(); }
        };
    }

    void Send(object o) => web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o));
    void Status(string t) => Send(new { type = "status", text = t });

    // Offline działa tylko dla konta, które wcześniej potwierdziło zakup gry.
    async Task Restore()
    {
        try { await Verify(await JELoginHandlerBuilder.BuildDefault().AuthenticateSilently()); }
        catch
        {
            if (!File.Exists(Saved)) return;
            try
            {
                var p = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Saved), null, DataProtectionScope.CurrentUser)).Split('|');
                online = false; session = MSession.CreateOfflineSession(p[0]); session.UUID = p[1];
                Send(new { type = "user", name = p[0], mode = "Tryb offline" });
            }
            catch { Status("Zaloguj się ponownie."); }
        }
    }

    async Task Verify(MSession s)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.AccessToken);
        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode) throw new Exception("Na tym koncie nie znaleziono Minecraft Java.");
        session = s; online = true;
        File.WriteAllBytes(Saved, ProtectedData.Protect(Encoding.UTF8.GetBytes($"{s.Username}|{s.UUID}"), null, DataProtectionScope.CurrentUser));
        Send(new { type = "user", name = s.Username, mode = "Konto Microsoft" });
    }

    static string Instance(string v) => Path.Combine(Root, "instances", v);
    static string Mods(string v) => Directory.CreateDirectory(Path.Combine(Instance(v), "mods")).FullName;
    void SendMods(string v)
    {
        Send(new { type = "mods", files = Directory.GetFiles(Mods(v), "*.jar*").Select(Path.GetFileName) });
        _ = SendIcons(v);
    }

    async Task Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            string Get(string k) => m.TryGetProperty(k, out var x) ? x.ToString() : "";
            var v = Get("version");
            switch (Get("cmd"))
            {
                case "min": WindowState = FormWindowState.Minimized; break;
                case "close": Close(); break;
                case "max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                case "login":
                    var h = JELoginHandlerBuilder.BuildDefault();
                    await Verify(await h.AuthenticateInteractively()); break;
                case "logout":
                    await JELoginHandlerBuilder.BuildDefault().Signout();
                    File.Delete(Saved); session = null;
                    Send(new { type = "user", name = "", mode = "" }); break;
                case "mods": SendMods(v); break;
                case "addMods":
                    using (var d = new OpenFileDialog { Filter = "Mody (*.jar)|*.jar", Multiselect = true })
                        if (d.ShowDialog(this) == DialogResult.OK)
                            foreach (var f in d.FileNames) File.Copy(f, Path.Combine(Mods(v), Path.GetFileName(f)), true);
                    SendMods(v); break;
                case "delMod": File.Delete(Path.Combine(Instance(v), "opt.ready")); File.Delete(Path.Combine(Mods(v), Path.GetFileName(Get("file")))); SendMods(v); break;
                case "play": if (Get("opt") == "True" && !File.Exists(Path.Combine(Instance(v), "opt.ready"))) await Pack(v, "opt"); await Play(v, int.Parse(Get("ram"))); break;
                default: await Extra(Get("cmd"), v, Get); break;
            }
        }
        catch (Exception ex)
        {
            Status("Błąd: " + ex.Message + " (szczegóły w Konsoli)");
            lines.Enqueue(ex.ToString()); StartLog();
        }
    }

    // urwane pobieranie zostawia niepełny .jar, który trzeba pobrać od nowa
    static void DeleteBroken(string shared)
    {
        if (!Directory.Exists(shared)) return;
        foreach (var file in Directory.EnumerateFiles(shared, "*.jar", SearchOption.AllDirectories).ToList())
        {
            try { using var zip = System.IO.Compression.ZipFile.OpenRead(file); _ = zip.Entries.Count; }
            catch (InvalidDataException) { File.Delete(file); }
        }
    }

    // Pliki lwjgl-platform z Legacy Fabric nie leżą na serwerze Mojang,
    // więc pobieramy je z serwerów Legacy Fabric tam, gdzie szuka ich launcher
    async Task FixLibraries(string profile, string libraries)
    {
        using var doc = JsonDocument.Parse(profile);
        foreach (var lib in doc.RootElement.GetProperty("libraries").EnumerateArray())
        {
            var parts = lib.GetProperty("name").GetString()!.Split(':');
            if (parts.Length < 3 || parts[1] != "lwjgl-platform" || !parts[2].Contains("legacyfabric")) continue;
            var folder = $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}";
            var file = $"{parts[1]}-{parts[2]}-natives-windows.jar";
            var dir = Directory.CreateDirectory(Path.Combine(libraries, folder.Replace('/', Path.DirectorySeparatorChar))).FullName;
            var target = Path.Combine(dir, file);
            if (!File.Exists(target))
            {
                var repos = new List<string> { "https://maven.legacyfabric.net/", "https://repo.legacyfabric.net/legacyfabric/", "https://repo.legacyfabric.net/repository/legacyfabric/" };
                if (lib.TryGetProperty("url", out var u)) repos.Insert(0, u.GetString()!.TrimEnd('/') + "/");
                foreach (var repo in repos)
                {
                    using var response = await http.GetAsync($"{repo}{folder}/{file}");
                    if (!response.IsSuccessStatusCode) continue;
                    await File.WriteAllBytesAsync(target, await response.Content.ReadAsByteArrayAsync());
                    break;
                }
                if (!File.Exists(target)) throw new Exception("Serwer Legacy Fabric nie udostępnia teraz pliku " + file + ". Spróbuj później.");
            }
            File.Copy(target, Path.Combine(dir, $"{parts[1]}-{parts[2]}.jar"), true);
        }
    }

    // LWJGL 2 szuka nazw lwjgl64.dll i OpenAL64.dll
    static void ExtractNatives(string libraries, string natives)
    {
        var root = Path.Combine(libraries, "org", "lwjgl", "lwjgl", "lwjgl-platform");
        if (!Directory.Exists(root)) return;
        Directory.CreateDirectory(natives);
        foreach (var jar in Directory.GetFiles(root, "*legacyfabric*-natives-windows.jar", SearchOption.AllDirectories))
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(jar);
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                var names = new List<string> { entry.Name };
                var lower = entry.Name.ToLowerInvariant();
                if (lower.Contains("amd64") || lower.Contains("x64"))
                {
                    if (lower.Contains("lwjgl")) names.Add("lwjgl64.dll");
                    if (lower.Contains("openal")) names.Add("OpenAL64.dll");
                }
                foreach (var name in names)
                {
                    using var source = entry.Open();
                    using var output = File.Create(Path.Combine(natives, name));
                    source.CopyTo(output);
                }
            }
        }
    }

    async Task Play(string v, int gb)
    {
        if (session == null) { Status("Najpierw zaloguj się kontem Microsoft."); return; }
        if (busy) return;
        busy = true;
        try
        {
            Status("Przygotowuję Fabric " + v + "…");
            var cache = Path.Combine(Instance(v), "fabric.json");
            Directory.CreateDirectory(Instance(v));
            string profile, id;
            // szybki start: gdy wersja raz się zainstalowała, nie sprawdzamy jej od nowa
            var ready = Path.Combine(Instance(v), "ready");
            var fast = File.Exists(ready) && File.Exists(cache);
            if (fast)
            {
                profile = File.ReadAllText(cache);
                id = JsonDocument.Parse(profile).RootElement.GetProperty("id").GetString()!;
            }
            else try
            {
                // 1.8.9 obsługuje osobny projekt Legacy Fabric
                var meta = Game(v) == "1.8.9" ? "https://meta.legacyfabric.net" : "https://meta.fabricmc.net";
                var url = $"{meta}/v2/versions/loader/{Game(v)}";
                using var list = JsonDocument.Parse(await http.GetStringAsync(url));
                if (list.RootElement.GetArrayLength() == 0) throw new Exception("Fabric nie obsługuje jeszcze tej wersji.");
                var loader = list.RootElement[0].GetProperty("loader").GetProperty("version").GetString();
                profile = await http.GetStringAsync($"{url}/{loader}/profile/json");
                id = JsonDocument.Parse(profile).RootElement.GetProperty("id").GetString()!;
                File.WriteAllText(cache, profile);
            }
            catch (HttpRequestException) when (File.Exists(cache))
            {
                profile = File.ReadAllText(cache);
                id = JsonDocument.Parse(profile).RootElement.GetProperty("id").GetString()!;
            }

            var shared = Path.Combine(Root, "shared");
            var path = new MinecraftPath(Instance(v))
            {
                Versions = Path.Combine(shared, "versions"), Library = Path.Combine(shared, "libraries"),
                Assets = Path.Combine(shared, "assets"), Runtime = Path.Combine(shared, "runtime")
            };
            var dir = Directory.CreateDirectory(Path.Combine(path.Versions, id)).FullName;
            if (Game(v) == "1.8.9")
                try { await FixLibraries(profile, path.Library); }
                catch (HttpRequestException) { Status("Nie udało się pobrać biblioteki (brak sieci?)."); }
            File.WriteAllText(Path.Combine(dir, id + ".json"), profile);

            var launcher = new MinecraftLauncher(path);
            launcher.FileProgressChanged += (_, e) => BeginInvoke(() => Status($"Pobieram pliki: {e.ProgressedTasks}/{e.TotalTasks}"));
            // bez internetu uruchamiamy to, co już jest na dysku
            if (!fast)
                for (var n = 1; n <= 3; n++)
                {
                    try { await launcher.InstallAsync(id); File.WriteAllText(ready, id); break; }
                    catch (Exception ex) when (n < 3) { DeleteBroken(shared); Status($"Błąd pobierania ({ex.Message}). Próba {n + 1}/3…"); await Task.Delay(2000 * n); }
                    catch (HttpRequestException) { Status("Brak sieci, używam pobranych plików…"); }
                }
            var options = new MLaunchOption { Session = session, MaximumRamMb = gb * 1024 };
            System.Diagnostics.Process process;
            try { process = await launcher.BuildProcessAsync(id, options); }
            catch (Exception ex) when (ex is not HttpRequestException)
            {
                Status("Naprawiam uszkodzone pliki…");
                File.Delete(ready);
                DeleteBroken(shared);
                await launcher.InstallAsync(id);
                process = await launcher.BuildProcessAsync(id, options);
            }
            if (Game(v) == "1.8.9")
            {
                var args = process.StartInfo.Arguments + " " + string.Join(" ", process.StartInfo.ArgumentList);
                var match = System.Text.RegularExpressions.Regex.Match(args, "java\\.library\\.path=\"?([^\"]+?)\"?(?=\\s+-|\\s*$)");
                ExtractNatives(path.Library, match.Success ? match.Groups[1].Value : Path.Combine(path.Versions, id, "natives"));
            }
            process.EnableRaisingEvents = true;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = process.StartInfo.RedirectStandardError = true;
            process.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
            process.Exited += (_, _) => BeginInvoke(new Action(() =>
            {
                // po błędzie następny start sprawdzi wszystkie pliki
                if (process.ExitCode != 0) File.Delete(ready);
                Send(new { type = "game", running = false });
                Status(process.ExitCode == 0 ? "Gra zamknięta." : "Gra zakończyła się błędem. Sprawdź zakładkę Konsola.");
                Presence("W launcherze");
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Maximized;
            }));
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            StartLog();
            Send(new { type = "game", running = true });
            Presence("Gra w Minecraft " + Game(v));
            Status("Gra uruchomiona.");
        }
        finally { busy = false; }
    }
}
