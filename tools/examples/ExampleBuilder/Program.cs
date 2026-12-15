// Generates, validates and runs the example workflows in examples/.
//
//   ExampleBuilder generate <examples dir>          write every example (canonical Bonsai XML)
//   ExampleBuilder validate <examples dir>          load + compile each file; fail if not canonical
//   ExampleBuilder run <file.bonsai> <seconds> [Type.Property=value ...]
//                                                   run headless against a live Open Ephys,
//                                                   then stop it the way Bonsai's Stop button does
//
// Workflows are built from the real operator types, so a renamed or mistyped
// property is a compile error here instead of a value Bonsai silently drops.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using Bonsai;
using Bonsai.Dag;
using Bonsai.Dsp;
using Bonsai.Expressions;
using Bonsai.IO;
using Bonsai.OEconnect.Operators;
using Bonsai.Reactive;
using Timer = Bonsai.Reactive.Timer;
using Node = Bonsai.Dag.Node<Bonsai.Expressions.ExpressionBuilder, Bonsai.Expressions.ExpressionBuilderArgument>;

namespace ExampleBuilder;

internal sealed class Graph
{
    internal readonly ExpressionBuilderGraph Workflow = new();

    internal Node Add(object element) =>
        Workflow.Add(element as ExpressionBuilder ?? new CombinatorBuilder { Combinator = element });

    /// <summary>Adds the elements in a line, each feeding the next. Returns the last.</summary>
    internal Node Chain(Node? from, params object[] elements)
    {
        var previous = from;
        foreach (var element in elements)
        {
            var node = Add(element);
            if (previous != null) Edge(previous, node);
            previous = node;
        }
        return previous!;
    }

    internal Node Chain(params object[] elements) => Chain(null, elements);

    internal void Edge(Node from, Node to, int input = 0) =>
        Workflow.AddEdge(from, to, new ExpressionBuilderArgument(input));

    internal void Note(string title, string text) =>
        Add(new AnnotationBuilder { Name = title, Text = text });

    /// <summary>A Condition node passing inputs whose member compares to a value.</summary>
    internal static Condition Where(string member, BinaryOperatorBuilder comparison)
    {
        var inner = new Graph();
        inner.Chain(new WorkflowInputBuilder(), new MemberSelectorBuilder { Selector = member },
                    comparison, new WorkflowOutputBuilder());
        return new Condition(inner.Workflow);
    }
}

internal static class Examples
{
    const string Endpoint = "";   // empty = the only BonLink node on this computer

    static CsvWriter Csv(string file, string? selector = null) => new()
    {
        FileName = file, Suffix = PathSuffix.Timestamp, IncludeHeader = true,
        Selector = selector
    };

    static Timer Every(TimeSpan period, TimeSpan? first = null) =>
        new() { DueTime = first ?? TimeSpan.Zero, Period = period };

