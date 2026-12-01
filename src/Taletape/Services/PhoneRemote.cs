using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Taletape.Services;

/// <summary>
/// The phone remote: a small web page served on this Wi-Fi, so a phone's browser can play, pause and skip.
/// Off unless the listener turns it on. It answers only devices on the local network, and every command needs the
/// six-digit PIN shown in Taletape's settings (NEW PIN makes another); after ten wrong PINs it stops answering until restarted.
/// </summary>
public sealed class PhoneRemote : IDisposable
{
    public const int Port = 8765;

    private readonly Func<string> _state;                 // the deck's state as JSON, made on the UI thread
    private readonly Action<string> _command;             // runs a command on the UI thread
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private int _wrongPins;

    public string Pin { get; }

    public PhoneRemote(string pin, Func<string> state, Action<string> command)
    {
        Pin = pin;
        _state = state;
        _command = command;
    }

    /// <summary>The addresses a phone on the same network can open.</summary>
    public static List<string> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsLocal(a))
            .Select(a => $"http://{a}:{Port}/")
            .ToList();

    /// <param name="loopbackOnly">Tests only: listen on this PC alone (no firewall question).</param>
    public void Start(bool loopbackOnly = false)
    {
        _listener = new TcpListener(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, Port);
        _listener.Start();
        _ = AcceptLoopAsync(_listener, _stop.Token);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(cancel); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(client), cancel);
        }
    }

    /// <summary>Home and private networks only: 10.x, 172.16-31.x, 192.168.x, link-local and this PC.</summary>
    private static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.ReceiveTimeout = client.SendTimeout = 5000;
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IsLocal(remote.Address)) return;
            await using var stream = client.GetStream();

            // Only the request line and headers matter; requests are tiny.
            var buffer = new byte[4096];
            var length = 0;
            while (length < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(length));
                if (n == 0) break;
                length += n;
                if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n")) break;
            }
            var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return;
            var (method, path) = (parts[0], parts[1]);
            var pin = lines.FirstOrDefault(l => l.StartsWith("X-Pin:", StringComparison.OrdinalIgnoreCase))?[6..].Trim() ?? "";

            if (method == "GET" && path == "/") { await ReplyAsync(stream, 200, "text/html; charset=utf-8", RemotePage.Html); return; }
            if (!path.StartsWith("/api/")) { await ReplyAsync(stream, 404, "text/plain; charset=utf-8", Loc.T("s.Svc.RemoteNotFound")); return; }

            if (_wrongPins >= 10) { await ReplyAsync(stream, 403, "text/plain; charset=utf-8", Loc.T("s.Svc.RemoteLocked")); return; }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin), Encoding.ASCII.GetBytes(Pin)))
            {
                Interlocked.Increment(ref _wrongPins);
                await ReplyAsync(stream, 401, "text/plain; charset=utf-8", Loc.T("s.Svc.RemoteWrongPin"));
                return;
            }

            if (method == "GET" && path == "/api/state") { await ReplyAsync(stream, 200, "application/json", _state()); return; }
            if (method == "POST" && path.StartsWith("/api/do/"))
            {
                _command(Uri.UnescapeDataString(path["/api/do/".Length..]));
                await ReplyAsync(stream, 200, "application/json", _state());
                return;
            }
            await ReplyAsync(stream, 404, "text/plain; charset=utf-8", Loc.T("s.Svc.RemoteNotFound"));
        }
        catch
        {
            // A dropped phone connection is nothing to report.
        }
    }

    private static async Task ReplyAsync(Stream stream, int status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch { 200 => "OK", 401 => "Unauthorized", 403 => "Forbidden", _ => "Not Found" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\n" +
                   "X-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch { }
    }
}

