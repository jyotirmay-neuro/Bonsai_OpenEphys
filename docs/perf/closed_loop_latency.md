# Measure closed-loop latency

Measure latency on the computer, acquisition system and output device used for
your experiment. Software timestamps alone do not measure the delay between a
physical input and a physical output.

## Prepare a loopback measurement

Use an oscilloscope or independent acquisition device to observe a repeatable
input event and the resulting output. If your equipment supports loopback,
connect a compatible output to a digital input and record both events. Check
voltage levels, grounding and connector assignments in the device manuals.

In Open Ephys, place OEconnect after the source or detector used to trigger the
response. Add the required output plugin downstream and record the relevant
input and output events with a Record Node.

In Bonsai, build the response workflow, for example `Spikes → PulseTtl`, and
select the intended electrode, unit, line and pulse width. Use an explicit
endpoint if multiple OEconnect nodes are running.

## Collect and compare

1. Confirm that both input and output are visible before collecting measurements.
2. Run enough trials to characterize typical delay and occasional long delays.
3. Measure input-to-output delay and pulse width with the independent instrument.
4. Repeat with the visualization, recording and processing workload expected
   during the experiment.
5. Compare shared memory and ZeroMQ if both are candidates for your setup.

Report the median, a high percentile such as the 99th, the largest observed
delay and the number of missing responses. Include the trial count, sample
rates, block size, GUI and plugin versions, transport and output device so the
measurement can be reproduced.

## Interpret the result

A command acknowledgement confirms software completion, rather than an observed
physical edge. A pulse scheduled in sample units can still experience output
plugin or hardware delay. Unsynchronized computers' wall clocks cannot establish
physical latency on their own.

If delays or losses increase, inspect `OpenEphysSession.DropCount`, simplify the
Bonsai workflow, and repeat the measurement. Ring depth can absorb brief stalls;
it cannot compensate for sustained processing overload. Keep **Wakeup batch** at
1 when evaluating timing-sensitive shared-memory workflows.