    internal static readonly Dictionary<string, Func<Graph>> All = new()
    {
        ["01_connection_check"] = () =>
        {
            var g = new Graph();
            g.Note("01 - Connection check",
                "Start acquisition in Open Ephys, then press **Start** here.\n\n" +
                "* **OpenEphysSession**: IsConnected should be True, FrameCount rising, DropCount 0.\n" +
                "* **ChannelMetadata**: one entry per stream with channel names and units.\n" +
                "* **SyncPoints**: one per second while acquiring.\n\n" +
                "Double-click a node while running to open its visualizer.");
            g.Add(new OpenEphysSession { Endpoint = Endpoint });
            g.Add(new ChannelMetadata { Endpoint = Endpoint });
            g.Add(new SyncPoints { Endpoint = Endpoint });
            return g;
        },

        ["02_view_raw_signal"] = () =>
        {
            var g = new Graph();
            g.Note("02 - View the raw signal",
                "Shows the live signal in microvolts.\n\n" +
                "Run, then double-click **ToMat** to open the waveform view " +
                "(rows = channels). Set **SourceId** on RawSamples to pick one stream " +
                "of a multi-stream source; -1 receives all.");
            g.Chain(new RawSamples { Endpoint = Endpoint, SourceId = 0 }, new ToMicrovolts(), new ToMat());
            return g;
        },

        ["03_view_filtered_signal"] = () =>
        {
            var g = new Graph();
            g.Note("03 - View a filtered signal",
                "Open Ephys chain: Source -> Bandpass Filter -> BonLink (Stream label = Filtered).\n\n" +
                "BonLink does not filter; it forwards what arrives. With two BonLink nodes " +
                "(one Raw, one Filtered) set **Endpoint** to node:<id> of the filtered one.");
            g.Chain(new FilteredSamples { Endpoint = Endpoint, SourceId = 0 }, new ToMicrovolts(), new ToMat());
            return g;
        },

        ["04_view_spikes_and_ttl"] = () =>
        {
            var g = new Graph();
            g.Note("04 - View spikes and TTL inputs",
                "Spikes need a **Spike Detector** before BonLink in Open Ephys. TtlEvents shows " +
                "digital-input edges (e.g. acquisition-board inputs).\n\n" +
                "Each node also writes a CSV next to this workflow (logs\\\\).");
            g.Chain(new Spikes { Endpoint = Endpoint },
                    Csv("logs\\spikes_.csv", "SampleIndex,ElectrodeId,UnitId,Threshold"));
            g.Chain(new TtlEvents { Endpoint = Endpoint },
                    Csv("logs\\ttl_inputs_.csv", "SampleIndex,Line,Edge"));
            return g;
        },

        ["05_ttl_output_test"] = () =>
        {
            var g = new Graph();
            g.Note("05 - TTL output test",
                "Sends a 100 ms pulse on TTL line 0 once per second.\n\n" +
                "The pulses are Open Ephys events (see them in a Record Node or the LFP " +
                "Viewer's event overlay). For a real electrical pulse add an output plugin " +
                "after BonLink (Acq Board Output, Arduino Output) or turn on **Board trigger**.");
            g.Chain(Every(TimeSpan.FromSeconds(1)),
                    new PulseTtl { Endpoint = Endpoint, Line = 0, WidthMicroseconds = 100_000 });
            return g;
        },

        ["06_recording_control_test"] = () =>
        {
            var g = new Graph();
            g.Note("06 - Recording control test",
                "Press **Start**: Open Ephys starts recording. Press **Stop**: it stops.\n\n" +
                "The node's output shows the recording folder and recording number. " +
                "Acquisition must already be running in Open Ephys.");
            g.Add(new RecordWhileRunning { Endpoint = Endpoint, Prefix = "bonsai_test_" });
            g.Add(new RecordingStates { Endpoint = Endpoint });
            return g;
        },

        ["10_stimulus_heartbeat_recording"] = () =>
        {
            var g = new Graph();
            g.Note("10 - Stimulus + heartbeat, recording controlled from Bonsai",
                "1. In Open Ephys: Source -> (Spike Detector) -> BonLink -> Record Node. Press Play.\n" +
                "2. Here press **Start**. Open Ephys starts recording (folder prefix stim_heartbeat_).\n" +
                "3. Once recording is confirmed:\n" +
                "   * **stimulus**: 1 s pulse on TTL line 0 every 10 s (0.1 Hz), first after 5 s;\n" +
                "   * **heartbeat**: 50 ms pulse on TTL line 1 every 0.5 s (2 Hz).\n" +
                "4. Press **Stop**: recording stops.\n\n" +
                "Saved next to this workflow in logs\\\\: run_log_<time>.csv (every event with " +
                "host time and Open Ephys sample number), spikes_<time>.csv and raw_<time>.bin " +
                "(the streamed signal, int16, channels interleaved like Open Ephys' continuous.dat). " +
                "Both TTL lines are also saved by the Open Ephys Record Node.\n\n" +
                "Visualize: ToMat (signal), Spikes, OpenEphysSession (health).");

            // Recording: starts with the workflow, stops with it. Everything else waits for it.
            var recording = g.Chain(new RecordWhileRunning { Endpoint = Endpoint, Prefix = "stim_heartbeat_" },
                                    new BehaviorSubject { Name = "Recording" });
            var recordingLog = g.Chain(recording, new MarkEvent { Endpoint = Endpoint, Label = "recording_started" });

            Node Protocol(string label, TimeSpan period, TimeSpan first, byte line, uint widthUs)
            {
                var timer = g.Add(Every(period, first));
                var whenRecording = g.Add(new SubscribeWhen());
                g.Edge(timer, whenRecording, 0);
                g.Edge(g.Add(new SubscribeSubject { Name = "Recording" }), whenRecording, 1);
                return g.Chain(whenRecording,
                    new PulseTtl { Endpoint = Endpoint, Line = line, WidthMicroseconds = widthUs },
                    new MarkEvent { Endpoint = Endpoint, Label = label });
            }
            var stimulus = Protocol("stimulus", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), 0, 1_000_000);
            var heartbeat = Protocol("heartbeat", TimeSpan.FromMilliseconds(500), TimeSpan.Zero, 1, 50_000);

            var log = g.Add(new Bonsai.Reactive.Merge());
            g.Edge(recordingLog, log, 0);
            g.Edge(stimulus, log, 1);
            g.Edge(heartbeat, log, 2);
            g.Chain(log, Csv("logs\\run_log_.csv"));

            // Data: visualize in microvolts, save the raw stream, log spikes.
            var raw = g.Add(new RawSamples { Endpoint = Endpoint, SourceId = 0 });
            g.Chain(raw, new ToMicrovolts(), new ToMat());
            g.Chain(raw, new ToMat(), new MatrixWriter {
                Path = "logs\\raw_.bin", Suffix = PathSuffix.Timestamp, Layout = MatrixLayout.ColumnMajor });
            g.Chain(new Spikes { Endpoint = Endpoint },
                    Csv("logs\\spikes_.csv", "SampleIndex,ElectrodeId,UnitId,Threshold"));
            g.Add(new OpenEphysSession { Endpoint = Endpoint });
            return g;
        },

