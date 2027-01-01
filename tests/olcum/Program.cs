using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;
using Overtone.Pilot.Core.Screen;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.Tests;

/// <summary>
/// Aynı senaryoları verilen Pilot paketinin kendi DLL'leriyle koşturur; iki paketin sonucu böyle karşılaştırılır.
/// Kullanım: Olcum (senaryo) (veri klasörü) (paket klasörü) [ms...]. Her satır "ad;birim;değer" biçimindedir.
/// </summary>
public static class Program
{
    private static void Out(string name, string unit, double v) => Console.WriteLine(FormattableString.Invariant($"{name};{unit};{v:0.###}"));

    [STAThread]
    public static int Main(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var pilot = a[2];
        // Paketin öteki parçaları kendi klasöründen yüklenir.
        AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(pilot, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(pilot, n.Name + ".dll")) : null;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, n) => System.Runtime.InteropServices.NativeLibrary.TryLoad(Path.Combine(pilot, n.EndsWith(".dll") ? n : n + ".dll"), out var h) ? h : 0;
        if (a[0] == "acilis") return Startup.Run(pilot, a[1], Out);
        // Paketlemede bir kez: açılış kaydını EXE'nin yanına koyar.
        if (a[0] == "kayit") return Startup.Run(pilot, a[1], Out, save: true);
        // Peş peşe açıp kapatma: (kapatmadan önce beklenen ms) ...
        if (a[0] == "dayan") return a[3..].Select(int.Parse).ToList().Sum(ms => Startup.Run(pilot, a[1], Out, ms));
        return Run(a[0], a[1]);
    }

    private static int Run(string what, string data)
    {
        var code = 0;
        var ui = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
        ui.InvokeAsync(async () =>
        {
            try { await Scenarios.Run(what, data, Out); }
            catch (Exception e) { Console.WriteLine("HATA;" + e); code = 1; }
            ui.BeginInvokeShutdown(DispatcherPriority.Background);
        });
        Dispatcher.Run();
        return code;
    }
}

/// <summary>Live gibi tek sıralı yanıt verir; her gidiş dönüş, gerçek Live'da ölçülen 40 ms kadar sürer.</summary>
internal sealed class SlowLive(FakeLive inner, int ms) : IToolClient
{
    private readonly SemaphoreSlim _one = new(1, 1);
    public int Calls;
    public ServerIdentity? Server => inner.Server;
    public IReadOnlyDictionary<string, ToolDefinition> Tools => inner.Tools;
    public async Task<ToolResult> CallAsync(string tool, JsonObject args, TimeSpan timeout, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Calls++;
            var w = Stopwatch.StartNew();
            // Task.Delay 15 ms'lik adımlarla uyanır; kalan süre tam tutulur.
            await Task.Delay(Math.Max(1, ms - 16), ct).ConfigureAwait(false);
            while (w.Elapsed.TotalMilliseconds < ms) Thread.Sleep(0);
            return await inner.CallAsync(tool, args, timeout, ct).ConfigureAwait(false);
        }
        finally { _one.Release(); }
    }
}

internal sealed class Host(IToolClient c) : IServerHost
{
    public IToolClient Client => c;
    public event Action? Closed;
    public ValueTask DisposeAsync() => default;
}

internal sealed class Nothing : IDialogs, ICredentialStore, IListener
{
    public string? Key;
    public string? PickAudio() => null;
    public string? PickServer() => null;
    public IReadOnlyList<string> PickDocuments() => [];
    public void OpenSettings() { }
    public void OpenConnections() { }
    public void OpenScreen() { }
    public void OpenBrowser(Uri address) { }
    public string? Read() => Key;
    public void Save(string s) { }
    public void Delete() { }
    public bool HasKey => false;
    public Task<Hearing> ListenAsync(IReadOnlyList<ListeningClip> clips, string context, string language, CancellationToken ct) => throw new InvalidOperationException();
}

internal sealed class Model : IModelProvider
{
    public Stopwatch Clock = new();
    public double At = -1;
    public string Seen = "";
    public ModelReply Answer = new("Tamam.", "h", [], null, [], null);
    public bool HasKey => true;
    public Task<ModelReply> SendAsync(CloudPayload p, IModelReadTools tools, IProgress<ToolRead>? sent, IProgress<Speech>? speech, CancellationToken ct) { At = Clock.Elapsed.TotalMilliseconds; Seen = p.Preview; return Task.FromResult(Answer); }
    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    public void ResetConversation() { }
}

internal static class Scenarios
{
    private const int Trip = 40;

