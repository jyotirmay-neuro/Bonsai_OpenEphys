// Standalone integration CLI, compiled by run-gui-integration.ps1. No hardware plugins are copied.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Bonsai;
using Bonsai.Expressions;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Operators;
using Bonsai.OEconnect.Sessions;

internal static class GuiIntegrationHarness
{
    static readonly HttpClient Http = new() { BaseAddress = new Uri("http://127.0.0.1:37497"), Timeout = TimeSpan.FromSeconds(8) };
    static readonly List<string> Checks = new();
    static string Output = "";
    static Process? Gui;
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Pass(string message) { Checks.Add(message); Console.WriteLine("PASS " + message); }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 4 || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
            Console.Error.WriteLine("Requires Windows: <GUI exe> <plugin DLL> <new output dir> <repo>"); return 2;
        }
        Output = args[2];
        var originalState = Snapshot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Open Ephys"));
        int exit = 1;
        string? failure = null;
        try
        {
            // GUI 1.1 unconditionally applies installed shared-library updates, even in development mode.
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Open Ephys");
            Require(!Directory.Exists(Path.Combine(installed, "shared-api10.pending")), "Installed GUI has pending updates; refusing to touch them.");
            using (var port = new TcpListener(IPAddress.Any, 37497)) { port.Start(); port.Stop(); }
            ValidateExamples(args[3]);
            var app = Path.Combine(Output, "plugin-GUI", "Build", "Release");
            Directory.CreateDirectory(Path.Combine(app, "plugins"));
            Directory.CreateDirectory(Path.Combine(app, "shared"));
            File.Copy(args[0], Path.Combine(app, "open-ephys.exe"));
            File.Copy(args[1], Path.Combine(app, "plugins", "OEconnect.dll"));
            // Copy only runtime dependencies, never other acquisition plugins or installed config.
            foreach (var dll in Directory.EnumerateFiles(Path.GetDirectoryName(args[0])!, "*.dll"))
                File.Copy(dll, Path.Combine(app, Path.GetFileName(dll)), true);
            var sourceShared = Path.Combine(Path.GetDirectoryName(args[0])!, "shared");
            if (Directory.Exists(sourceShared)) foreach (var dll in Directory.EnumerateFiles(sourceShared, "*.dll"))
                File.Copy(dll, Path.Combine(app, "shared", Path.GetFileName(dll)), true);
            GenerateRecording(Path.Combine(app, "resources"));
            File.WriteAllText(Path.Combine(app, "empty.xml"), "<SETTINGS><INFO><VERSION>1.1.0</VERSION><PLUGIN_API_VERSION>10</PLUGIN_API_VERSION></INFO><SIGNALCHAIN/></SETTINGS>");
            var psi = new ProcessStartInfo(Path.Combine(app, "open-ephys.exe")) {
                WorkingDirectory = app, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            psi.ArgumentList.Add("--headless"); psi.ArgumentList.Add("empty.xml");
            Gui = Process.Start(psi)!;
            var stdout = Gui.StandardOutput.ReadToEndAsync();
            var stderr = Gui.StandardError.ReadToEndAsync();
            try { await ExerciseGui(args[3]); }
            catch {
                if (!Gui.HasExited) NativeStackDumper.Dump(Gui, Path.Combine(Output, "native-stacks.txt"),
                                                           Path.GetDirectoryName(args[0])!);
                throw;
            }
            finally
            {
                if (!Gui.HasExited) {
                    try { await Api("status", new { mode = "IDLE" }); await Api("quit", new { }); } catch (Exception e) { Console.WriteLine("Cleanup: " + e.Message); }
                    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    try { await Gui.WaitForExitAsync(shutdown.Token); } catch (OperationCanceledException) { Gui.Kill(true); await Gui.WaitForExitAsync(); }
                }
                File.WriteAllText(Path.Combine(Output, "gui.stdout.log"), await stdout);
                File.WriteAllText(Path.Combine(Output, "gui.stderr.log"), await stderr);
            }
            if (Environment.GetEnvironmentVariable("OEC_TEST_SOFTWARE_AUDIO") == "1") {
                Require((await stdout).Contains("Audio device name: OEconnect software clock"), "Software audio clock was not selected");
                Pass("GUI callbacks used the software audio clock without an audio device");
            }
            Require(Gui.ExitCode == 0, "GUI exited abnormally: " + Gui.ExitCode);
            Pass("GUI shut down cleanly");
            exit = 0;
        }
        catch (Exception e) { failure = e.ToString(); Console.Error.WriteLine(e); }
        finally
        {
            var finalState = Snapshot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Open Ephys"));
            if (!originalState.OrderBy(x => x.Key).SequenceEqual(finalState.OrderBy(x => x.Key))) {
                failure = (failure ?? "") + "\nInstalled GUI state changed."; exit = 1;
            } else Pass("Installed GUI profile/config/plugin files unchanged (SHA-256)");
            File.WriteAllText(Path.Combine(Output, "result.json"), JsonSerializer.Serialize(new { passed = exit == 0, checks = Checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
        }
        return exit;
    }

    static Dictionary<string, string> Snapshot(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => f.Substring(root.Length), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))))
        : new Dictionary<string, string>();

    static async Task<JsonElement> Api(string path, object? body = null)
    {
        using var response = body == null ? await Http.GetAsync("api/" + path) : await Http.PutAsync("api/" + path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        string text = await response.Content.ReadAsStringAsync();
        Require(response.IsSuccessStatusCode, path + ": " + response.StatusCode + " " + text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
    static async Task Until(Func<Task<bool>> predicate, string message, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        do {
            Require(Gui == null || !Gui.HasExited, "GUI exited while " + message);
            if (await predicate()) return;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException(message);
    }
    static async Task Mode(string mode) => await Until(async () => (await Api("status")).GetProperty("mode").GetString() == mode, "Expected GUI mode " + mode);
    static async Task<int> Add(string name, int source = 0)
    {
        await Api("processors/add", new { name, source_id = source });
        var processors = (await Api("processors")).GetProperty("processors");
        return processors.EnumerateArray().Single(p => p.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();
    }
    static async Task Param(int id, string name, object value) => await Api($"processors/{id}/parameters/{name}", new { value });

    static async Task ExerciseGui(string repo)
    {
        await Until(async () => { try { await Api("status"); return true; } catch (HttpRequestException) { return false; } }, "HTTP server startup", 30);
        await Mode("IDLE");
        int reader = await Add("File Reader");
        int bridge = await Add("OEconnect", reader);
        int record = await Add("Record Node", bridge);
        await Param(bridge, "direct_board_trigger", false);
        await Param(bridge, "channels", "0-1");
        await Param(bridge, "wakeup_batch", 4);
        var graph = await Api("processors");
        File.WriteAllText(Path.Combine(Output, "processors.json"), graph.ToString());
        var list = graph.GetProperty("processors").EnumerateArray().ToArray();
        Require(list.Length == 3, "Unexpected processor count");
        Require(list.Single(p => p.GetProperty("id").GetInt32() == record).GetProperty("predecessor").GetInt32() == bridge, "Record Node must follow OEconnect");
        Require(list.Single(p => p.GetProperty("id").GetInt32() == bridge).GetProperty("streams")[0].GetProperty("channel_count").GetInt32() == 2, "Generated source geometry missing");
        File.WriteAllText(Path.Combine(Output, "loaded.openephys.xml"), (await Api("config")).GetProperty("info").GetString());
        Pass("Loaded actual OEconnect DLL with File Reader -> OEconnect -> Record Node, no hardware plugins");
        string endpoint = "";
        await Until(() => {
            var sidecar = SidecarDiscovery.FindNewest(SidecarDiscovery.Dir());
            if (sidecar?.Pid != Gui!.Id || sidecar?.NodeId != bridge) return Task.FromResult(false);
            endpoint = "shm://" + sidecar.Value.Shm; return Task.FromResult(!string.IsNullOrEmpty(sidecar.Value.Shm));
        }, "Plugin control endpoint available while idle");
        var session = SessionRegistry.Acquire(endpoint);
        try
        {
            var errors = new ConcurrentQueue<Exception>();
            var blocks = new ConcurrentQueue<RawBlock>();
            var ttls = new ConcurrentQueue<TtlEvent>();
            long rawCount = 0, syncCount = 0;
            using var raw = new RawSamples { Endpoint = endpoint }.Process().Subscribe(b => { if (blocks.Count < 40) blocks.Enqueue(b.Clone()); Interlocked.Increment(ref rawCount); }, errors.Enqueue);
            using var ttl = new TtlEvents { Endpoint = endpoint }.Process().Subscribe(ttls.Enqueue, errors.Enqueue);
            using var sync = new SyncPoints { Endpoint = endpoint }.Process().Subscribe(_ => Interlocked.Increment(ref syncCount), errors.Enqueue);
            await Task.Delay(250);
            Require(rawCount == 0, "Continuous samples emitted while idle");
            await Command(session, OecCmds.StartAcq);
            await Mode("ACQUIRE");
            await Until(() => Task.FromResult(Interlocked.Read(ref rawCount) >= 20 && Interlocked.Read(ref syncCount) > 0), "Bonsai raw data and SYNC after wire START_ACQ");
            Require(errors.IsEmpty, "Bonsai reader error: " + string.Join(";", errors));
            foreach (var b in blocks) {
                Require(b.NumChannels == 2 && b.NumSamples > 0 && b.Samples.Length == 2 * b.NumSamples, "Wrong RawBlock shape");
                var samples = b.Samples.ToArray();
                for (int s = 0; s < b.NumSamples; ++s)
                    Require(samples[b.NumSamples + s] - samples[s] == 2000, "Generated two-channel pattern corrupted");
            }
            Require(blocks.Select(b => b.SampleIndex).Distinct().Count() > 5, "Sample clock did not advance");
            Require(session.Streams.Length == 1 && session.Streams.Span[0].NumChannels == 2, "SYNC stream geometry missing");
            Pass("Idle wire START_ACQ; actual Bonsai RawSamples/SYNC decode and exact generated channel pattern");
            await Until(() => Task.FromResult(session.Descriptors.Count == 1 && session.Descriptors[0].Channels.Count == 2), "Channel metadata arrived");
            var channels = session.Descriptors[0].Channels;
            Require(channels[0].Name == "CH1" && channels[1].Name == "CH2" && channels.All(c => c.BitVolts == 1), "Calibration or channel names missing");
            await Until(() => Task.FromResult(!double.IsNaN(session.EstimatedLagMs)), "Per-stream clock mapping arrived");
            Pass("Channel names/calibration and independent stream clock arrive with batched wakeups");
            string recording = Path.Combine(Output, "recordings"); Directory.CreateDirectory(recording);
            await new StartRecording { Endpoint = endpoint, Directory = recording, Prefix = "integration_" }.Process(Observable.Return(0)).LastAsync();
            await Mode("RECORD");
            await new GetState { Endpoint = endpoint }.Process(Observable.Return(0)).LastAsync();
            await Until(() => Task.FromResult(session.Recording is { IsRecording: true } state && state.Prefix == "integration_" && state.RecordNodes.Any(n => n.NodeId == record && n.Directory.Length > 0)), "Recording-state directory, prefix and Record Node telemetry");
            // GUI RECORD denotes the requested mode. GUI 1.1 opens files on a
            // separate writer thread before Record Node starts buffering events.
            await Until(() => Task.FromResult(Directory.EnumerateFiles(recording, "continuous.dat", SearchOption.AllDirectories).Any(f => new FileInfo(f).Length > 0)), "Record Node writer is buffering samples");
            await new SetTtl { Endpoint = endpoint, Line = 3, Edge = 1 }.Process(Observable.Return(0)).LastAsync();
            await Task.Delay(100);
            await new SetTtl { Endpoint = endpoint, Line = 3, Edge = 0 }.Process(Observable.Return(0)).LastAsync();
            await new PulseTtl { Endpoint = endpoint, Line = 5, WidthMicroseconds = 20000 }.Process(Observable.Return(0)).LastAsync();
            await Task.Delay(750);
            await new StopRecording { Endpoint = endpoint }.Process(Observable.Return(0)).LastAsync();
            await Mode("ACQUIRE");
            await Until(() => Task.FromResult(Directory.EnumerateFiles(recording, "continuous.dat", SearchOption.AllDirectories).Any(f => new FileInfo(f).Length > 0)), "Recorded continuous data exists");
            short[] states = Array.Empty<short>();
            await Until(() => {
                try {
                    states = Directory.EnumerateFiles(recording, "states.npy", SearchOption.AllDirectories).SelectMany(ReadNpyInt16).ToArray();
                    return Task.FromResult(new short[] { 4, -4, 6, -6 }.All(states.Contains));
                }
                catch (IOException) { return Task.FromResult(false); }
            }, "Record Node flushes and closes event files after STOP_RECORD");
            Require(new short[] { 4, -4, 6, -6 }.All(states.Contains), "Recorded TTL states missing SetTtl or PulseTtl edges: " + string.Join(",", states));
            Pass("Bonsai StartRecording/StopRecording and SetTtl/PulseTtl produce continuous files and all four recorded software edges");
            // TTL observation must include the generated File Reader events, not only command ACKs.
            Require(ttls.Any(e => e.Line == 0 && e.Edge == 1) && ttls.Any(e => e.Line == 0 && e.Edge == 0), "Bonsai TtlEvents did not observe generated upstream edges");
            Pass("Bonsai TtlEvents receives both upstream software TTL edges");
            await Command(session, OecCmds.StopAcq);
            await Mode("IDLE");
            await Task.Delay(250); long idleCount = Interlocked.Read(ref rawCount); await Task.Delay(300);
            Require(idleCount == Interlocked.Read(ref rawCount), "Raw samples continued after STOP_ACQ");
            while (blocks.TryDequeue(out _)) { }
            await Param(bridge, "channels", "1");
            await Command(session, OecCmds.StartAcq); await Mode("ACQUIRE");
            await Until(() => Task.FromResult(Interlocked.Read(ref rawCount) > idleCount + 10), "Data resumes after second idle wire START_ACQ");
            await Until(() => Task.FromResult(blocks.Any(b => b.NumChannels == 1 && b.Channels.Count == 1 && b.Channels[0].OriginalIndex == 1)), "Selected channel and updated metadata after restart");
            Pass("Recording-state telemetry and editable channel selection survive acquisition restart");
            await Command(session, OecCmds.StopAcq); await Mode("IDLE");
            Require(errors.IsEmpty && session.InvalidFrameCount == 0, "Reader errors or invalid frames");
            Pass("Wire STOP_ACQ and restart preserve subscriptions/control endpoint; zero invalid frames");
        }
        finally { SessionRegistry.Release(endpoint, session); }
        // Reload saved actual schema to ensure example-compatible graph serialization survives roundtrip.
        await Api("load", new { path = Path.Combine(Output, "loaded.openephys.xml") });
        await Mode("IDLE");
    }

    static async Task Command(Session session, ushort id)
    {
        uint cookie = CmdSender.NextCookie(); var ack = session.RegisterAck(cookie);
        Require(session.Transport.PostCmd(CmdSender.BuildCmd(id, cookie, ReadOnlySpan<byte>.Empty)), "Failed to queue command " + id);
        ushort status = await ack.WaitAsync(TimeSpan.FromSeconds(5));
        Require(status == (ushort)OecAckStatus.Pending || status == (ushort)OecAckStatus.Completed || status == (ushort)OecAckStatus.Ok, "Command rejected: " + id + " status " + status);
    }

    static short[] ReadNpyInt16(string file)
    {
        using var stream = File.OpenRead(file); using var reader = new BinaryReader(stream);
        Require(reader.ReadBytes(6).SequenceEqual(new byte[] { 147, 78, 85, 77, 80, 89 }), "Invalid NPY magic");
        byte major = reader.ReadByte(); reader.ReadByte(); int size = major == 1 ? reader.ReadUInt16() : checked((int)reader.ReadUInt32());
        string header = Encoding.ASCII.GetString(reader.ReadBytes(size));
        Require(header.Contains("i2"), "Expected int16 TTL states: " + header);
        var values = new List<short>(); while (stream.Position < stream.Length) values.Add(reader.ReadInt16()); return values.ToArray();
    }
    static void Npy(string file, string type, int count, Action<BinaryWriter> body)
    {
        using var w = new BinaryWriter(File.Create(file));
        w.Write(new byte[] { 147, 78, 85, 77, 80, 89, 1, 0 }); w.Write((ushort)118);
        string header = $"{{'descr': '{type}', 'fortran_order': False, 'shape': ({count},), }}";
        w.Write(Encoding.ASCII.GetBytes(header.PadRight(117) + "\n")); body(w);
    }
    static void GenerateRecording(string root)
    {
        var continuous = Path.Combine(root, "continuous", "generated"); var events = Path.Combine(root, "events", "generated", "TTL");
        Directory.CreateDirectory(continuous); Directory.CreateDirectory(events);
        using (var w = new BinaryWriter(File.Create(Path.Combine(continuous, "continuous.dat"))))
            for (int i = 0; i < 150000; ++i) { w.Write((short)(i % 1000 - 500)); w.Write((short)(i % 1000 + 1500)); }
        Npy(Path.Combine(events, "sample_numbers.npy"), "<i8", 20, w => { for (long i = 1; i <= 20; ++i) w.Write(i * 6000); });
        Npy(Path.Combine(events, "states.npy"), "<i2", 20, w => { for (int i = 0; i < 20; ++i) w.Write((short)(i % 2 == 0 ? 1 : -1)); });
        var channel = new[] { new { channel_name = "CH1", bit_volts = 1.0, type = 0 }, new { channel_name = "CH2", bit_volts = 1.0, type = 0 } };
        File.WriteAllText(Path.Combine(root, "structure.oebin"), JsonSerializer.Serialize(new Dictionary<string, object> {
            ["GUI version"] = "1.1.0",
            ["continuous"] = new[] { new { folder_name = "generated/", sample_rate = 30000, num_channels = 2, channels = channel } },
            ["events"] = new[] { new { folder_name = "generated/TTL/", channel_name = "Software TTL", description = "Generated test events", identifier = "test.ttl", sample_rate = 30000, type = "TTL", num_channels = 8 } }
        }));
    }

    static void ValidateExamples(string repo)
    {
        foreach (var path in Directory.EnumerateFiles(Path.Combine(repo, "examples"), "*.bonsai")) {
            using var reader = XmlReader.Create(path);
            var workflow = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader)!;
            workflow.Workflow.BuildObservable(); // compile every graph without subscribing or performing side effects
            Pass("Bonsai 2.9.3 loads and compiles " + Path.GetFileName(path));
        }
    }
}


internal static class NativeStackDumper
{
    delegate bool ReadMemory(IntPtr process, ulong address, IntPtr buffer, uint size, out uint read);
    delegate IntPtr FunctionTable(IntPtr process, ulong address);
    delegate ulong ModuleBase(IntPtr process, ulong address);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool GetThreadContext(IntPtr thread, IntPtr context);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, IntPtr buffer, UIntPtr size, out UIntPtr read);
    [DllImport("dbghelp.dll", CharSet = CharSet.Ansi)] static extern bool SymInitialize(IntPtr process, string path, bool invade);
    [DllImport("dbghelp.dll")] static extern bool SymCleanup(IntPtr process);
    [DllImport("dbghelp.dll")] static extern uint SymSetOptions(uint options);
    [DllImport("dbghelp.dll")] static extern IntPtr SymFunctionTableAccess64(IntPtr process, ulong address);
    [DllImport("dbghelp.dll")] static extern ulong SymGetModuleBase64(IntPtr process, ulong address);
    [DllImport("dbghelp.dll", CharSet = CharSet.Ansi)] static extern bool SymFromAddr(IntPtr process, ulong address, out ulong displacement, IntPtr symbol);
    [DllImport("dbghelp.dll")] static extern bool StackWalk64(uint machine, IntPtr process, IntPtr thread,
        IntPtr frame, IntPtr context, ReadMemory read, FunctionTable table, ModuleBase module, IntPtr translate);

    internal static void Dump(Process target, string output, string symbols)
    {
        using var log = new StreamWriter(output);
        IntPtr process = OpenProcess(0x410, false, target.Id);
        if (process == IntPtr.Zero) { log.WriteLine("Cannot open process"); return; }
        SymSetOptions(0x2 | 0x4 | 0x10);
        SymInitialize(process, symbols, true);
        try {
            var modules = target.Modules.Cast<ProcessModule>().ToArray();
            foreach (ProcessThread item in target.Threads) {
                IntPtr thread = OpenThread(0x4A, false, item.Id);
                if (thread == IntPtr.Zero) continue;
                IntPtr allocation = Marshal.AllocHGlobal(2048);
                IntPtr context = new IntPtr((allocation.ToInt64() + 15) & ~15L);
                IntPtr frame = Marshal.AllocHGlobal(4096);
                IntPtr symbol = Marshal.AllocHGlobal(2048);
                bool suspended = false;
                try {
                    Marshal.Copy(new byte[1536], 0, context, 1536);
                    Marshal.Copy(new byte[4096], 0, frame, 4096);
                    Marshal.WriteInt32(context, 48, 0x10000B);
                    suspended = SuspendThread(thread) != uint.MaxValue;
                    if (!suspended || !GetThreadContext(thread, context)) continue;
                    log.WriteLine("THREAD " + item.Id);
                    Marshal.WriteInt64(frame, 0, Marshal.ReadInt64(context, 248));
                    Marshal.WriteInt32(frame, 12, 3);
                    Marshal.WriteInt64(frame, 32, Marshal.ReadInt64(context, 160));
                    Marshal.WriteInt32(frame, 44, 3);
                    Marshal.WriteInt64(frame, 48, Marshal.ReadInt64(context, 152));
                    Marshal.WriteInt32(frame, 60, 3);
                    ReadMemory read = (IntPtr p, ulong a, IntPtr b, uint n, out uint got) => {
                        bool ok = ReadProcessMemory(p, new IntPtr(unchecked((long)a)), b, (UIntPtr)n, out var amount);
                        got = (uint)amount; return ok;
                    };
                    FunctionTable table = SymFunctionTableAccess64;
                    ModuleBase module = SymGetModuleBase64;
                    for (int depth = 0; depth < 50; depth++) {
                        ulong address = unchecked((ulong)Marshal.ReadInt64(frame));
                        if (address == 0) break;
                        Marshal.Copy(new byte[2048], 0, symbol, 2048);
                        Marshal.WriteInt32(symbol, 0, 88);
                        Marshal.WriteInt32(symbol, 80, 1900);
                        if (SymFromAddr(process, address, out var displacement, symbol))
                            log.WriteLine("  " + Marshal.PtrToStringAnsi(IntPtr.Add(symbol, 84)) + "+0x" + displacement.ToString("x"));
                        else {
                            var image = modules.FirstOrDefault(m => address >= (ulong)m.BaseAddress.ToInt64() &&
                                address < (ulong)m.BaseAddress.ToInt64() + (ulong)m.ModuleMemorySize);
                            log.WriteLine("  " + (image?.ModuleName ?? "?") + " 0x" + address.ToString("x"));
                        }
                        if (!StackWalk64(0x8664, process, thread, frame, context, read, table, module, IntPtr.Zero)) break;
                    }
                    GC.KeepAlive(read); GC.KeepAlive(table); GC.KeepAlive(module);
                } catch (Exception error) { log.WriteLine(error.Message); }
                finally {
                    if (suspended) ResumeThread(thread);
                    CloseHandle(thread);
                    Marshal.FreeHGlobal(symbol); Marshal.FreeHGlobal(frame); Marshal.FreeHGlobal(allocation);
                }
            }
        } finally { SymCleanup(process); CloseHandle(process); }
    }
}