        ["11_closed_loop_spike_triggered"] = () =>
        {
            var g = new Graph();
            g.Note("11 - Closed loop: spike-triggered stimulation",
                "Every spike on **electrode 0** triggers a 5 ms pulse on TTL line 2, at most " +
                "one pulse per 0.5 s (GateInterval). Change the electrode in the Condition " +
                "node (double-click to edit) and the line/width in PulseTtl.\n\n" +
                "Open Ephys chain: Source -> Bandpass Filter -> Spike Detector -> BonLink -> " +
                "Record Node (+ an output plugin for a physical pulse).\n\n" +
                "logs\\\\closed_loop_log_<time>.csv lists each trigger with its Open Ephys sample number.");
            var trigger = g.Chain(new Spikes { Endpoint = Endpoint },
                Graph.Where("ElectrodeId", new EqualBuilder { Operand = new IntProperty { Value = 0 } }),
                new GateInterval { Interval = TimeSpan.FromMilliseconds(500) },
                new PulseTtl { Endpoint = Endpoint, Line = 2, WidthMicroseconds = 5_000 },
                new MarkEvent { Endpoint = Endpoint, Label = "spike_triggered_pulse" });
            g.Chain(trigger, Csv("logs\\closed_loop_log_.csv"));
            g.Add(new OpenEphysSession { Endpoint = Endpoint });
            return g;
        },

        ["12_closed_loop_threshold"] = () =>
        {
            var g = new Graph();
            g.Note("12 - Closed loop: signal-threshold stimulation",
                "Watches **channel 0**. When the signal goes beyond 100 µV (either sign) a 10 ms " +
                "pulse goes out on TTL line 3, at most one per second.\n\n" +
                "Tune: SelectChannels (channel), Threshold.ThresholdValue (µV), GateInterval " +
                "(refractory time), PulseTtl (line, width). Double-click **ToMat** to see the " +
                "signal being tested. ConvertScale turns the samples into 32-bit numbers, which Threshold needs.\n\n" +
                "logs\\\\threshold_log_<time>.csv lists each trigger with its Open Ephys sample number.");
            var signal = g.Chain(new RawSamples { Endpoint = Endpoint, SourceId = 0 },
                                 new ToMicrovolts(), new ToMat(),
                                 new SelectChannels { Channels = new[] { 0 } });
            var trigger = g.Chain(signal, new Abs(),
                new ConvertScale { Depth = OpenCV.Net.Depth.F32 },   // OpenCV Threshold needs 32-bit samples
                new Threshold { ThresholdValue = 100, MaxValue = 1, ThresholdType = OpenCV.Net.ThresholdTypes.Binary },
                new CountNonZero(),
                Graph.Where("", new GreaterThanBuilder { Operand = new IntProperty { Value = 0 } }),
                new GateInterval { Interval = TimeSpan.FromSeconds(1) },
                new PulseTtl { Endpoint = Endpoint, Line = 3, WidthMicroseconds = 10_000 },
                new MarkEvent { Endpoint = Endpoint, Label = "threshold_pulse" });
            g.Chain(trigger, Csv("logs\\threshold_log_.csv"));
            return g;
        },
    };
}

internal static class Program
{
    static readonly XmlWriterSettings WriterSettings = new()
    {
        Indent = true, Encoding = new UTF8Encoding(false), NewLineChars = "\n"
    };

