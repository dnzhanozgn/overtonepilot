using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

public sealed class FakeParameter(string name, double value, double min, double max, Func<double, string>? show = null)
{
    public string Name = name;
    public double Value = value, Min = min, Max = max;
    public bool Quantized, Enabled = true;
    public int Automation;
    public Func<double, string> Show = show ?? (v => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
}

public sealed class FakeDevice(string name, params FakeParameter[] parameters)
{
    public string Name = name;
    public List<FakeParameter> Parameters = [.. parameters];
    /// <summary>Yan zincir girişi; null ise cihazın girişi yoktur.</summary>
    public (string Type, string Channel)? Input;
    /// <summary>Rack zincirleri; null ise cihaz rack değildir.</summary>
    public List<(string Name, List<FakeDevice> Devices)>? Chains;
    public List<(int Note, string Name, bool Mute)> Pads = [];
}

public sealed class FakeClip(string name, double length)
{
    public string Name = name;
    public double Length = length;
    public JsonArray Notes = [];
    public bool Warping = true;
    public Dictionary<string, List<(double Time, double Value)>> Envelopes = [];
}

public sealed class FakeTrack(int id, string name, params FakeDevice[] devices)
{
    public int Id = id;
    public string Name = name;
    public double Volume = 0.7123456789, Pan;
    public bool Mute, Arm, Frozen;
    public double[] Sends = [0.1];
    public List<FakeDevice> Devices = [.. devices];
    public List<(string Name, double Start, double End)> Clips = [];
    public Dictionary<int, FakeClip> Slots = [];
    public string Type = "audio";
    public bool IsGroup;
    public string OutputType = "Master", OutputChannel = "Track In";
    public int Monitoring = 1;
}

/// <summary>Bir yazma çağrısının sonucunu bozar. Applied, hatanın yazmadan önce mi sonra mı geldiğini söyler.</summary>
public sealed record Fault(bool Applied, Func<Exception?> Throw, ToolError? Error = null);

/// <summary>Kurulu 2.0.1 sunucusunun şemalarıyla çalışan bellek içi Live. Hiçbir sürece veya porta bağlanmaz.</summary>
public sealed class FakeLive : IToolClient
{
    public string Scope = "s1";
    public string? Path = @"C:\Muzik\deneme.als";
    public string? SetName = "deneme";
    public string LiveVersion = "11.3.43", BridgeVersion = "2.0.1";
    public int Protocol = 2;
    public bool Reachable = true, Playing, RecordMode, LoopEnabled = true;
    public double Tempo = 120, LoopStart = 32, LoopLength = 32;
    public int? SavedLanes = 0;
    public List<string> Capabilities = ["stable_track_guards", "operation_receipts", "recording_sample_bounds", "confirmed_transport"];
    public List<FakeTrack> Tracks;
    public FakeTrack Master = new(0, "Master");
    public List<FakeTrack> Returns = [new(900, "A-Reverb")];
    private int _nextId = 100;
    public List<(string Name, double Time)> Locators = [];
    public List<(string Tool, JsonObject Args)> Calls = [];
    public Dictionary<string, string> Receipts = [];
    /// <summary>Her çağrıdan önce çalışır; onay ile yazma arasına kullanıcı müdahalesi sokmak için.</summary>
    public Action<string, JsonObject>? Before;
    public Func<string, JsonObject, Fault?>? OnWrite;
    /// <summary>Gerçek sunucu gibi: adres az önce aranmadıysa bulunamaz ve yükleme reddedilir.</summary>
    public bool BrowserForgets;
    public Func<JsonObject, JsonObject>? Record;
    public Func<string, JsonObject, JsonObject>? Audio;

    public FakeLive()
    {
        static string Hz(double v) => v >= 1000 ? FormattableString.Invariant($"{v / 1000:0.00} kHz") : FormattableString.Invariant($"{v:0.0} Hz");
        static string Db(double v) => FormattableString.Invariant($"{v:0.0} dB");
        Tracks =
        [
            new(1, "Kick", new FakeDevice("EQ Eight", new FakeParameter("Device On", 1, 0, 1) { Quantized = true }, new FakeParameter("1 Gain A", 0, -15, 15, Db), new FakeParameter("1 Frequency A", 80, 10, 22000, Hz))),
            new(2, "Bass", new FakeDevice("Compressor", new FakeParameter("Threshold", -12, -60, 6, Db))) { Clips = [("Bass A", 0, 32), ("Bass B", 64, 128)] },
            new(3, "Gitar", new FakeDevice("Amp")),
            new(4, "Gitar", new FakeDevice("Chorus")),
            new(5, "Davul"),
        ];
        Tools = Schemas();
    }

