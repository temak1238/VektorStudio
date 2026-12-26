using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VektorStudio.Core;

/// <param name="Temperature">0 = immer dasselbe Ergebnis, höher = freier (Fotos).</param>
/// <param name="MaxLength">Höchstzahl der Tokens; danach wird die SVG geschlossen, wie sie ist.</param>
public sealed record ConvertOptions(double Temperature = 0, int MaxLength = 30000, long Seed = 0);

/// <summary>Auftrag auf dem Server. Lässt sich nach einem Verbindungsabbruch oder Neustart der App weiterverfolgen.</summary>
public sealed record ServerJob(string PromptId, string ClientId);

/// <param name="Model">Modelldatei auf dem Server; null = fehlt.</param>
public sealed record ServerState(string ComfyVersion, bool HasNode, string? Model)
{
    public bool Ready => HasNode && Model != null;
}

public enum JobPhase { Upload, Queued, Running, Offline }

/// <param name="Ahead">Aufträge davor in der Warteschlange.</param>
/// <param name="Preview">Bisheriger Stand der SVG.</param>
public sealed record JobProgress(JobPhase Phase, int Ahead = 0, string? Preview = null);

/// <summary>Der Auftrag ist auf dem Server gescheitert oder verschwunden; weiterverfolgen lohnt nicht.</summary>
public sealed class JobFailedException(string message) : Exception(message);

/// <summary>Bild → SVG mit den Nodes aus ComfyUI-UnlimitedSVG, über die ComfyUI-Weiterleitung von SwarmUI oder direkt über ComfyUI.</summary>
public sealed class ComfyClient : IDisposable
{
    public const string LoaderNode = "UnlimitedSVGLoader", ConvertNode = "UnlimitedSVGImageToSVG";
    private const string SwarmPath = "/ComfyBackendDirect";

    private readonly HttpClient _http;
    private string? _api;
    private string? _model;

    /// <summary>Abstand der Statusabfragen.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>So lange darf der Server am Stück unerreichbar sein.</summary>
    public TimeSpan OfflineLimit { get; init; } = TimeSpan.FromMinutes(3);

    public string BaseUrl { get; }

    public ComfyClient(string server)
    {
        BaseUrl = Normalize(server) ?? throw new ArgumentException("Die Serveradresse ist ungültig.");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>„192.168.1.5:7801“ → „http://192.168.1.5:7801“; null = keine brauchbare Adresse.</summary>
    public static string? Normalize(string? server)
    {
        string s = (server ?? "").Trim().TrimEnd('/');
        if (s == "") return null;
        if (!s.Contains("://")) s = "http://" + s;
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host != "" ? s : null;
    }

    /// <summary>Verbindung und Voraussetzungen prüfen.</summary>
    public async Task<ServerState> CheckAsync(CancellationToken ct = default)
    {
        JsonNode? stats = null;
        _api = null;
        foreach (string api in new[] { BaseUrl + SwarmPath, BaseUrl })
        {
            using var r = await _http.GetAsync(api + "/system_stats", ct);
            if (!r.IsSuccessStatusCode) continue;
            try { stats = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)); }
            catch (JsonException) { continue; }
            if (stats?["system"] is JsonObject) { _api = api; break; }
        }
        if (_api == null) throw new InvalidOperationException("Unter dieser Adresse antwortet weder SwarmUI mit laufendem ComfyUI-Backend noch ComfyUI.");
        string version = stats!["system"]!["comfyui_version"]?.ToString() ?? "?";