    static string Serialize(WorkflowBuilder workflow)
    {
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(new StringWriterUtf8(text), WriterSettings))
            WorkflowBuilder.Serializer.Serialize(writer, workflow);
        return text.ToString().Replace("\r\n", "\n") + "\n";
    }

    sealed class StringWriterUtf8 : StringWriter
    {
        internal StringWriterUtf8(StringBuilder builder) : base(builder) { }
        public override Encoding Encoding => new UTF8Encoding(false);
    }

    static WorkflowBuilder Load(string path)
    {
        using var reader = XmlReader.Create(path);
        return (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader)!;
    }

    static int Main(string[] args)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "generate": return Generate(args[1]);
                case "validate": return Validate(args[1]);
                case "run": return Run(args[1], double.Parse(args[2]), args.Skip(3).ToArray());
                default:
                    Console.Error.WriteLine("usage: generate <dir> | validate <dir> | run <file> <seconds> [Type.Property=value...]");
                    return 2;
            }
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static int Generate(string dir)
    {
        foreach (var example in Examples.All)
        {
            var workflow = new WorkflowBuilder(example.Value().Workflow);
            workflow.Workflow.Build();   // type-check every edge before writing
            var path = Path.Combine(dir, example.Key + ".bonsai");
            File.WriteAllText(path, Serialize(workflow), new UTF8Encoding(false));
            Console.WriteLine("wrote " + path);
        }
        return Validate(dir);
    }

    static int Validate(string dir)
    {
        int failures = 0;
        foreach (var path in Directory.EnumerateFiles(dir, "*.bonsai").OrderBy(p => p))
        {
            try
            {
                var workflow = Load(path);
                workflow.Workflow.Build();
                var canonical = Serialize(workflow);
                var actual = File.ReadAllText(path).Replace("\r\n", "\n");
                if (canonical != actual)
                    throw new InvalidDataException("file is not in canonical form: values may be dropped " +
                                                   "on load. Regenerate it with 'generate'.");
                Console.WriteLine("ok   " + Path.GetFileName(path));
            }
            catch (Exception error)
            {
                ++failures;
                Console.WriteLine("FAIL " + Path.GetFileName(path) + ": " + error.Message);
            }
        }
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Sets Type.Property=value on every matching operator, including nested workflows.</summary>
    static void Override(ExpressionBuilderGraph graph, string assignment)
    {
        var parts = assignment.Split(new[] { '=' }, 2);
        var target = parts[0].Split('.');
        int hits = 0;
        void Visit(ExpressionBuilderGraph g)
        {
            foreach (var node in g)
            {
                var builder = ExpressionBuilder.Unwrap(node.Value);
                if (builder is IWorkflowExpressionBuilder nested && nested.Workflow != null) Visit(nested.Workflow);
                var element = builder is CombinatorBuilder c ? c.Combinator : builder;
                if (element.GetType().Name != target[0]) continue;
                var property = TypeDescriptor.GetProperties(element)[target[1]] ??
                               throw new ArgumentException("no property " + assignment);
                property.SetValue(element, property.Converter.ConvertFromInvariantString(parts[1]));
                ++hits;
            }
        }
        Visit(graph);
        if (hits == 0) throw new ArgumentException("nothing matched " + assignment);
    }

    static int Run(string path, double seconds, string[] overrides)
    {
        var workflow = Load(path);
        foreach (var assignment in overrides) Override(workflow.Workflow, assignment);
        var errors = new List<Exception>();
        bool completed = false;
        // The inspectable graph is what the Bonsai editor runs: each node reports its output,
        // so a run can show what every node emitted and not only whether it failed.
        var graph = workflow.Workflow.ToInspectableGraph();
        var observable = graph.BuildObservable();
        var probes = new List<Probe>();
        foreach (var node in graph)
        {
            var inspect = node.Value as InspectBuilder;
            if (inspect == null || inspect.Output == null) continue;
            var name = ExpressionBuilder.GetElementDisplayName(inspect.Builder);
            if (inspect.Builder is AnnotationBuilder) continue;
            var probe = new Probe { Name = name };
            probes.Add(probe);
            inspect.Output.Merge().Subscribe(value => { Interlocked.Increment(ref probe.Count); probe.Last = value; }, _ => { });
        }
        Console.WriteLine($"running {Path.GetFileName(path)} for {seconds} s in {Environment.CurrentDirectory}");
        var subscription = observable.Subscribe(_ => { }, e => { lock (errors) errors.Add(e); }, () => completed = true);
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline && errors.Count == 0 && !completed) Thread.Sleep(100);
        subscription.Dispose();   // what Bonsai's Stop button does
        Console.WriteLine(completed ? "workflow completed" : "workflow stopped");
        foreach (var probe in probes)
        {
            var last = probe.Last == null ? "" : probe.Last.ToString().Replace("\r", " ").Replace("\n", " ");
            if (last.Length > 90) last = last.Substring(0, 90) + "...";
            Console.WriteLine($"  {probe.Count,8}  {probe.Name,-24} {last}");
        }
        foreach (var error in errors) Console.WriteLine("ERROR " + error);
        return errors.Count == 0 ? 0 : 1;
    }

    sealed class Probe { public string Name; public long Count; public object Last; }
}