    public ServerIdentity? Server => new("Ableton Live MCP Server", "2.0.1", "2025-06-18");
    public IReadOnlyDictionary<string, ToolDefinition> Tools { get; set; }
    public static string SourceDir([CallerFilePath] string p = "") => System.IO.Path.GetDirectoryName(p)!;

    public static Dictionary<string, ToolDefinition> Schemas() => JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(SourceDir(), "fixtures", "tools.json")))!.AsArray()
        .ToDictionary(t => (string)t!["name"]!, t => new ToolDefinition((string)t!["name"]!, "", (JsonObject)t["inputSchema"]!.DeepClone(), (bool)t["readOnly"]!));

    public double SongTime { get; set; }
    /// <summary>Live'ın çalmaya başlayacağı yer. Gerçek Live gibi konum taşınınca değil, yalnız locator'a atlayınca değişir.</summary>
    public double PlayStart { get; set; }

    public IEnumerable<(string Tool, JsonObject Args)> Writes => Calls.Where(c => !Tools[c.Tool].ReadOnly);

    public Task<ToolResult> CallAsync(string tool, JsonObject args, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Tools.TryGetValue(tool, out var d)) throw new ToolUnavailableException(tool);
        SchemaCheck.Validate(d, args);
        Before?.Invoke(tool, args);
        Calls.Add((tool, (JsonObject)args.DeepClone()));
        if (tool is "analyze_audio_file" or "compare_audio_files") return Ok(Audio?.Invoke(tool, args) ?? throw new InvalidOperationException("ses yok"));
        if (tool == "describe_capabilities") return Ok([]);
        if (!Reachable) return Fail(new("AbletonNotConnectedError", "Live'a ulaşılamadı", MayHaveApplied: false));
        if (tool == "record_section") return Ok(Record?.Invoke(args) ?? throw new InvalidOperationException("kayıt beklenmiyordu"));
        if (!d.ReadOnly)
        {
            var f = OnWrite?.Invoke(tool, args);
            if (f is null || f.Applied) if (Write(tool, args) is { } error) return Fail(error);
            if (f?.Throw() is { } x) throw x;
            return f?.Error is { } e ? Fail(e) : Ok(new() { ["message"] = "ok" });
        }
        try { return Ok(Read(tool, args)); }
        catch (NoClip) { return Fail(new("AbletonCommandError", "No clip in slot", MayHaveApplied: false)); }
    }

    private sealed class NoClip : Exception;
    private static Task<ToolResult> Ok(JsonObject o) => Task.FromResult(new ToolResult(o, null));
    private static Task<ToolResult> Fail(ToolError e) => Task.FromResult(new ToolResult([], e));

    private ToolError? Write(string tool, JsonObject a)
    {
        var t = On(a);
        if (t != Master && (string?)a["expected_track_id"] is { } guard && guard != Id(t)) return new("AbletonCommandError", "Stale track reference", MayHaveApplied: false);
        int S() => (int)a["clip_index"]!;
        switch (tool)
        {
            case "create_track" when (string?)a["kind"] == "return":
                Returns.Add(new(_nextId++, $"{(char)('A' + Returns.Count)}-{(string?)a["name"] ?? "Return"}"));
                foreach (var each in Tracks) each.Sends = [.. each.Sends, 0];
                return null;
            case "delete_track" when (string?)a["track_type"] == "return":
                var gone = (int)a["track_index"]!;
                Returns.RemoveAt(gone);
                foreach (var each in Tracks) each.Sends = [.. each.Sends.Where((_, i) => i != gone)];
                return null;
            case "insert_rack_chain": t.Devices[(int)a["device_index"]!].Chains!.Add(((string?)a["name"] ?? "Chain", [])); return null;
            case "insert_device" when a["rack_index"] is { } rackAt:
                t.Devices[(int)rackAt!].Chains![(int)a["chain_index"]!].Devices.Add(new((string)a["device_name"]!));
                return null;
            case "move_device":
                var (src, dst) = (On(a, "src_"), On(a, "dst_"));
                var moved = src.Devices[(int)a["src_device_index"]!];
                src.Devices.Remove(moved);
                var to = (int?)a["dst_device_index"] ?? -1;
                dst.Devices.Insert(to < 0 ? dst.Devices.Count : to, moved);
                return null;
            case "set_device_routing":
                var routed = t.Devices[(int)a["device_index"]!];
                // Gerçek Live gibi: kaynak değişince kanal kendiliğinden ilk seçeneğe döner.
                routed.Input = (string?)a["field"] == "input_routing_type" ? ((string)a["display_name"]!, "Pre FX") : (routed.Input!.Value.Type, (string)a["display_name"]!);
                return null;
            case "write_automation":
                t.Slots[S()].Envelopes[$"{a["device_index"]}:{a["parameter"]}"] = [.. ((JsonArray)a["points"]!).Select(x => (N(x!["time"]), N(x["value"])))];
                return null;
            case "clear_automation": t.Slots[S()].Envelopes.Remove($"{a["device_index"]}:{a["parameter"]}"); return null;
            case "set_drum_pad":
                var pads = t.Devices[(int)a["device_index"]!].Pads;
                var hit = pads.FindIndex(x => x.Note == (int)a["note"]!);
                pads[hit] = (pads[hit].Note, (string?)a["name"] ?? pads[hit].Name, (bool?)a["mute"] ?? pads[hit].Mute);
                return null;
            case "create_track":
                var made = new FakeTrack(_nextId++, (string?)a["name"] ?? "MIDI") { Volume = 0.85, Type = (string?)a["kind"] ?? "midi" };
                var at = (int?)a["index"] ?? -1;
                Tracks.Insert(at < 0 ? Tracks.Count : at, made);
                return null;
            case "delete_track":
                // Gerçek Live gibi: silinen kanala bağlı çıkışlar "Sends Only", yan zincirler "No Input" olur.
                var lost = $"{Tracks.IndexOf(t) + 1}-{t.Name}";
                Tracks.Remove(t);
                foreach (var each in Tracks)
                {
                    if (each.OutputType == lost) each.OutputType = "Sends Only";
                    foreach (var fx in each.Devices) if (fx.Input?.Type == lost) fx.Input = ("No Input", "");
                }
                return null;
            case "delete_device": t.Devices.RemoveAt((int)a["device_index"]!); return null;
            case "insert_device":
                var spot = (int?)a["device_index"] ?? -1;
                t.Devices.Insert(spot < 0 ? t.Devices.Count : spot, new((string)a["device_name"]!, new FakeParameter("Device On", 1, 0, 1), new FakeParameter("Ceiling", 0, -24, 0, v => FormattableString.Invariant($"{v:0.00} dB")))
                { Chains = ((string)a["device_name"]!).EndsWith("Rack") ? [] : null, Input = (string)a["device_name"]! == "Compressor" ? ("No Input", "") : null });
                return null;
            case "load_browser_item" when BrowserForgets && !Calls.TakeLast(12).Any(c => ((string)a["uri"]!).Contains("#Dynamics:") // Gerçek Live 11'de arama alt klasöre inmez.
                ? c.Tool == "browse_library" && (string?)c.Args["path"] == "audio_effects/Dynamics"
                : c.Tool == "search_browser" && ((string)a["uri"]!).EndsWith(Uri.EscapeDataString((string)c.Args["query"]!))):
                return new("AbletonCommandError", "Browser URI lookup incomplete; use search_browser to obtain a fresh URI", MayHaveApplied: false);
            case "load_browser_item":
                var name = Uri.UnescapeDataString(((string)a["uri"]!).Split(':', '#')[^1]);
                t.Devices.Add(new(name, new FakeParameter("Device On", 1, 0, 1), new FakeParameter("Ceiling", 0, -24, 0, v => FormattableString.Invariant($"{v:0.00} dB"))));
                return null;
            case "write_clip_notation":
                t.Slots[S()] = new("", LiveGateway.D(a["length"]) ?? 4) { Notes = [new JsonObject { ["pitch"] = 36, ["start_time"] = 0.0, ["duration"] = 0.25, ["velocity"] = 100 }] };
                return null;
            case "edit_notes":
                if ((bool?)a["replace"] == true) t.Slots[S()].Notes = (JsonArray)a["add"]!.DeepClone();
                else foreach (var n in (JsonArray)a["add"]!) t.Slots[S()].Notes.Add(n!.DeepClone());
                return null;
            case "delete_clip": t.Slots.Remove(S()); return null;
            case "create_clip": t.Slots[S()] = new(System.IO.Path.GetFileNameWithoutExtension((string)a["audio_path"]!), Core.Audio.AudioFiles.Seconds((string)a["audio_path"]!)!.Value * Tempo / 60); return null;
            case "set_clip_settings": if (a["name"] is { } clipName) t.Slots[S()].Name = (string)clipName!; if (a["warping"] is { } warp) t.Slots[S()].Warping = (bool)warp!; return null;
            case "duplicate_track": Tracks.Insert((int)a["track_index"]! + 1, new FakeTrack(_nextId++, t.Name, [.. t.Devices]) { Clips = [.. t.Clips], Volume = t.Volume, Type = t.Type }); return null;
            case "duplicate_to_arrangement":
                var c = t.Slots[S()];
                var start = N(a["destination_time"]);
                t.Clips.RemoveAll(x => x.Start < start + c.Length && x.End > start);
                t.Clips.Add((c.Name, start, start + c.Length));
                // Gerçek Live gibi: klipteki çizgi kanalın Arrangement otomasyonuna yazılır ve klip silinse de kalır.
                foreach (var key in c.Envelopes.Keys.Select(k => k.Split(':', 2))) t.Devices[int.Parse(key[0])].Parameters.First(q => q.Name == key[1]).Automation = 1;
                SongTime = start;
                return null;
            case "transport" when (string?)a["action"] == "stop": Playing = false; return null;
            case "transport" when (string?)a["action"] == "jump_to_locator": SongTime = PlayStart = Locators[(int)a["locator_index"]!].Time; return null;
            case "edit_locator" when (string?)a["op"] == "create": Locators.Insert(0, ("yeni", N(a["time"]))); return null;
            case "edit_locator": Locators.RemoveAll(l => l.Time == N(a["time"])); return null;
            case "transport" when (string?)a["action"] == "seek": SongTime = N(a["time"]); return null;
            case "delete_arrangement_clip": t.Clips.RemoveAt((int)a["arrangement_clip_index"]!); return null;
            case "create_locator":
                if (a["name"] is not null && LiveVersion.StartsWith("11")) return new("AbletonCommandError", "can't set attribute", MayHaveApplied: false);
                Locators.Add(((string?)a["name"] ?? (Locators.Count + 1).ToString(), N(a["time"])));
                return null;
            case "set_session_settings": if (a["tempo"] is { } bpm) Tempo = N(bpm); return null;
            case "set_track_settings" or "set_device_parameter": break;
            default: throw new InvalidOperationException(tool);
        }
        if (a["values"] is JsonObject values)
        {
            var ps = t.Devices[(int)a["device_index"]!].Parameters;
            foreach (var (k, want) in values)
                (ps.FirstOrDefault(x => x.Name == k) ?? ps[int.Parse(k)]).Value = want!.GetValueKind() == System.Text.Json.JsonValueKind.String ? DisplayValue.Parse((string)want!)!.Value.Value : N(want);
            return null;
        }
        if (tool == "set_device_parameter")
        {
            var p = t.Devices[(int)a["device_index"]!].Parameters[(int)a["parameter"]!];
            p.Value = a["value"]!.GetValueKind() == System.Text.Json.JsonValueKind.String ? DisplayValue.Parse((string)a["value"]!)!.Value.Value : N(a["value"]);
            return null;
        }
        if ((string?)a["expected_track_id"] is { } id && id != Id(t)) return new("AbletonCommandError", "Stale track reference", MayHaveApplied: false);
        if (a["name"] is { } label) t.Name = (string)label!;
        if (a["volume"] is { } v) t.Volume = N(v);
        if (a["pan"] is { } q) t.Pan = N(q);
        if (a["mute"] is { } m) t.Mute = (bool)m;
        if (a["arm"] is { } arm) t.Arm = (bool)arm;
        if (a["monitoring"] is { } listen) t.Monitoring = (int)listen;
        if (a["output_routing_type"] is { } way) t.OutputType = (string)way!;
        if (a["sends"] is JsonObject s) foreach (var (k, x) in s) t.Sends[int.Parse(k)] = N(x);
        return null;
    }

    private static double N(JsonNode? n) => LiveGateway.D(n)!.Value;
    public string Id(FakeTrack t) => $"{Scope}:{t.Id}";

    private FakeTrack On(JsonObject a, string side = "") => (string?)a[side + "track_type"] != "master" && a[side + "track_index"] is { } i ? ((string?)a[side + "track_type"] == "return" ? Returns : Tracks)[(int)i!] : Master;

    /// <summary>Live'ın yönlendirme menülerindeki adlar; kanallar sıra numarasıyla yazılır.</summary>
    private IEnumerable<string> Routable => Tracks.Select((t, i) => (t, i)).Where(x => x.t.Type != "midi" || x.t.Devices.Count > 0).Select(x => $"{x.i + 1}-{x.t.Name}");
    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(n => (JsonNode)new JsonObject { ["display_name"] = n })]);

    private JsonObject Read(string tool, JsonObject a)
    {
        FakeTrack Track() => On(a);
        FakeClip Clip() => Track().Slots.GetValueOrDefault((int)a["clip_index"]!) ?? throw new NoClip();
        static JsonObject Item(string n, string path, string uri, bool load) => new() { ["name"] = n, ["path"] = path, ["uri"] = uri, ["is_loadable"] = load };
        switch (tool)
        {
            case "get_session_info" when a["operation_id"] is { } op:
                return new() { ["operation"] = new JsonObject { ["state"] = Receipts.GetValueOrDefault((string)op!, "unknown_or_expired") } };
            case "get_session_info":
                return new()
                {
                    ["tempo"] = Tempo, ["signature_numerator"] = 4, ["signature_denominator"] = 4, ["is_playing"] = Playing, ["record_mode"] = RecordMode, ["current_song_time"] = SongTime, ["song_length"] = 256.0,
                    ["loop"] = LoopEnabled, ["loop_start"] = LoopStart, ["loop_length"] = LoopLength, ["live_version"] = LiveVersion, ["set_name"] = SetName, ["file_path"] = Path,
                    ["bridge_version"] = BridgeVersion, ["bridge_protocol"] = Protocol, ["capabilities"] = new JsonArray([.. Capabilities.Select(c => (JsonNode)c)]),
                    ["locators"] = new JsonObject { ["locators"] = new JsonArray([.. Locators.Select(l => new JsonObject { ["name"] = l.Name, ["time"] = l.Time })]) },
                    ["master_track"] = new JsonObject { ["volume"] = 0.85, ["devices"] = new JsonArray() },
                };
            case "get_session_snapshot":
                return new()
                {
                    ["snapshot_scope"] = Scope, ["return_tracks"] = new JsonArray([.. Returns.Select(x => (JsonNode)x.Name)]),
                    ["tracks"] = new JsonArray([.. Tracks.Select((t, i) => new JsonObject
                    {
                        ["index"] = i, ["id"] = Id(t), ["name"] = t.Name, ["type"] = t.Type, ["muted"] = t.Mute, ["soloed"] = false, ["armed"] = t.Arm, ["volume"] = Math.Round(t.Volume, 3),
                        ["session_clip_count"] = t.Slots.Count, ["devices"] = new JsonArray([.. t.Devices.Select(d => (JsonNode)d.Name)]),
                    })]),
                };
            case "get_track_info":
                var x = Track();
                return new()
                {
                    ["routing"] = (bool?)a["include_routing"] != true ? null : new JsonObject
                    {
                        ["monitoring"] = x.Monitoring, ["output_routing_type"] = new JsonObject { ["display_name"] = x.OutputType }, ["output_routing_channel"] = new JsonObject { ["display_name"] = x.OutputChannel },
                        ["available_output_routing_types"] = Names(["Master", "Sends Only", .. Routable]), ["available_output_routing_channels"] = Names(["Track In"]),
                    },
                    ["name"] = x.Name, ["volume"] = x.Volume, ["panning"] = x.Pan, ["mute"] = x.Mute, ["arm"] = x.Arm, ["can_be_frozen"] = !Tracks.Any(o => o.Devices.Any(f => f.Input?.Type == $"{Tracks.IndexOf(x) + 1}-{x.Name}")), ["is_frozen"] = x.Frozen, ["group"] = new JsonObject { ["is_foldable"] = x.IsGroup }, ["sends"] = new JsonArray([.. x.Sends.Select(s => (JsonNode)s)]),
                    ["clip_slots"] = new JsonArray([.. x.Slots.Keys.Order().Select(k => new JsonObject { ["index"] = k })]),
                    ["devices"] = new JsonArray([.. x.Devices.Select((d, i) => new JsonObject { ["index"] = i, ["name"] = d.Name, ["class_name"] = d.Name, ["type"] = "audio_effect" })]),
                };
            case "get_device_parameters":
                var dev = Track().Devices[(int)a["device_index"]!];
                return new()
                {
                    ["device"] = dev.Name, ["class_name"] = dev.Name,
                    ["parameters"] = new JsonArray([.. dev.Parameters.Select((p, i) => (p, i)).Where(q => a["query"] is null || q.p.Name.Contains((string)a["query"]!, StringComparison.OrdinalIgnoreCase)).Select(q => new JsonObject
                    {
                        ["index"] = q.i, ["name"] = q.p.Name, ["value"] = q.p.Value, ["min"] = q.p.Min, ["max"] = q.p.Max, ["is_quantized"] = q.p.Quantized, ["is_enabled"] = q.p.Enabled, ["automation_state"] = q.p.Automation,
                        ["display"] = q.p.Show(q.p.Value), ["display_min"] = q.p.Show(q.p.Min), ["display_max"] = q.p.Show(q.p.Max),
                    })]),
                };
            case "get_device_routing":
                var side = Track().Devices[(int)a["device_index"]!].Input ?? throw new InvalidOperationException("giriş yok");
                return new()
                {
                    ["input_routing_type"] = side.Type, ["input_routing_channel"] = side.Channel, ["available_input_routing_types"] = new JsonArray(["No Input", .. Routable.Select(n => (JsonNode)n)]),
                    ["available_input_routing_channels"] = side.Type == "No Input" ? [] : new JsonArray("Pre FX", "Post FX", "Post Mixer"),
                };
            case "get_rack_info":
                var rack = Track().Devices[(int)a["device_index"]!];
                return new()
                {
                    ["chains"] = new JsonArray([.. (rack.Chains ?? []).Select((c, i) => new JsonObject { ["chain_index"] = i, ["name"] = c.Name, ["devices"] = new JsonArray([.. c.Devices.Select(d => new JsonObject { ["name"] = d.Name })]) })]),
                    ["pads"] = new JsonArray([.. rack.Pads.Select(q => new JsonObject { ["note"] = q.Note, ["name"] = q.Name, ["mute"] = q.Mute })]),
                };
            case "read_automation":
                var line = Clip().Envelopes.GetValueOrDefault($"{a["device_index"]}:{a["parameter"]}");
                var about = Track().Devices[(int)a["device_index"]!].Parameters.First(q => q.Name == (string)a["parameter"]!);
                return new()
                {
                    ["has_envelope"] = line is not null, ["min"] = about.Min, ["max"] = about.Max,
                    ["samples"] = line is null ? [] : new JsonArray([.. ((JsonArray)a["times"]!).Select(at => new JsonObject { ["time"] = N(at), ["value"] = line.Where(q => q.Time <= N(at)).Select(q => q.Value).DefaultIfEmpty(about.Value).Last() })]),
                };
            case "get_clip_info":
                var info = Clip();
                return new() { ["name"] = info.Name, ["length"] = info.Length, ["is_midi_clip"] = true, ["warping"] = info.Warping, ["loop_start"] = 0.0, ["loop_end"] = info.Length };
            case "read_clip_notation": return new() { ["length"] = 8.0, ["notation"] = "1|1 A2\n2|1 C3" };
            case "get_clip_notes": return new() { ["notes"] = Clip().Notes.DeepClone() };
            case "browse_library":
                JsonArray items = (string)a["path"]! switch
                {
                    "audio_effects" => [Item("Dynamics", "audio_effects/Dynamics", "query:AudioFx#Dynamics", false)],
                    "audio_effects/Dynamics" => [Item("Limiter", "x", "query:AudioFx#Dynamics:Limiter", true), Item("Glue Compressor", "x", "query:AudioFx#Dynamics:Glue%20Compressor", true)],
                    "instruments" => [Item("Drift", "x", "query:Synths#Drift", true)],
                    _ => [],
                };
                return new() { ["items"] = items };
            case "search_browser": return new() { ["matches"] = new JsonArray(new JsonObject { ["name"] = "Kit", ["uri"] = "userfolder:C%3A%5CUsers%5Cgizli#Kit.adg" }), ["path"] = @"C:\Users\gizli\Kit.adg" };
            case "get_arrangement_clips":
                return new() { ["clips"] = new JsonArray([.. Track().Clips.Select(c => new JsonObject { ["name"] = c.Name, ["start_time"] = c.Start, ["end_time"] = c.End, ["is_midi_clip"] = false })]) };
            case "inspect_als":
                return SavedLanes is { } lanes ? new() { ["tracks"] = new JsonArray(new JsonObject { ["name"] = Track().Name, ["automation_lanes"] = lanes }) } : [];
            default: throw new InvalidOperationException(tool);
        }
    }
}

/// <summary>Geçici klasör; test bitince silinir.</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("overtone-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Root, name);
    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}
