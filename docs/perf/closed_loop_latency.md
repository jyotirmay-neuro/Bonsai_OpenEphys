# Closed-loop latency verification (manual)

This optional rig procedure measures physical latency on your setup. Software
tests and ring throughput do not establish physical input-to-output latency.

## Equipment

- An acquisition board and output plugin with matching supported gateware and
  firmware; check the installed Open Ephys source/output plugin documentation.
- Oscilloscope with ≥ 100 MS/s and a histogram math function (e.g.
  Tektronix MDO3000 series, Picoscope 5000, equivalent).
- Function generator capable of TTL output @ 100 Hz with < 10 µs jitter.
- One BNC patch from function generator → OE board TTL-in line 0.
- One BNC patch from OE board TTL-out line 2 → scope channel 2.
- One BNC patch from function generator trigger out → scope channel 1.

## Software setup

1. Build all three subsystems in Release.
2. Install the OEconnect binary built for the actual GUI and platform.
3. Build the Bonsai workflow:
   ```
   TtlEvents → Where(it.Line == 0 && it.Edge == 1) → PulseTtl(Line = 2, WidthMicroseconds = 500)
   ```
4. OE signal chain:
   ```
   [Source] → [OEconnect: SharedMem] → [Acq Board Output] → [Record Node]
   ```
5. Configure the output plugin to consume OEconnect's TTL channel and map line 2
   to the measured physical output. Leave Direct board trigger off for this test.
6. Record the source's actual callback size/rate, transport and drop count.
   Callback size is controlled by the source, not by OEconnect.

## Run

1. Start OE acquisition. Start recording.
2. Start the Bonsai workflow.
3. Set function generator: TTL pulse, 100 Hz, 50 % duty, 3.3 V.
4. Configure scope:
   - Channel 1 (trigger): rising edge.
   - Channel 2 (output): measure time-to-rising-edge from trigger.
   - Math channel: histogram of Δt over 60 000 acquisitions (10 minutes @ 100 Hz).
   - Time/div: 200 µs.
5. Acquire for the full 10 minutes.

## Report results

Report median, p95, p99, p99.9, maximum, missed edges and pulse width for each
transport. Define the experiment's acceptable budget before the run. There is no
demonstrated universal <1 ms bound; acquisition, USB, host scheduling and output
plugin behavior are included in this measurement.

Record histogram screenshot, raw CSV, and the OE recording session ID in
the [release notes](../release-notes/) for the version under test.

## What to do if it fails

- If the source supports callback-size configuration, compare supported sizes
  while keeping channel count, rate and workload fixed.
- Heavy long-tail spikes (occasional > 5 ms): check Windows Power Plan is
  *High performance*; disable USB selective suspend; pin OE GUI process to
  one CPU package; disable Hyper-V virtualisation if not needed.
- Steady offset above target: profile with ETW; look at `process()`
  callback duration in OE.
- Anything anomalous: capture `oec_plugin_synth` traces and attach to a new
  GitHub issue under the `perf` label.
