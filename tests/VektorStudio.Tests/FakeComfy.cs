using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace VektorStudio.Tests;

/// <summary>Kleiner ComfyUI-Nachbau hinter dem SwarmUI-Pfad. Der Test bestimmt, wann der Auftrag weiterkommt.</summary>
public sealed class FakeComfy : IDisposable
{
    public const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1024 683\" width=\"600\" height=\"400\">\n<metadata><![CDATA[{\"prompt\":\"geheim\"}]]></metadata><rect width=\"1024\" height=\"683\" fill=\"#78b4e6\"/><circle cx=\"375\" cy=\"400\" r=\"150\" fill=\"#c81e28\"/><text x=\"40\" y=\"90\" font-size=\"60\">Hallo</text></svg>";
    public enum State { Pending, Running, Done, Error, Gone }

    private readonly HttpListener _listener = new();
    private WebSocket? _socket;
    public string Url { get; }
    public bool HasNode { get; set; } = true;
    public string[] Models { get; set; } = ["t5.safetensors", "unlimited_svg.safetensors"];
    public volatile State Job = State.Pending;
    public volatile bool Down;
    public string ErrorMessage { get; set; } = "The model did not write an SVG. Try another temperature or seed.";
    public JsonObject? Prompt { get; private set; }
    public string? Upload { get; private set; }
    private readonly List<string> _posts = [];
    /// <summary>Kopie: Der Server schreibt weiter, während der Test liest.</summary>
    public List<string> Posts { get { lock (_posts) return [.. _posts]; } }
    /// <summary>War die Vorschau beim Einreihen schon verbunden?</summary>
    public bool SocketFirst { get; private set; }

    public FakeComfy()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
                try { var c = await _listener.GetContextAsync(); _ = Task.Run(() => Handle(c)); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
        });
    }

    public void Dispose() => _listener.Close();

    private async Task Handle(HttpListenerContext c)
    {
        try
        {
            string path = c.Request.Url!.AbsolutePath;
            if (Down) { c.Response.Abort(); return; }
            if (!path.StartsWith("/ComfyBackendDirect/")) { Send(c, 404, "nein"); return; }
            path = path["/ComfyBackendDirect/".Length..];
            if (path == "ws")
            {
                _socket = (await c.AcceptWebSocketAsync(null)).WebSocket;
                await _socket.SendAsync("{\"type\":\"status\",\"data\":{\"sid\":\"x\"}}"u8.ToArray(), WebSocketMessageType.Text, true, default);
                return;
            }
            string body = "";
            if (c.Request.HttpMethod == "POST")
            {
                using var r = new StreamReader(c.Request.InputStream, Encoding.Latin1);
                body = await r.ReadToEndAsync();
                lock (_posts) _posts.Add(path + " " + (path == "upload/image" ? "" : body));
            }
            string Entry(string status, string rest) => $"{{\"p1\":{{\"status\":{{\"status_str\":\"{status}\",{rest}}}}}}}";
            string node(bool there, string name, string json) => there ? $"{{\"{name}\":{json}}}" : "{}";
            string models = string.Join(',', Models.Select(m => $"\"{m}\""));
            switch (path)
            {
                case "system_stats": Send(c, 200, "{\"system\":{\"comfyui_version\":\"0.49.0\"}}"); break;
                case "object_info/UnlimitedSVGImageToSVG": Send(c, 200, node(HasNode, "UnlimitedSVGImageToSVG", "{}")); break;
                case "object_info/UnlimitedSVGLoader": Send(c, 200, node(HasNode, "UnlimitedSVGLoader", $"{{\"input\":{{\"required\":{{\"model_name\":[\"COMBO\",{{\"options\":[{models}]}}]}}}}}}")); break;
                case "upload/image": Upload = body; Send(c, 200, "{\"name\":\"bild.png\",\"subfolder\":\"\",\"type\":\"temp\"}"); break;
                case "prompt": SocketFirst = _socket != null; Prompt = JsonNode.Parse(body) as JsonObject; Send(c, 200, "{\"prompt_id\":\"p1\"}"); break;
                case "queue" when c.Request.HttpMethod == "POST": if (Job == State.Pending) Job = State.Gone; Send(c, 200, "{}"); break;
                case "interrupt": Job = State.Gone; Send(c, 200, "{}"); break;
                case "queue":
                    Send(c, 200, Job switch
                    {
                        State.Pending => "{\"queue_running\":[[1,\"fremd\"]],\"queue_pending\":[[3,\"p1\"],[2,\"anderer\"]]}",
                        State.Running => "{\"queue_running\":[[3,\"p1\"]],\"queue_pending\":[]}",
                        _ => "{\"queue_running\":[],\"queue_pending\":[]}",
                    });
                    break;
                case "history/p1":
                    Send(c, 200, Job switch
                    {
                        State.Done => "{\"p1\":{\"status\":{\"status_str\":\"success\"},\"outputs\":{\"4\":{\"images\":[{\"filename\":\"VektorStudio_00001_.svg\",\"subfolder\":\"svg\",\"type\":\"output\"}]}}}}",
                        State.Error => Entry("error", $"\"messages\":[[\"execution_start\",{{}}],[\"execution_error\",{{\"exception_type\":\"RuntimeError\",\"exception_message\":\"{ErrorMessage}\"}}]]"),
                        _ => "{}",
                    });
                    break;
                case "view": Send(c, 200, Svg); break;
                default: Send(c, 404, "nein"); break;
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or WebSocketException) { }
    }

    public async Task SendPreviewAsync(string svg)
    {
        var id = "3"u8.ToArray(); var text = Encoding.UTF8.GetBytes(svg);
        var m = new byte[8 + id.Length + text.Length];
        BinaryPrimitives.WriteUInt32BigEndian(m, 3);
        BinaryPrimitives.WriteUInt32BigEndian(m.AsSpan(4), (uint)id.Length);
        id.CopyTo(m, 8); text.CopyTo(m, 8 + id.Length);
        await _socket!.SendAsync(m, WebSocketMessageType.Binary, true, default);
    }

    private static void Send(HttpListenerContext c, int code, string text)
    {
        c.Response.StatusCode = code;
        c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(text));
        c.Response.Close();
    }
}
