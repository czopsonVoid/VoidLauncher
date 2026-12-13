using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

partial class Main
{
    // Nazwę repozytorium wpisuje GitHub podczas budowania
    static readonly string UpdateRepo = System.Reflection.Assembly.GetExecutingAssembly()
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "";
    const string Api = "https://api.modrinth.com/v2";

    async Task<JsonElement> Json(string url) => JsonDocument.Parse(await http.GetStringAsync(url)).RootElement;

    async Task Extra(string cmd, string v, Func<string, string> get)
    {
        switch (cmd)
        {
            case "search":
                var loader = Game(v) == "1.8.9" ? "legacy-fabric" : "fabric";
                var type = get("type") is "resourcepack" or "shader" ? get("type") : "mod";
                var filter = type == "mod" ? $"[\"categories:{loader}\"]," : "";
                var facets = $"[{filter}[\"versions:{Game(v)}\"],[\"project_type:{type}\"]]";
                var found = await Json($"{Api}/search?limit=15&query={Uri.EscapeDataString(get("q"))}&facets={Uri.EscapeDataString(facets)}");
                Send(new { type = "found", hits = found.GetProperty("hits") }); break;
            case "install":
                if (get("type") is "resourcepack" or "shader") { await InstallExtra(get("id"), v, get("type")); break; }
                if (!await Install(get("id"), v, "")) Status("Brak tego moda dla wersji " + v);
                else Status("Zainstalowano.");
                SendMods(v); break;
            case "pack": await Pack(v, get("name")); SendMods(v); break;
            case "optOff":
                foreach (var f in Directory.GetFiles(Mods(v), "opt-*.jar")) File.Move(f, f + ".disabled", true);
                SendMods(v); break;
            case "optOn":
                foreach (var f in Directory.GetFiles(Mods(v), "opt-*.disabled")) File.Move(f, f[..^9], true);
                await Pack(v, "opt"); SendMods(v); break;
            case "toggle":
                var file = Path.Combine(Mods(v), Path.GetFileName(get("file")));
                File.Move(file, file.EndsWith(".disabled") ? file[..^9] : file + ".disabled", true);
                SendMods(v); break;
            case "skin": await SendSkin(); break;
            case "music": SendMusic(); break;
            case "pickMusic":
                using (var d = new OpenFileDialog { Filter = "Muzyka (*.mp3)|*.mp3", Multiselect = true })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        foreach (var f in d.FileNames) File.Copy(f, Path.Combine(MusicDir, Path.GetFileName(f)), true);
                SendMusic(); break;
            case "clearMusic":
                Send(new { type = "music", urls = Array.Empty<string>() });
                await Task.Delay(300);
                foreach (var f in Directory.GetFiles(MusicDir)) File.Delete(f);
                break;
            case "folder": Directory.CreateDirectory(Instance(v)); Process.Start(new ProcessStartInfo(Instance(v)) { UseShellExecute = true }); break;
            case "repair": DeleteBroken(Path.Combine(Root, "shared")); File.Delete(Path.Combine(Instance(v), "ready")); File.Delete(Path.Combine(Instance(v), "opt.ready")); Status("Przy następnym starcie sprawdzę wszystkie pliki."); break;
            case "offline":
                if (get("on") != "True") { await Restore(); break; }
                if (!File.Exists(Saved)) { Status("Najpierw raz zaloguj się przez Microsoft."); break; }
                var p = System.Text.Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Saved), null, DataProtectionScope.CurrentUser)).Split('|');
                online = false; session = CmlLib.Core.Auth.MSession.CreateOfflineSession(p[0]); session.UUID = p[1];
                Send(new { type = "user", name = p[0], mode = "Tryb offline" }); break;
            case "alias":
                if (!File.Exists(Saved)) { Status("Najpierw zaloguj się na konto premium."); break; }
                var nick = get("name").Trim();
                if (nick == "") { await Restore(); break; }
                if (!System.Text.RegularExpressions.Regex.IsMatch(nick, "^[A-Za-z0-9_]{3,16}$")) { Status("Nick: 3–16 znaków, litery bez polskich, cyfry lub _."); break; }
                var hash = MD5.HashData(System.Text.Encoding.UTF8.GetBytes("OfflinePlayer:" + nick));
                hash[6] = (byte)((hash[6] & 0x0f) | 0x30); hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
                online = false; session = CmlLib.Core.Auth.MSession.CreateOfflineSession(nick);
                session.UUID = Convert.ToHexString(hash).ToLowerInvariant();
                Send(new { type = "user", name = nick, mode = "Konto offline" }); Status("Grasz jako " + nick); break;
            case "bg": SendBg(); break;
            case "clearBg": foreach (var old in Directory.GetFiles(Root, "tlo.*")) File.Delete(old); SendBg(); break;
            case "pickBg":
                using (var d = new OpenFileDialog { Filter = "Obrazy|*.png;*.jpg;*.jpeg;*.webp" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        foreach (var old in Directory.GetFiles(Root, "tlo.*")) File.Delete(old);
                        File.Copy(d.FileName, Path.Combine(Root, "tlo" + Path.GetExtension(d.FileName).ToLowerInvariant()), true);
                    }
                SendBg(); break;
            case "discord":
                rpc?.Dispose(); rpc = null;
                var appId = get("id").Trim();
                if (appId.Length > 15 && appId.All(char.IsDigit)) { rpc = new DiscordRPC.DiscordRpcClient(appId); rpc.Initialize(); Presence("W launcherze"); }
                break;
            case "upload": await Upload(get("variant")); break;
        }
    }

    DiscordRPC.DiscordRpcClient? rpc;
    void Presence(string text) => rpc?.SetPresence(new DiscordRPC.RichPresence { Details = text, Timestamps = DiscordRPC.Timestamps.Now });
    static string MusicDir => Directory.CreateDirectory(Path.Combine(Root, "muzyka")).FullName;

    async Task SendIcons(string v)
    {
        try
        {
            var files = Directory.GetFiles(Mods(v), "*.jar*").ToDictionary(f => Path.GetFileName(f), f => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(f))).ToLowerInvariant());
            if (files.Count == 0) return;
            var body = new StringContent(JsonSerializer.Serialize(new { hashes = files.Values, algorithm = "sha1" }), System.Text.Encoding.UTF8, "application/json");
            using var res = await http.PostAsync($"{Api}/version_files", body);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var ids = new Dictionary<string, string>();
            foreach (var hit in doc.RootElement.EnumerateObject()) ids[hit.Name] = hit.Value.GetProperty("project_id").GetString()!;
            if (ids.Count == 0) return;
            var projects = await Json($"{Api}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(ids.Values.Distinct()))}");
            var icons = projects.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!, x => x.GetProperty("icon_url").GetString() ?? "");
            Send(new { type = "icons", icons = files.Where(f => ids.ContainsKey(f.Value)).ToDictionary(f => f.Key, f => icons.GetValueOrDefault(ids[f.Value], "")) });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException) { }
    }

    void SendBg()
    {
        var file = Directory.GetFiles(Root, "tlo.*").FirstOrDefault();
        Send(new { type = "bg", url = file == null ? "" : new Uri(file).AbsoluteUri + "?" + DateTime.Now.Ticks });
    }

    void SendMusic()
    {
        var old = Path.Combine(Root, "muzyka.mp3");
        if (File.Exists(old)) File.Move(old, Path.Combine(MusicDir, "muzyka.mp3"), true);
        Send(new { type = "music", urls = Directory.GetFiles(MusicDir, "*.mp3").Select(f => new Uri(f).AbsoluteUri) });
    }

    async Task Pack(string v, string name)
    {
        try
        {
            string[] ids = name == "opt" ? ["sodium", "lithium", "ferrite-core", "entityculling", "immediatelyfast"] : ["sodium", "iris"];
            var missing = new List<string>();
            foreach (var id in ids)
            {
                Status("Sprawdzam mod: " + id);
                if (!await Install(id, v, name == "opt" ? "opt-" : "")) missing.Add(id);
            }
            if (name == "opt") File.WriteAllText(Path.Combine(Instance(v), "opt.ready"), "");
            Status(missing.Count == 0 ? "Paczka gotowa." : $"Niedostępne dla {v}: {string.Join(", ", missing)}");
        }
        catch (HttpRequestException) { Status("Nie udało się pobrać modów. Sprawdź internet."); }
    }

    static string Game(string v) => v.Split('@')[0];

    async Task InstallExtra(string project, string v, string type)
    {
        var list = await Json($"{Api}/project/{project}/version?game_versions={Uri.EscapeDataString($"[\"{Game(v)}\"]")}");
        if (list.GetArrayLength() == 0) { Status("Brak tej paczki dla wersji " + Game(v)); return; }
        var files = list[0].GetProperty("files").EnumerateArray().ToArray();
        var f = files.FirstOrDefault(i => i.GetProperty("primary").GetBoolean());
        if (f.ValueKind == JsonValueKind.Undefined) f = files[0];
        Status("Pobieram…");
        var data = await http.GetByteArrayAsync(f.GetProperty("url").GetString());
        if (!Convert.ToHexString(SHA1.HashData(data)).Equals(f.GetProperty("hashes").GetProperty("sha1").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Uszkodzony plik.");
        var dir = Directory.CreateDirectory(Path.Combine(Instance(v), type == "shader" ? "shaderpacks" : "resourcepacks")).FullName;
        File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(f.GetProperty("filename").GetString()!)), data);
        if (type == "shader") await Pack(v, "shader");
        Status("Zainstalowano. Włącz w grze w opcjach grafiki lub paczek zasobów.");
    }

    readonly System.Collections.Concurrent.ConcurrentQueue<string> lines = new();
    System.Windows.Forms.Timer? logTimer;
    void StartLog()
    {
        if (logTimer != null) return;
        logTimer = new() { Interval = 500 };
        logTimer.Tick += (_, _) =>
        {
            var batch = new List<string>();
            while (batch.Count < 300 && lines.TryDequeue(out var line)) batch.Add(line);
            if (batch.Count > 0) Send(new { type = "log", lines = batch });
        };
        logTimer.Start();
    }

    async Task<bool> Install(string project, string v, string prefix)
    {
        var loader = Game(v) == "1.8.9" ? "legacy-fabric" : "fabric";
        var list = await Json($"{Api}/project/{project}/version?loaders={Uri.EscapeDataString($"[\"{loader}\"]")}&game_versions={Uri.EscapeDataString($"[\"{Game(v)}\"]")}");
        if (list.GetArrayLength() == 0) return false;
        var mod = list[0];
        var id = mod.GetProperty("project_id").GetString()!;

        var indexFile = Path.Combine(Instance(v), "mody.json");
        Dictionary<string, string> Index() => File.Exists(indexFile)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(indexFile))! : new();
        if (Index().TryGetValue(id, out var old) &&
            (File.Exists(Path.Combine(Mods(v), old)) || File.Exists(Path.Combine(Mods(v), old + ".disabled")))) return true;

        var files = mod.GetProperty("files").EnumerateArray().ToArray();
        var f = files.FirstOrDefault(x => x.GetProperty("primary").GetBoolean());
        if (f.ValueKind == JsonValueKind.Undefined) f = files[0];
        var data = await http.GetByteArrayAsync(f.GetProperty("url").GetString());
        if (!Convert.ToHexString(SHA1.HashData(data)).Equals(f.GetProperty("hashes").GetProperty("sha1").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Uszkodzony plik moda.");
        var fileName = prefix + Path.GetFileName(f.GetProperty("filename").GetString()!);
        File.WriteAllBytes(Path.Combine(Mods(v), fileName), data);
        var index = Index(); index[id] = fileName;
        File.WriteAllText(indexFile, JsonSerializer.Serialize(index));

        foreach (var d in mod.GetProperty("dependencies").EnumerateArray())
            if (d.GetProperty("dependency_type").GetString() == "required" && d.GetProperty("project_id").GetString() is string dep)
                await Install(dep, v, "");
        return true;
    }

    HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        if (!online || string.IsNullOrEmpty(session?.AccessToken)) throw new Exception("Skórki wymagają logowania online.");
        var r = new HttpRequestMessage(method, "https://api.minecraftservices.com/minecraft/profile" + path);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return r;
    }

    async Task SendSkin()
    {
        using var res = await http.SendAsync(Authorized(HttpMethod.Get, ""));
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var skin = doc.RootElement.GetProperty("skins").EnumerateArray().FirstOrDefault(s => s.GetProperty("state").GetString() == "ACTIVE");
        if (skin.ValueKind != JsonValueKind.Undefined)
            Send(new { type = "skin", url = skin.GetProperty("url").GetString()!.Replace("http://", "https://"), slim = skin.GetProperty("variant").GetString() == "SLIM" });
    }

    async Task Upload(string variant)
    {
        using var d = new OpenFileDialog { Filter = "Skórka (*.png)|*.png" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var req = Authorized(HttpMethod.Post, "/skins");
        req.Content = new MultipartFormDataContent
        {
            { new StringContent(variant), "variant" },
            { new ByteArrayContent(File.ReadAllBytes(d.FileName)) { Headers = { ContentType = new("image/png") } }, "file", "skin.png" }
        };
        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode) throw new Exception("Nie udało się zmienić skórki (PNG 64×64).");
        Status("Skórka zmieniona."); await SendSkin();
    }

    async Task Update()
    {
        if (UpdateRepo == "") return;
        try
        {
            var r = await Json($"https://api.github.com/repos/{UpdateRepo}/releases/latest");
            var latest = Version.Parse(r.GetProperty("tag_name").GetString()!.TrimStart('v'));
            if (latest <= Version.Parse(Application.ProductVersion.Split('+')[0])) return;
            Status($"Aktualizuję do wersji {latest}…");
            var asset = r.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString() == "VoidLauncher-Setup.exe");
            var exe = Path.Combine(Path.GetTempPath(), "VoidLauncher-Setup.exe");
            File.WriteAllBytes(exe, await http.GetByteArrayAsync(asset.GetProperty("browser_download_url").GetString()));
            Process.Start(new ProcessStartInfo(exe, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            Close();
        }
        catch (Exception ex) { Status("Nie sprawdzono aktualizacji: " + ex.Message); }
    }
}