/// <summary>The remote's page: the deck's keys and LCD, in the same colours as the app.</summary>
internal static class RemotePage
{
    public const string Html = """
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#1F2123"><title>Taletape remote</title>
<style>
:root{--bg:#1F2123;--well:#101112;--key:#2A2D30;--edge:#0F1011;--text:#ECE8DF;--dim:#A9ADB1;--lcd:#7BD88F;--accent:#F26B1D;--on:#1A0F08}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:16px Bahnschrift,"Segoe UI",system-ui,sans-serif;padding:20px 16px;min-height:100vh}
h1{font:600 13px ui-monospace,Consolas,monospace;letter-spacing:.08em;color:var(--dim);margin:0 0 14px}
.lcd{background:var(--well);border-radius:10px;padding:14px 16px;margin-bottom:18px}
.title{font-weight:700;font-size:19px;margin:0 0 2px}.sub{color:var(--dim);font-size:14px;margin:0 0 10px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.time{font:34px ui-monospace,Consolas,monospace;color:var(--lcd)}.left{float:right;color:var(--dim);font:14px ui-monospace,Consolas,monospace;margin-top:16px}
.bar{height:4px;background:#33363A;border-radius:2px;margin-top:8px}.bar i{display:block;height:4px;background:var(--accent);border-radius:2px;width:0}
.row{display:grid;gap:8px;margin-bottom:10px}.r5{grid-template-columns:1fr 1fr 1.4fr 1fr 1fr}.r3{grid-template-columns:repeat(3,1fr)}.r4{grid-template-columns:repeat(4,1fr)}
button{font:600 14px ui-monospace,Consolas,monospace;color:var(--text);background:var(--key);border:0;border-bottom:4px solid var(--edge);border-radius:8px;min-height:56px;padding:6px}
button:active{transform:translateY(3px);border-bottom-width:1px}button:focus-visible{outline:2px solid var(--accent);outline-offset:2px}
button.play{background:var(--accent);color:var(--on);font-size:22px;border-bottom-color:#A8460F}
.label{font:600 11px ui-monospace,Consolas,monospace;color:var(--dim);letter-spacing:.08em;margin:16px 0 8px}
#pin{display:none}#pin input{width:100%;font:28px ui-monospace,Consolas,monospace;letter-spacing:.3em;text-align:center;background:var(--well);color:var(--lcd);border:1px solid #33363A;border-radius:8px;padding:12px;margin:10px 0}
.err{color:#E5604D;min-height:20px;font-size:14px}
</style></head><body>
<h1>TALETAPE &middot; REMOTE</h1>
<section id="pin"><p>Type the PIN shown in Taletape under Settings &rarr; Phone remote.</p>
<input id="pinbox" inputmode="numeric" maxlength="6" autocomplete="one-time-code" aria-label="PIN"><button id="go" style="width:100%">CONNECT</button><p class="err" id="err"></p></section>
<section id="deck" hidden>
<div class="lcd" aria-live="polite"><p class="title" id="title">&hellip;</p><p class="sub" id="sub"></p><span class="left" id="left"></span><span class="time" id="time">0:00</span><div class="bar"><i id="bar"></i></div></div>
<div class="row r5"><button data-do="prevchapter" aria-label="Previous chapter">|&lsaquo;</button><button data-do="back" aria-label="Skip back">&#8634;</button><button class="play" data-do="toggle" id="play" aria-label="Play or pause">&#9654;</button><button data-do="forward" aria-label="Skip forward">&#8635;</button><button data-do="nextchapter" aria-label="Next chapter">&rsaquo;|</button></div>
<div class="label">SPEED <span id="speed"></span></div><div class="row r3"><button data-do="slower">SLOWER</button><button data-do="speed1">1&times;</button><button data-do="faster">FASTER</button></div>
<div class="label">VOLUME</div><div class="row r3"><button data-do="quieter">&minus;</button><button data-do="mute">MUTE</button><button data-do="louder">+</button></div>
<div class="label">SLEEP <span id="sleep"></span></div><div class="row r4"><button data-do="sleep15">15</button><button data-do="sleep30">30</button><button data-do="sleepchapter">CH</button><button data-do="sleepoff">OFF</button></div>
<p class="err" id="err2"></p></section>
<script>
let pin=localStorage.getItem('pv-pin')||'';const $=id=>document.getElementById(id);
function show(s){if(!s)return;$('title').textContent=s.title||'No book in the deck';$('sub').textContent=s.chapter||s.author||'';$('time').textContent=s.time||'0:00';
$('left').textContent=s.left?'-'+s.left:'';$('bar').style.width=Math.round((s.progress||0)*100)+'%';$('play').innerHTML=s.playing?'&#10074;&#10074;':'&#9654;';
$('speed').textContent=s.speed||'';$('sleep').textContent=s.sleep||'';}
async function call(method,path){const r=await fetch(path,{method,headers:{'X-Pin':pin}});if(r.status===401||r.status===403){localStorage.removeItem('pv-pin');pin='';ask(await r.text());throw 0}return r.json()}
function ask(msg){$('deck').hidden=true;$('pin').style.display='block';$('err').textContent=msg||''}
async function poll(){if(!pin)return ask();try{show(await call('GET','/api/state'));$('deck').hidden=false;$('pin').style.display='none';$('err2').textContent=''}catch(e){if(e!==0)$('err2').textContent='Taletape is not answering. Is it running, with the remote on?'}}
$('go').onclick=()=>{pin=$('pinbox').value.trim();localStorage.setItem('pv-pin',pin);poll()};
document.querySelectorAll('[data-do]').forEach(b=>b.onclick=async()=>{try{show(await call('POST','/api/do/'+b.dataset.do))}catch(e){}});
poll();setInterval(poll,1500);
</script></body></html>
""";
}