        bool node = (await GetAsync($"object_info/{ConvertNode}", ct))?[ConvertNode] != null;
        var spec = (await GetAsync($"object_info/{LoaderNode}", ct))?[LoaderNode]?["input"]?["required"]?["model_name"] as JsonArray;
        // neuere ComfyUI: ["COMBO", {options: […]}], ältere: [[…]]
        var names = (spec?.Count > 1 ? spec[1]?["options"] as JsonArray : null) ?? (spec?.Count > 0 ? spec[0] as JsonArray : null);
        _model = names?.Select(n => n?.ToString() ?? "").FirstOrDefault(n => n.Replace("-", "_").Contains("unlimited_svg", StringComparison.OrdinalIgnoreCase));
        return new(version, node, _model);
    }

    /// <summary>Bild hochladen und Auftrag einreihen.</summary>
    /// <param name="started">Kommt, sobald der Server den Auftrag hat.</param>
    /// <returns>Bereinigte SVG.</returns>
    public async Task<string> ConvertAsync(byte[] png, ConvertOptions options, Action<ServerJob>? started, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        if (_api == null || _model == null)
            if (!(await CheckAsync(ct)).Ready) throw new InvalidOperationException("Auf dem Server fehlen die SVG-Nodes oder das Modell.");
        progress?.Report(new(JobPhase.Upload));
        string clientId = Guid.NewGuid().ToString("N");
        string image = await UploadAsync(png, clientId, ct);

        // Die Vorschau geht nur an Clients, die beim Einreihen schon verbunden sind
        using var preview = new PreviewListener(PreviewUri(clientId), progress);
        await preview.WaitConnectedAsync(TimeSpan.FromSeconds(5), ct);

        var body = new JsonObject { ["prompt"] = Workflow(image, _model!, options), ["client_id"] = clientId };
        // Ab hier nicht mehr abbrechen, sonst liefe der Auftrag unbemerkt weiter
        using var r = await _http.PostAsync(_api + "/prompt", Json(body), CancellationToken.None);
        string text = await r.Content.ReadAsStringAsync(CancellationToken.None);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI hat den Auftrag abgelehnt: " + ErrorText(text));
        var job = new ServerJob(JsonNode.Parse(text)?["prompt_id"]?.ToString() ?? throw new InvalidOperationException("ComfyUI hat den Auftrag nicht angenommen."), clientId);
        started?.Invoke(job);
        return await WatchAsync(job, progress, ct);
    }

    /// <summary>Schon laufenden Auftrag weiterverfolgen, etwa nach einem Neustart der App.</summary>
    public async Task<string> ResumeAsync(ServerJob job, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        if (_api == null) await CheckAsync(ct);
        using var preview = new PreviewListener(PreviewUri(job.ClientId), progress);
        return await WatchAsync(job, progress, ct);
    }

    private async Task<string> WatchAsync(ServerJob job, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        int missing = 0;
        DateTime? offline = null;
        var last = DateTime.UtcNow;
        while (true)
        {
            // Lange Pause = das Gerät hat geschlafen. Das ist keine Störung, also neu zählen
            if (DateTime.UtcNow - last > PollInterval + TimeSpan.FromSeconds(75)) offline = null;
            last = DateTime.UtcNow;
            try
            {
                if ((await GetAsync("history/" + job.PromptId, ct))?[job.PromptId] is { } entry) return await ResultAsync(entry, ct);
                var (running, ahead) = await PositionAsync(job.PromptId, ct);
                offline = null;
                if (running) { missing = 0; progress?.Report(new(JobPhase.Running)); }
                else if (ahead >= 0) { missing = 0; progress?.Report(new(JobPhase.Queued, ahead)); }
                // Zwischen Warteschlange und Verlauf kann der Auftrag kurz in keinem von beiden stehen
                else if (++missing >= 5) throw new JobFailedException("Der Server kennt den Auftrag nicht mehr. Wahrscheinlich wurde ComfyUI neu gestartet.");
            }
            catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                offline ??= DateTime.UtcNow;
                if (DateTime.UtcNow - offline > OfflineLimit) throw new HttpRequestException("Der Server ist nicht mehr erreichbar.", e);
                progress?.Report(new(JobPhase.Offline));
            }
            await Task.Delay(PollInterval, ct);
        }
    }

    private async Task<string> ResultAsync(JsonNode entry, CancellationToken ct)
    {
        if (entry["status"]?["status_str"]?.ToString() == "error")
        {
            foreach (var m in entry["status"]!["messages"] as JsonArray ?? [])
                if (m?[0]?.ToString() == "execution_interrupted") throw new JobFailedException("Der Auftrag wurde auf dem Server abgebrochen.");
                else if (m?[0]?.ToString() == "execution_error") throw new JobFailedException(Translate(m[1]?["exception_message"]?.ToString() ?? "", m[1]?["exception_type"]?.ToString() ?? ""));
            throw new JobFailedException("ComfyUI meldet einen Fehler.");
        }
        foreach (var (_, output) in entry["outputs"] as JsonObject ?? [])
            foreach (var f in output?["images"] as JsonArray ?? [])
            {
                string Q(string key) => Uri.EscapeDataString(f?[key]?.ToString() ?? "");
                if (!Q("filename").EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;
                return SvgText.Clean(await _http.GetStringAsync($"{_api}/view?filename={Q("filename")}&subfolder={Q("subfolder")}&type={Q("type")}", ct));
            }
        throw new JobFailedException("ComfyUI hat keine SVG geliefert.");
    }

    internal static string Translate(string message, string type)
    {
        if (type.Contains("OutOfMemory", StringComparison.OrdinalIgnoreCase) || message.Contains("out of memory", StringComparison.OrdinalIgnoreCase))
            return "Der Grafikspeicher des Servers reicht nicht. Laufen dort gerade andere Aufträge?";
        if (message.Contains("did not write an SVG") || message.Contains("invalid SVG"))
            return "Das Modell hat keine brauchbare SVG geschrieben. Mit einem anderen Bildtyp oder „Neue Variante“ klappt es oft.";
        return "ComfyUI meldet: " + message.Trim();
    }

    /// <returns>Läuft er gerade? Sonst Zahl der Aufträge davor, -1 = nicht in der Warteschlange.</returns>
    private async Task<(bool Running, int Ahead)> PositionAsync(string promptId, CancellationToken ct)
    {
        var q = await GetAsync("queue", ct);
        var running = q?["queue_running"] as JsonArray ?? [];
        if (running.Any(e => e?[1]?.ToString() == promptId)) return (true, 0);
        var pending = (q?["queue_pending"] as JsonArray ?? []).OrderBy(e => e?[0]?.GetValue<double>() ?? 0).ToList();
        int i = pending.FindIndex(e => e?[1]?.ToString() == promptId);
        return (false, i < 0 ? -1 : i + running.Count);
    }

    /// <summary>Auftrag aus der Warteschlange nehmen bzw. abbrechen. Andere Aufträge laufen weiter.</summary>
    public async Task CancelAsync(ServerJob job)
    {
        if (_api == null) await CheckAsync();
        using (await _http.PostAsync(_api + "/queue", Json(new JsonObject { ["delete"] = new JsonArray(job.PromptId) }))) { }
        // Ältere ComfyUI beachten die Nummer nicht und brächen ab, was gerade läuft
        if ((await PositionAsync(job.PromptId, default)).Running)
            using (await _http.PostAsync(_api + "/interrupt", Json(new JsonObject { ["prompt_id"] = job.PromptId }))) { }
    }

    /// <summary>Als temporäre Datei: ComfyUI räumt sie beim Neustart weg, und in der SVG steht nicht das ganze Bild.</summary>
    private async Task<string> UploadAsync(byte[] png, string id, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "image", $"vektorstudio-{id}.png");
        form.Add(new StringContent("temp"), "type");
        using var r = await _http.PostAsync(_api + "/upload/image", form, ct);
        string text = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Das Bild ließ sich nicht hochladen (HTTP {(int)r.StatusCode}).");
        var o = JsonNode.Parse(text);
        string sub = o?["subfolder"]?.ToString() ?? "";
        return (sub == "" ? "" : sub + "/") + (o?["name"]?.ToString() ?? throw new InvalidOperationException("Das Bild ließ sich nicht hochladen.")) + " [temp]";
    }

    internal static JsonObject Workflow(string image, string model, ConvertOptions o)
    {
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        return new()
        {
            ["1"] = Node("LoadImage", new() { ["image"] = image }),
            ["2"] = Node(LoaderNode, new() { ["model_name"] = model }),
            ["3"] = Node(ConvertNode, new()
            {
                ["image"] = new JsonArray("1", 0), ["mask"] = new JsonArray("1", 1), ["clip"] = new JsonArray("2", 0),
                ["max_length"] = o.MaxLength, ["temperature"] = o.Temperature, ["seed"] = o.Seed, ["on_max_length"] = "close",
            }),
            ["4"] = Node("SaveSVGNode", new() { ["svg"] = new JsonArray("3", 0), ["filename_prefix"] = "svg/VektorStudio" }),
        };
    }

    private static string ErrorText(string body)
    {
        try
        {
            var o = JsonNode.Parse(body);
            string main = (o?["error"] is JsonObject e ? e["message"] : o?["error"])?.ToString() ?? body;
            var details = (o?["node_errors"] as JsonObject)?.SelectMany(n => n.Value?["errors"] as JsonArray ?? []).Select(x => x?["details"]?.ToString()).Where(x => !string.IsNullOrEmpty(x));
            return details?.Any() == true ? $"{main} ({string.Join("; ", details)})" : main;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return body.Length > 300 ? body[..300] : body; }
    }

    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    private async Task<JsonNode?> GetAsync(string path, CancellationToken ct) => JsonNode.Parse(await _http.GetStringAsync($"{_api}/{path}", ct));

    private Uri PreviewUri(string clientId) => new("ws" + _api![4..] + "/ws?clientId=" + clientId);

    /// <summary>Text aus einer Binärnachricht von ComfyUI: Art (3 = Text), Länge und Name der Node, dann der Text.</summary>
    internal static string? PreviewText(ReadOnlySpan<byte> message)
    {
        if (message.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(message) != 3) return null;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(message[4..]);
        if (id > message.Length - 8) return null;
        string text = Encoding.UTF8.GetString(message[(8 + (int)id)..]);
        return text.StartsWith("<svg", StringComparison.Ordinal) ? text : null;
    }

    /// <summary>Hört die Vorschau mit. Fällt sie aus, läuft der Auftrag trotzdem weiter.</summary>
    private sealed class PreviewListener : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PreviewListener(Uri uri, IProgress<JobProgress>? progress) => _ = Task.Run(() => RunAsync(uri, progress, _stop.Token));

        public Task WaitConnectedAsync(TimeSpan limit, CancellationToken ct) => Task.WhenAny(_connected.Task, Task.Delay(limit, ct));

        private async Task RunAsync(Uri uri, IProgress<JobProgress>? progress, CancellationToken ct)
        {
            var buffer = new byte[1 << 16];
            using var message = new MemoryStream();
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var ws = new ClientWebSocket();
                    await ws.ConnectAsync(uri, ct);
                    while (true)
                    {
                        message.SetLength(0);
                        WebSocketReceiveResult r;
                        do
                        {
                            r = await ws.ReceiveAsync(buffer, ct);
                            message.Write(buffer, 0, r.Count);
                        } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        // Erst mit der ersten Nachricht kennt SwarmUI die Zuordnung
                        _connected.TrySetResult();
                        if (r.MessageType == WebSocketMessageType.Binary && PreviewText(message.GetBuffer().AsSpan(0, (int)message.Length)) is { } svg && !ct.IsCancellationRequested)
                            progress?.Report(new(JobPhase.Running, 0, svg));
                    }
                }
                catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or HttpRequestException) { }
                try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { }
            }
        }

        public void Dispose() => _stop.Cancel();
    }
}