    private static FakeLive Set()
    {
        var l = new FakeLive();
        // Kullanıcının seti büyüklüğünde: 8 kanal.
        for (var i = l.Tracks.Count; i < 8; i++) l.Tracks.Add(new(20 + i, "Kanal " + i) { Clips = [("Klip", 0, 32), ("Klip", 64, 96)] });
        return l;
    }

    public static async Task Run(string what, string data, Action<string, string, double> o)
    {
        switch (what)
        {
            case "plan":
            {
                var slow = new SlowLive(Set(), Trip);
                var g = new LiveGateway(slow);
                var m = new Model();
                var options = Enumerable.Range(1, 3).Select(k => new DraftProposal("x" + k, "h", "", "b", "session_data", "e", "r", "v", null,
                    [.. Enumerable.Range(1, 3).Select(t => new DraftStep("track_pan", "t" + t, 0.1 * k, null))], [])
                    { Actions = [.. Enumerable.Range(3, 5).Select(t => new DraftAction("set_track_settings", new() { ["track_index"] = t, ["pan"] = 0.1 * k }, ""))] }).ToArray();
                m.Answer = m.Answer with { Options = options };
                var s = await g.GetSessionAsync(default);
                var n = await g.GetSnapshotAsync(default);
                var input = new TurnInput("Kanalları biraz aç", PilotMode.Plan, s, n, null, [], [], [], null, [], [], "", []);
                var a = new PilotAssistant(m, new());
                for (var i = 0; i < 6; i++)
                {
                    slow.Calls = 0;
                    var w = Stopwatch.StartNew();
                    var r = await a.AskAsync(input, PayloadBuilder.Build(input), g, FeatureTable.Evaluate(slow, s), null, null, default);
                    if (r.Options.Count(x => x.Proposal.CanApply) != 3) throw new InvalidOperationException("plan geçmedi: " + string.Join(" | ", r.Options.SelectMany(x => x.Proposal.Issues).Select(x => x.Reason)));
                    if (i > 0) o("plan denetimi, 3 seçenek 24 adım", "ms", w.Elapsed.TotalMilliseconds);
                    if (i == 1) o("plan denetimi, Live'a soru", "adet", slow.Calls);
                }
                break;
            }
            case "uygula":
            {
                var f = Set();
                var slow = new SlowLive(f, Trip);
                var g = new LiveGateway(slow);
                var s = await g.GetSessionAsync(default);
                var n = await g.GetSnapshotAsync(default);
                var planner = new ActionPlanner(g, new(), new(), new DeviceCatalog(g));
                for (var i = 0; i < 4; i++)
                {
                    var file = Path.Combine(Path.GetTempPath(), "olcum-" + Guid.NewGuid().ToString("N"));
                    var drafts = Enumerable.Range(0, 8).Select(t => new DraftAction("set_track_settings", new() { ["track_index"] = t, ["pan"] = 0.05 * (i + 1) }, ""))
                        .Concat(Enumerable.Range(1, 4).Select(k => new DraftAction("create_track", new() { ["kind"] = "audio", ["index"] = -1, ["name"] = "Y" + k }, ""))).ToList();
                    n = await g.GetSnapshotAsync(default);
                    var (steps, issues) = await planner.BuildAsync(drafts, s, n, default);
                    if (issues.Count > 0) throw new InvalidOperationException(issues[0].Reason);
                    slow.Calls = 0;
                    var w = Stopwatch.StartNew();
                    var r = await new ActionRunner(g, new(file), new(), new()).ApplyAsync("b", "t", new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]), steps, null, default);
                    if (r.Any(x => !x.Ok)) throw new InvalidOperationException(r.First(x => !x.Ok).Message);
                    if (i > 0) o("plan uygulama, 12 eylem", "ms", w.Elapsed.TotalMilliseconds);
                    if (i == 1) o("plan uygulama, Live'a soru", "adet", slow.Calls);
                    File.Delete(file);
                }
                break;
            }
            case "gonder": case "gonder-yazarak":
            {
                var (vm, m, c, slow) = Make(data);
                await c.RefreshAsync(default);
                foreach (var label in new[] { "ilk ileti", "sonraki ileti" })
                {
                    // Yazan kullanıcı: son harften önce iki saniye geçer. Hazır mesaj düğmesinde bu süre yoktur.
                    vm.Draft = "Şarkıyı";
                    if (what == "gonder-yazarak") await Task.Delay(2000); else vm.Draft = "";
                    m.Clock.Restart();
                    vm.Draft = "Şarkıyı uzat";
                    await vm.SendCommand.ExecuteAsync(null);
                    if (!m.Seen.Contains("Bass A")) throw new InvalidOperationException("klipler gitmedi");
                    o((what == "gonder" ? "düğme, " : "yazarak, ") + label + ": gönderden modele", "ms", m.At);
                    await Task.Delay(300);
                }
                break;
            }
            case "pencere-oncesi":
            {
                // Pencere bu nesneler hazır olmadan gösterilemez.
                var w = Stopwatch.StartNew();
                var (vm, _, _, _) = Make(data);
                o("pencereden önceki veri yükleme", "ms", w.Elapsed.TotalMilliseconds);
                while (vm.Documents.Count == 0 && w.ElapsedMilliseconds < 8000) await Task.Delay(5);
                o("kitap listesi görünene kadar", "ms", w.Elapsed.TotalMilliseconds);
                break;
            }
            case "kitaplik":
            {
                using var l = new Library(Path.Combine(data, "library.db"));
                l.Documents();
                for (var i = 0; i < 5; i++) { var w = Stopwatch.StartNew(); if (l.Documents().Count == 0) throw new InvalidOperationException(); o("kitap listesi sorgusu", "ms", w.Elapsed.TotalMilliseconds); }
                for (var i = 0; i < 6; i++) { var w = Stopwatch.StartNew(); l.Search("mix and review the kick bass low end masking"); if (i > 0) o("kitapta arama", "ms", w.Elapsed.TotalMilliseconds); }
                break;
            }
            case "okuma": await Reading(o); break;
            case "akis": await Streaming(o); break;
            case "canli": await Real(o); break;
            default: throw new ArgumentException(what);
        }
    }

    private static (MainViewModel, Model, LiveConnection, SlowLive) Make(string data)
    {
        var dir = Directory.CreateTempSubdirectory("olcum").FullName;
        foreach (var f in Directory.GetFiles(data)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        var slow = new SlowLive(Set(), Trip);
        var c = new LiveConnection((_, _) => Task.FromResult<IServerHost>(new Host(slow)), () => "x", new PilotLog(null));
        var (paths, none, m, ui) = (new AppPaths(dir), new Nothing(), new Model(), Dispatcher.CurrentDispatcher);
        var settings = new PilotSettings { AskBeforeSending = false, UiLanguage = "tr" };
        var suno = new SunoAccount(none, new HttpClient());
#if ONCE
        var s = new PilotServices(settings, paths, new PilotLog(null), c, new LockBook(), new StopGate(), new Journal(paths.Journal), new McpAudioAnalysis(() => c.Gateway), new AbPlayer(), new Library(paths.Library),
            m, none, none, none, new Win32ScreenHost(), suno, new(suno, dir), none, a => { if (ui.CheckAccess()) a(); else ui.BeginInvoke(a); });
#else
        var s = new PilotServices(settings, paths, new PilotLog(null), c, new LockBook(), new StopGate(), new Journal(paths.Journal, true), new McpAudioAnalysis(() => c.Gateway), new AbPlayer(), new Library(paths.Library, true),
            m, none, none, none, new Win32ScreenHost(), suno, new(suno, dir), none, a => { if (ui.CheckAccess()) a(); else ui.BeginInvoke(a); }) { LoadInBackground = true };
#endif
        return (new MainViewModel(s) { BridgeListening = () => true }, m, c, slow);
    }

    // ---- Model akışı: gerçek model yerine, aynı hızda akan hazır bir yanıt ----

    private static string Ev(JsonObject x) => $"event: {(string)x["type"]!}\ndata: {x.ToJsonString()}\n\n";

    private static IEnumerable<(int Wait, string Text)> Message(string stop, IEnumerable<(JsonObject Start, string Kind, string Field, IEnumerable<(int Wait, string Text)> Parts)> blocks)
    {
        yield return (0, Ev(new() { ["type"] = "message_start", ["message"] = new JsonObject { ["id"] = "m", ["type"] = "message", ["role"] = "assistant", ["model"] = "claude-opus-5-6", ["content"] = new JsonArray(), ["stop_reason"] = null, ["stop_sequence"] = null, ["usage"] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 1 } } }));
        var i = 0;
        foreach (var (start, kind, field, parts) in blocks)
        {
            yield return (0, Ev(new() { ["type"] = "content_block_start", ["index"] = i, ["content_block"] = start }));
            foreach (var (wait, text) in parts) yield return (wait, Ev(new() { ["type"] = "content_block_delta", ["index"] = i, ["delta"] = new JsonObject { ["type"] = kind, [field] = text } }));
            yield return (0, Ev(new() { ["type"] = "content_block_stop", ["index"] = i }));
            i++;
        }
        yield return (0, Ev(new() { ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = stop, ["stop_sequence"] = null }, ["usage"] = new JsonObject { ["output_tokens"] = 5 } }) + Ev(new() { ["type"] = "message_stop" }));
    }

    private static (JsonObject, string, string, IEnumerable<(int, string)>) Call(int n, string name, JsonObject input, int wait) => (new() { ["type"] = "tool_use", ["id"] = "c" + n, ["name"] = name, ["input"] = new JsonObject() }, "input_json_delta", "partial_json", [(wait, input.ToJsonString())]);
    private static (JsonObject, string, string, IEnumerable<(int, string)>) Words(IEnumerable<(int, string)> parts) => (new() { ["type"] = "text", ["text"] = "" }, "text_delta", "text", parts);
    private const string Good = """{"reply":"Tamam","goal":"h","constraints":[],"section_question":null,"options":[],"screen_action":null}""";

    private sealed class Flow(IEnumerable<(int Wait, string Text)> parts) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream s, TransportContext? c)
        {
            foreach (var (wait, text) in parts) { if (wait > 0) await Task.Delay(wait).ConfigureAwait(false); await s.WriteAsync(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false); }
        }
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            var p = new System.IO.Pipelines.Pipe();
            _ = Task.Run(async () => { var s = p.Writer.AsStream(); await SerializeToStreamAsync(s, null); await p.Writer.CompleteAsync(); });
            return Task.FromResult(p.Reader.AsStream());
        }
        protected override bool TryComputeLength(out long l) { l = 0; return false; }
    }

    private sealed class Net(Func<int, IEnumerable<(int, string)>> reply, Action<int> asked) : HttpMessageHandler
    {
        private int _n;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            asked(_n);
            var c = new Flow(reply(_n++));
            c.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = c, RequestMessage = r });
        }
    }

    private sealed class Reads(LiveGateway g) : IModelReadTools
    {
        public async Task<string> ReadTrackDevicesAsync(string id, int? d, string? q, CancellationToken ct) { var n = await g.GetSnapshotAsync(ct); await g.GetTrackAsync(n.Tracks.ToList().FindIndex(t => t.Id.EndsWith(id[1..])), ct); return "okundu"; }
        public async Task<string> ReadArrangementAsync(IReadOnlyList<string> ids, CancellationToken ct) { for (var i = 0; i < 8; i++) await g.GetArrangementAsync(i, ct); return "klipler"; }
    }

    private sealed class On<T>(Action<T> a) : IProgress<T> { public void Report(T v) => a(v); }

    /// <summary>Model bir söz ve dört okuma ister; yazması 2 saniye sürer. Ölçülen: sözün görünmesi ve okuma sonuçlarının modele dönmesi.</summary>
    private static async Task Reading(Action<string, string, double> o)
    {
        for (var k = 0; k < 5; k++)
        {
            var g = new LiveGateway(new SlowLive(Set(), Trip));
            var w = new Stopwatch();
            double back = 0, said = 0;
            var net = new Net(n => n > 0 ? Message("end_turn", [Words([(0, Good)])]) : Message("tool_use", [
                Call(0, "tell_user", new() { ["text"] = "Önce basa bakıyorum." }, 400), Call(1, "read_arrangement", new() { ["track_ids"] = new JsonArray("t1") }, 400),
                Call(2, "read_track_devices", new() { ["track_id"] = "t1" }, 400), Call(3, "read_track_devices", new() { ["track_id"] = "t2" }, 400), Call(4, "read_track_devices", new() { ["track_id"] = "t3" }, 400)]), n => { if (n == 1) back = w.Elapsed.TotalMilliseconds; });
            var p = new ClaudeProvider(new Nothing { Key = "olcum" }, () => new(), new HttpClient(net));
            w.Start();
            await p.SendAsync(new([new("x", "y")], null), new Reads(g), null, new On<Speech>(x => { if (x.Kind == SpeechKind.Note) said = w.Elapsed.TotalMilliseconds; }), default);
            if (k == 0) continue;
            o("ara sözün görünmesi (2 sn'lik yazım)", "ms", said);
            o("okumaların modele dönmesi (2 sn'lik yazım)", "ms", back);
        }
    }

    /// <summary>Kırk eylemli bir plan küçük parçalarla akar; ölçülen yalnız uygulamanın harcadığı işlemci süresidir.</summary>
    private static async Task Streaming(Action<string, string, double> o)
    {
        var plan = (JsonObject)JsonNode.Parse(Good)!;
        plan["reply"] = string.Join(' ', Enumerable.Repeat("Bas nakaratta kick'in üstüne biniyor.", 12));
        plan["options"] = new JsonArray(new JsonObject
        {
            ["title"] = "Aranje", ["goal"] = "h", ["section"] = "", ["basis"] = "b", ["basis_kind"] = "session_data", ["expected_effect"] = "e", ["risk"] = "r", ["verification"] = "v", ["advice"] = null, ["source_ids"] = new JsonArray(), ["steps"] = new JsonArray(),
            ["actions"] = new JsonArray([.. Enumerable.Range(0, 80).Select(i => (JsonNode)new JsonObject { ["tool"] = "copy_arrangement_clip", ["arguments"] = $$"""{"track_index":{{i % 8}},"arrangement_clip_index":0,"destination_time":{{i * 32}},"count":4,"every":16}""", ["summary"] = "Klibi ikinci nakarata taşır ve dört kez yineler" })]), ["next"] = null,
        });
        var text = plan.ToJsonString();
        var parts = Enumerable.Range(0, (text.Length + 3) / 4).Select(i => (0, text.Substring(i * 4, Math.Min(4, text.Length - i * 4)))).ToList();
        for (var k = 0; k < 5; k++)
        {
            var p = new ClaudeProvider(new Nothing { Key = "olcum" }, () => new(), new HttpClient(new Net(_ => Message("end_turn", [Words(parts)]), _ => { })));
            var said = 0;
            GC.Collect();
            var (cpu, mem) = (Process.GetCurrentProcess().TotalProcessorTime, GC.GetTotalAllocatedBytes(true));
            var r = await p.SendAsync(new([new("x", "y")], null), new Reads(new(new FakeLive())), null, new On<Speech>(_ => said++), default);
            if (r.Options[0].Actions.Count != 80) throw new InvalidOperationException("plan eksik");
            if (k == 0) continue;
            o("80 eylemli planın akışı, işlemci", "ms", (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds);
            o("80 eylemli planın akışı, bellek", "MB", (GC.GetTotalAllocatedBytes(true) - mem) / 1048576.0);
        }
    }

    /// <summary>Açık Live setini yalnız okur. Plan kurulur, uygulanmaz.</summary>
    private static async Task Real(Action<string, string, double> o)
    {
        var w = Stopwatch.StartNew();
        await using var c = new LiveConnection(async (p, ct) => new BridgedHost(await McpProcessHost.StartAsync(p, new PilotLog(null), ct), new PilotBridge(PilotBridge.DefaultStateFile)), () => LiveInstallation.FindServer(null), new PilotLog(null));
        await c.EnsureServerAsync(default);
        o("gerçek Live: sunucu açılışı", "ms", w.Elapsed.TotalMilliseconds);
        if (!await c.RefreshAsync(default)) throw new InvalidOperationException("Live yok");
        var (g, s, n) = (c.Gateway!, c.Session!, c.Snapshot!);
        for (var i = 0; i < 5; i++) { w.Restart(); await c.RefreshAsync(default); o("gerçek Live: set yenileme", "ms", w.Elapsed.TotalMilliseconds); }
        var m = new Model();
        m.Answer = m.Answer with { Options = [.. Enumerable.Range(1, 3).Select(k => new DraftProposal("x" + k, "h", "", "b", "session_data", "e", "r", "v", null,
            [.. n.Tracks.Take(3).Select(t => new DraftStep("track_pan", PayloadBuilder.ShortId(t.Id), 0.1 * k, null))], [])
            { Actions = [.. n.Tracks.Skip(3).Take(3).Select(t => new DraftAction("set_track_settings", new() { ["track_index"] = t.Index, ["pan"] = 0.1 * k }, ""))] })] };
        var input = new TurnInput("x", PilotMode.Plan, s, n, null, [], [], [], null, [], [], "", []);
        var a = new PilotAssistant(m, new());
        await a.ReferenceAsync(g, default);
        for (var i = 0; i < 3; i++) { w.Restart(); await a.ReferenceAsync(g, default); o("gerçek Live: araç listesi", "ms", w.Elapsed.TotalMilliseconds); }
        for (var i = 0; i < 5; i++) { w.Restart(); await a.AskAsync(input, PayloadBuilder.Build(input), g, c.Features, null, null, default); o("gerçek Live: 3 seçenekli plan denetimi", "ms", w.Elapsed.TotalMilliseconds); }
    }
}
