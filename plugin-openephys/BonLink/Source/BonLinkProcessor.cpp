#include "BonLinkProcessor.h"

/* Needed for the complete GenericEditor type: GenericProcessor.h only
 * forward-declares it, so createEditor() below can't otherwise convert
 * GenericEditor* -> AudioProcessorEditor*. */
#include <EditorHeaders.h>

#include "Boards/EventBusTtlAdapter.h"
#include "Transport/ShmemTransport.h"
#include "Transport/ZmqTransport.h"

#include <cstring>
#include <cmath>
#include <random>
#include "Util/ChannelSelection.h"
#include "Util/SampleConversion.h"

extern "C" {
#include "oeconnect/sidecar.h"
#include "oeconnect/shm.h"
#include "oeconnect/hello.h"
#include "oeconnect/frame.h"
#include "oeconnect/version.h"
}

#ifndef OEC_PLUGIN_VERSION_MAJOR
#  define OEC_PLUGIN_VERSION_MAJOR 0
#endif
#ifndef OEC_PLUGIN_VERSION_MINOR
#  define OEC_PLUGIN_VERSION_MINOR 1
#endif
#ifndef OEC_PLUGIN_VERSION_PATCH
#  define OEC_PLUGIN_VERSION_PATCH 0
#endif

#if defined(_WIN32)
  #include <process.h>
  #define getpid _getpid
#else
  #include <unistd.h>
#endif

namespace oec::plugin {


namespace {
template<size_t N> void copyUtf8(char (&destination)[N], const juce::String& text) {
    std::memset(destination, 0, N);
    const auto utf8 = text.toUTF8();
    const char* bytes = utf8.getAddress();
    const size_t length = std::strlen(bytes);
    size_t count = std::min(length, N - 1);
    if (count < length)
        while (count && (static_cast<unsigned char>(bytes[count]) & 0xC0) == 0x80) --count;
    std::memcpy(destination, bytes, count);
}
}

/* Defined in BonLinkEditor.cpp (same namespace). Declared at namespace scope
 * so the call below binds to oec::plugin::createBonLinkEditor, not a
 * block-scope extern that would resolve to the global namespace. */
GenericEditor* createBonLinkEditor(BonLinkProcessor*);

BonLinkProcessor::BonLinkProcessor() : GenericProcessor("BonLink") {
    /* On plugin API v8 there is no registerParameters() hook, so parameters are
     * declared here. On v10 this expands to a no-op. */
    OEC_REGISTER_PARAMS_IN_CTOR();

}
BonLinkProcessor::~BonLinkProcessor() {
    alive_->store(false);
    stopTimer();
    stopAcquisition();
    if (slow_worker_) slow_worker_->stop();
    if (transport_) transport_->stop();
    oec_sidecar_remove((int)getpid(), getNodeId());
}

/* Categories must stay in sync with the switch in parameterValueChanged(). */
static const juce::StringArray kTransportModes { "Auto", "SharedMem", "Zmq" };
static const juce::StringArray kStreamLabels   { "Raw", "Filtered" };

/* Ring geometry choices (spec §4.7). Categorical rather than free-form so
 * slot_count is always a power of two -- oec_region_size() rejects anything else,
 * and a typo'd text box would silently refuse to start the transport. */
static const juce::StringArray kSlotSizes  { "64 KiB", "128 KiB", "256 KiB", "512 KiB", "1 MiB" };
static const juce::StringArray kSlotCounts { "64", "128", "256", "512", "1024" };
static const uint32_t kSlotSizeValues[]  = { 65536u, 131072u, 262144u, 524288u, 1048576u };
static const uint32_t kSlotCountValues[] = { 64u, 128u, 256u, 512u, 1024u };

void BonLinkProcessor::registerOecParameters() {
    /* Display names are what the editor shows; descriptions are the hover
     * tooltips. Keep both in sync with docs/bonlink-plugin.md. */
    OEC_ADD_CATEGORICAL(
        "transport", "Transport",
        "How data reaches Bonsai. Auto: shared memory, falling back to ZMQ if it "
        "cannot be created. SharedMem: same computer only (fastest). Zmq: TCP, "
        "for Bonsai on another computer (set the ZMQ fields under Advanced).",
        OEC_CATEGORIES(kTransportModes),
        /*defaultIndex=*/0, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_BOOL(
        "stream_continuous", "Send continuous",
        "Send the continuous signal arriving at this node to Bonsai (RawSamples or "
        "FilteredSamples, see Stream label). Turn off if Bonsai only needs "
        "events, spikes or remote control.",
        /*defaultValue=*/true, /*deactivateDuringAcquisition=*/false);

    OEC_ADD_CATEGORICAL(
        "stream_label", "Stream label",
        "Tags the continuous signal for Bonsai. Raw -> RawSamples node, Filtered -> "
        "FilteredSamples node. BonLink does not filter: choose Filtered only if a "
        "filter (e.g. Bandpass Filter) sits upstream of this node. To get both, "
        "branch the chain into two BonLink nodes and address each from Bonsai "
        "with Endpoint = node:<node id>.",
        OEC_CATEGORIES(kStreamLabels),
        /*defaultIndex=*/0, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_BOOL(
        "stream_spikes", "Send spikes",
        "Send spike events arriving at this node to Bonsai's Spikes node. Needs a "
        "Spike Detector (or sorter) upstream - BonLink does not detect spikes.",
        /*defaultValue=*/true, /*deactivateDuringAcquisition=*/false);

    OEC_ADD_BOOL(
        "stream_ttl", "Send TTL events",
        "Send TTL edges arriving at this node (board digital inputs, upstream event "
        "generators) to Bonsai's TtlEvents node.",
        /*defaultValue=*/true, /*deactivateDuringAcquisition=*/false);

    OEC_ADD_BOOL(
        "direct_board_trigger", "Board trigger",
        "For Bonsai's PulseTtl only: also ask an Open Ephys acquisition board to "
        "fire the pulse on its own digital output, skipping the output plugin's "
        "delay. The TTL event is sent either way. Boards that do not support the "
        "command ignore it.",
        /*defaultValue=*/false, /*deactivateDuringAcquisition=*/false);

    OEC_ADD_CATEGORICAL(
        "slot_size", "Ring slot size",
        "Largest single message. Big blocks are split automatically, but one sample "
        "of every selected channel must fit (40 + channels x 2 bytes). The default "
        "suits up to ~30 000 channels.",
        OEC_CATEGORIES(kSlotSizes),
        /*defaultIndex=*/0, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_CATEGORICAL(
        "slot_count", "Ring slot count",
        "How many messages shared memory buffers while Bonsai is busy. 256 slots is "
        "about 270 ms at 32-sample blocks. More costs memory (size x count), never "
        "latency. Shared memory only.",
        OEC_CATEGORIES(kSlotCounts),
        /*defaultIndex=*/2, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_STRING(
        "zmq_bind", "ZMQ bind address",
        "Network interface for ZMQ. 127.0.0.1 = this computer only. Any other "
        "address (e.g. 0.0.0.0) is refused unless the OEC_ZMQ_CURVE_SECRET "
        "environment variable holds a CURVE key. ZMQ transport only.",
        "127.0.0.1", /*deactivateDuringAcquisition=*/true);

    OEC_ADD_INT(
        "zmq_data_port", "ZMQ data port",
        "TCP port Bonsai subscribes to for data. ZMQ transport only.",
        5557, 1024, 65535, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_INT(
        "zmq_cmd_port", "ZMQ command port",
        "TCP port that receives Bonsai's commands (recording, TTL). Must differ "
        "from the data port. ZMQ transport only.",
        5558, 1024, 65535, /*deactivateDuringAcquisition=*/true);

    OEC_ADD_STRING("channels", "Channels",
        "Which channels to send, zero-based, per incoming stream. Empty = all. "
        "Examples: 0-15   or   2,5,8-12 (order is kept).",
        "", true);
    OEC_ADD_INT("wakeup_batch", "Wakeup batch",
        "Wake Bonsai every N continuous messages. 1 = lowest delay (use for closed "
        "loop); larger values save CPU. Events always wake Bonsai immediately.",
        1, 1, 256, /*deactivateDuringAcquisition=*/true);
    rebuildZmqEndpoint();
}

void BonLinkProcessor::rebuildZmqEndpoint() {
    auto* bind = getParameter("zmq_bind");
    auto* dport = getParameter("zmq_data_port");
    auto* cport = getParameter("zmq_cmd_port");
    if (!bind || !dport || !cport) return;

    const String addr = bind->getValue().toString();
    const int data_port = (int)dport->getValue();
    const int cmd_port  = (int)cport->getValue();

    cfg_.zmq_endpoint = ("tcp://" + addr + ":" + String(data_port) +
                         "|tcp://" + addr + ":" + String(cmd_port)).toStdString();
}

void BonLinkProcessor::parameterValueChanged(Parameter* param) {
    if (param == nullptr) return;
    const String name = param->getName();

    if (name.equalsIgnoreCase("channels")) {
        cfg_.channel_selection = param->getValue().toString().toStdString();
        try {
            rebuildStreamTable();
            cfg_.configuration_error.clear();
            if (transport_) writeMetadata(*transport_, cfg_);
        } catch (const std::exception& error) {
            cfg_.configuration_error = error.what();
            CoreServices::sendStatusMessage(juce::String(error.what()));
        }
    } else if (name.equalsIgnoreCase("wakeup_batch")) {
        cfg_.wakeup_batch = (uint32_t)(int)param->getValue();
        if (auto* shared = dynamic_cast<ShmemTransport*>(transport_.get()))
            shared->configureWakeupBatch(cfg_.wakeup_batch);
    } else if (name.equalsIgnoreCase("transport")) {
        const int idx = (int)param->getValue();
        if (idx >= 0 && idx < kTransportModes.size())
            cfg_.transport_mode = kTransportModes[idx].toStdString();
    } else if (name.equalsIgnoreCase("stream_continuous")) {
        const bool enabled = (bool)param->getValue();
        continuous_enabled_.store(enabled, std::memory_order_relaxed);
        if (!active_.load()) cfg_.enable_continuous = enabled;
    } else if (name.equalsIgnoreCase("stream_label")) {
        cfg_.continuous_stream_id = ((int)param->getValue() == 1)
                                        ? OEC_STREAM_FILTERED_BLOCK
                                        : OEC_STREAM_RAW_BLOCK;
    } else if (name.equalsIgnoreCase("stream_spikes")) {
        const bool enabled = (bool)param->getValue();
        spikes_enabled_.store(enabled, std::memory_order_relaxed);
        if (!active_.load()) cfg_.enable_spikes = enabled;
    } else if (name.equalsIgnoreCase("stream_ttl")) {
        const bool enabled = (bool)param->getValue();
        ttl_enabled_.store(enabled, std::memory_order_relaxed);
        if (!active_.load()) cfg_.enable_ttl = enabled;
    } else if (name.equalsIgnoreCase("direct_board_trigger")) {
        if (ttl_adapter_) ttl_adapter_->setDirectTrigger((bool)param->getValue());
    } else if (name.equalsIgnoreCase("slot_size")) {
        const int i = (int)param->getValue();
        if (i >= 0 && i < (int)(sizeof(kSlotSizeValues) / sizeof(kSlotSizeValues[0])))
            cfg_.slot_size = kSlotSizeValues[i];
    } else if (name.equalsIgnoreCase("slot_count")) {
        const int i = (int)param->getValue();
        if (i >= 0 && i < (int)(sizeof(kSlotCountValues) / sizeof(kSlotCountValues[0])))
            cfg_.slot_count = kSlotCountValues[i];
    } else if (name.equalsIgnoreCase("zmq_bind") ||
               name.equalsIgnoreCase("zmq_data_port") ||
               name.equalsIgnoreCase("zmq_cmd_port")) {
        rebuildZmqEndpoint();
    }
    const bool changes_transport = name.equalsIgnoreCase("transport") ||
        name.equalsIgnoreCase("slot_size") || name.equalsIgnoreCase("slot_count") ||
        name.equalsIgnoreCase("zmq_bind") || name.equalsIgnoreCase("zmq_data_port") ||
        name.equalsIgnoreCase("zmq_cmd_port");
    if (changes_transport && transport_ && !active_.load()) {
        stopTimer();
        transport_->stop();
        transport_.reset();
        oec_sidecar_remove((int)getpid(), getNodeId());
        if (startAcquisition()) stopAcquisition();
    }
}

AudioProcessorEditor* BonLinkProcessor::createEditor() {

    /* GenericProcessor owns the editor through its `editor` unique_ptr, and
     * getEditor() returns editor.get(). Returning a raw editor without storing
     * it here left getEditor() == nullptr, so the GUI null-dereferenced as soon
     * as the node was added to the signal chain (and the editor leaked). */
    editor.reset(createBonLinkEditor(this));

    return editor.get();
}

void BonLinkProcessor::updateSettings() {

    cfg_.num_channels   = getNumInputs();

    try {
        rebuildStreamTable();
        cfg_.configuration_error.clear();
    } catch (const std::exception& error) {
        cfg_.configuration_error = error.what();
        CoreServices::sendStatusMessage(juce::String(error.what()));
        return;
    }
    cfg_.sample_rate_hz = cfg_.n_streams > 0 ? cfg_.streams[0].sample_rate_hz : 30000.0;


    /* Publish a TTL event channel on the first incoming stream so downstream
     * plugins (Acq Board Output, Arduino Output, Pulse Pal, ...) and Record Nodes
     * can see every edge the bridge issues. This is the only board-agnostic route
     * from a plugin to a physical digital output. */
    addTTLChannel("BonLink TTL");
    // addTTLChannel creates the channel but does not assign its source node.
    // Without this registration downstream copies acquire their own node id;
    // event lookup then resolves our TTL packet to the GUI's text channel.
    if (dataStreams.size() > 0) OEC_REGISTER_EVENT_SOURCE(eventChannels.getLast());


    selectBoardAdapter();

    if (!transport_ && startAcquisition()) stopAcquisition();
}

void BonLinkProcessor::rebuildStreamTable() {
    const Array<const DataStream*> streams = getDataStreams();
    if (streams.size() > OEC_MAX_STREAMS)
        throw std::invalid_argument("More than 16 DataStreams require another BonLink node");
    std::vector<uint16> ids;
    std::vector<std::vector<int>> channels;
    std::vector<std::vector<uint8_t>> pages;
    oec_stream_meta_t stream_meta[OEC_MAX_STREAMS]{};
    const uint32_t generation = metadata_generation_ + 1;
    // Validate syntax even before a source has been attached.
    selectChannels(cfg_.channel_selection, 0);
    for (const DataStream* ds : streams) {
        if (!ds) continue;
        const uint8_t source = (uint8_t)ids.size();
        const uint16 stream_id = ds->getStreamId();
        auto selected = selectChannels(cfg_.channel_selection, ds->getChannelCount());
        std::vector<int> globals;
        std::vector<oec_channel_meta_entry_t> entries;
        for (int local : selected) {
            const int global = getGlobalChannelIndex(stream_id, local);
            const auto* channel = getContinuousChannel(global);
            if (!channel) throw std::invalid_argument("Incoming channel lookup failed");
            oec_channel_meta_entry_t entry{};
            entry.original_index = (uint32_t)local;
            const double scale = channel->getBitVolts();
            entry.bit_volts = std::isfinite(scale) && scale > 0 ? scale : 1.0;
            copyUtf8(entry.name, channel->getName());
            copyUtf8(entry.units, channel->getUnits());
            entries.push_back(entry);
            globals.push_back(global);
        }
        stream_meta[source] = {source, (uint16_t)entries.size(), (double)ds->getSampleRate()};
        const size_t capacity = cfg_.slot_size - sizeof(oec_frame_header_t);
        const size_t per_page = (capacity - sizeof(oec_channel_meta_head_t)) / sizeof(oec_channel_meta_entry_t);
        if (!per_page) throw std::invalid_argument("Ring slots are too small for channel metadata");
        size_t first = 0;
        do {
            const size_t count = std::min(per_page, entries.size() - first);
            oec_channel_meta_head_t head{};
            head.generation = generation;
            head.source_id = source;
            head.stream_count = (uint8_t)streams.size();
            head.first_channel = (uint16_t)first;
            head.channel_count = (uint16_t)count;
            head.total_channels = (uint16_t)entries.size();
            head.oe_stream_id = stream_id;
            head.sample_rate_hz = ds->getSampleRate();
            std::vector<uint8_t> page(sizeof(head) + count * sizeof(oec_channel_meta_entry_t));
            std::memcpy(page.data(), &head, sizeof(head));
            if (count) std::memcpy(page.data() + sizeof(head), entries.data() + first,
                                   count * sizeof(oec_channel_meta_entry_t));
            pages.push_back(std::move(page));
            first += count;
        } while (first < entries.size());
        ids.push_back(stream_id);
        channels.push_back(std::move(globals));
    }
    for (auto& page : pages) page[5] = (uint8_t)ids.size();
    if (ids.empty()) {
        oec_channel_meta_head_t head{};
        head.generation = generation;
        std::vector<uint8_t> page(sizeof(head));
        std::memcpy(page.data(), &head, sizeof(head));
        pages.push_back(std::move(page));
    }
    stream_ids_ = std::move(ids);
    stream_channels_ = std::move(channels);
    cfg_.metadata_pages = std::move(pages);
    std::memcpy(cfg_.streams, stream_meta, sizeof(stream_meta));
    cfg_.n_streams = (int)stream_ids_.size();
    ++metadata_generation_;
}

void BonLinkProcessor::selectBoardAdapter() {

    /* TTL output is delivered via OE's event bus regardless of which board is
     * upstream, so there is nothing board-specific to select. We only record the
     * upstream source's name for the status line. */
    GenericProcessor* src = getSourceNode();
    const std::string board_name =
        src ? src->getName().toStdString() : std::string("(no source)");

    auto adapter = std::make_unique<EventBusTtlAdapter>(
        static_cast<ITtlEventEmitter*>(this), board_name);
    if (auto* p = getParameter("direct_board_trigger"))
        adapter->setDirectTrigger((bool)p->getValue());
    ttl_adapter_ = adapter.get();
    board_ = std::move(adapter);

}

bool BonLinkProcessor::selectTransport() {
    if (cfg_.transport_mode == "Zmq") {
        auto zmq = std::make_unique<ZmqTransport>();
        zmq->configure(cfg_.slot_size);   /* one slot == one PUB message */
        transport_ = std::move(zmq);
        return transport_->start(cfg_.zmq_endpoint);
    } else {   /* "Auto" and "SharedMem" both prefer shmem, fall back to ZMQ. */
        char name[64];
        /* A fresh 96-bit nonce also separates sessions after PID reuse while an
         * old consumer still holds the previous mapping. POSIX name length is
         * 29 bytes, below macOS's limit. Discovery maps the node to this name. */
#if defined(_WIN32)
        const char* prefix = "Local\\oec.";
#else
        const char* prefix = "/oec.";
#endif
        try {
            std::random_device entropy;
            const unsigned first = entropy(), second = entropy(), third = entropy();
            std::snprintf(name, sizeof(name), "%s%08x%08x%08x", prefix, first, second, third);
        } catch (const std::exception&) {
            CoreServices::sendStatusMessage("BonLink could not generate a unique transport session name");
            return false;
        }
        cfg_.shm_name = name;
        auto shmem = std::make_unique<ShmemTransport>();
        shmem->configure(cfg_.slot_size, cfg_.slot_count);   /* before start() */
        shmem->configureWakeupBatch(cfg_.wakeup_batch);
        transport_ = std::move(shmem);
        if (!transport_->start(cfg_.shm_name)) {
            auto zmq = std::make_unique<ZmqTransport>();
            zmq->configure(cfg_.slot_size);
            transport_ = std::move(zmq);
            return transport_->start(cfg_.zmq_endpoint);
        }
    }
    return true;
}

bool BonLinkProcessor::startAcquisition() {
    if (!cfg_.configuration_error.empty()) return false;
    stopTimer();
    if (!transport_ && !selectTransport()) { transport_.reset(); return false; }
    pulse_sched_ = PulseScheduler{};

    /* Minimum-support gate: refuse to start against a board SDK / firmware
     * older than this BonLink release supports, rather than risk silently
     * corrupting data. See the plugin README "Observation-only mode" for the
     * workaround during firmware-upgrade windows. */
    if (board_ && !board_->meetsMinimumSdk()) {
        AlertWindow::showMessageBoxAsync(OEC_WARNING_ICON,
            "BonLink",
            "Board SDK '" + String(board_->sdkVersionString()) +
            "' is older than the minimum supported by this BonLink release. " +
            "Upgrade the board firmware/SDK, or run in observation-only mode "
            "(remove this signal chain's TTL outputs and slow-cmd sinks).");

        /* Also emit one OEC_STREAM_ERROR frame so Bonsai sees the reason. The
         * previous hand-rolled version omitted the utf8_len_u16 field that spec
         * §3.1 requires, so consumers could not find the message boundary. */
        if (transport_) {
            writeErrorFrame(*transport_, OEC_ERR_UNSUPPORTED_BOARD_SDK,
                            board_->sdkVersionString());
        }
        return false;
    }

    if (board_) board_->onStartAcquisition(cfg_.block_size, cfg_.sample_rate_hz);

    /* Pre-size the spike waveform buffer so handleSpike() never allocates on the
     * audio thread. Generous: 4 channels x 64 samples covers tetrode defaults. */
    spike_scratch_.resize(16 * 4096);
    size_t largest = 0;
    for (const auto& channels : stream_channels_)
        largest = std::max(largest, channels.size() * size_t(32768));
    scratch_.resize(largest);

    /* Emit one HELLO frame on the data ring so consumers can negotiate
     * protocol/version before any RAW frame arrives. Spec v1.1 §8.
     * v1.0 consumers route the unknown stream id through their default
     * discard arm. */
    if (transport_) {
        uint32_t dcap = 0;
        if (uint8_t* dslot = transport_->acquireDataSlot(&dcap, /*dropOldest=*/false)) {
            const uint32_t plugin_ver =
                ((uint32_t)OEC_PLUGIN_VERSION_MAJOR << 16) |
                ((uint32_t)OEC_PLUGIN_VERSION_MINOR << 8)  |
                ((uint32_t)OEC_PLUGIN_VERSION_PATCH);
            const uint32_t lib_ver =
                ((uint32_t)OEC_LIB_VERSION_MAJOR << 16) |
                ((uint32_t)OEC_LIB_VERSION_MINOR << 8)  |
                ((uint32_t)OEC_LIB_VERSION_PATCH);
            size_t n = oec_hello_emit(dslot, dcap, plugin_ver, lib_ver);
            if (n > 0) transport_->publishData((uint32_t)n);
        }
    }

    drift_emitter_ = std::make_unique<DriftEmitter>(outbox_, sample_counter_);
    drift_emitter_->start(cfg_.sample_rate_hz);

    /* The edge itself is published by EventBusTtlAdapter::setTtl() via
     * setTTLState(), which is what puts it on OE's event bus and into the
     * recording. This hook is now pure observation (telemetry / tests). */
    cfg_.on_ttl_emit = nullptr;

    cfg_.slow_enqueue = [this](SlowCmdRequest req) {
        bool expected = false;
        if (!slow_pending_.compare_exchange_strong(expected, true)) return false;
        const auto alive = alive_;
        const bool posted = juce::MessageManager::callAsync([this, alive, req = std::move(req)] {
            if (!alive->load()) return;
            const uint16_t status = [this, &req]() -> uint16_t {
            switch (req.cmd_id) {
                case OEC_CMD_GET_STATE:
                    return OEC_ACK_COMPLETED;
                case OEC_CMD_START_RECORD:
                    /* Empty fields mean "leave the GUI's setting alone". Passing an
                       empty string through would clobber the configured directory. */
                    if (!req.arg1.empty()) {
                        /* applyToAll=true ignores the nodeId and targets every
                           Record Node in the chain. */
                        CoreServices::RecordNode::setRecordingDirectory(
                            juce::String(req.arg1), /*nodeId=*/0, /*applyToAll=*/true);
                    }
                    if (!req.arg2.empty()) {
                        /* OE has no per-file prefix; naming is
                           <prepend><base><append> on the recording directory. The
                           closest honest mapping for our "prefix" is the prepend
                           text. Identical API on plugin API v8 and v10. */
                        CoreServices::setRecordingDirectoryPrependText(
                            juce::String(req.arg2));
                    }
                    /* Changing the folder or prefix alone does not move the Record
                       Nodes: they keep writing recordingN into the previous folder.
                       Ask for a new folder so the requested name is actually used. */
                    if (!req.arg1.empty() || !req.arg2.empty())
                        CoreServices::createNewRecordingDirectory();
                    CoreServices::setRecordingStatus(true);
                    return CoreServices::getRecordingStatus() ? OEC_ACK_COMPLETED : OEC_ACK_INTERNAL;
                case OEC_CMD_STOP_RECORD:
                    CoreServices::setRecordingStatus(false);
                    return !CoreServices::getRecordingStatus() ? OEC_ACK_COMPLETED : OEC_ACK_INTERNAL;
                case OEC_CMD_START_ACQ:
                    CoreServices::setAcquisitionStatus(true);
                    return CoreServices::getAcquisitionStatus() ? OEC_ACK_COMPLETED : OEC_ACK_INTERNAL;
                case OEC_CMD_STOP_ACQ:
                    CoreServices::setAcquisitionStatus(false);
                    return !CoreServices::getAcquisitionStatus() ? OEC_ACK_COMPLETED : OEC_ACK_INTERNAL;
                default:
                    return OEC_ACK_NOT_SUPPORTED;
            }
            }();
            captureState(req.cmd_id == OEC_CMD_GET_STATE ? req.cookie : 0);
            AckEntry entry{};
            entry.cookie = req.cookie;
            entry.status = status;
            outbox_.tryPush(entry);
            slow_pending_.store(false);
        });
        if (!posted) slow_pending_.store(false);
        return posted;
    };

    /* Write sidecar JSON */
    oec_sidecar_t s{};
    s.pid = (int)getpid();
    s.node_id = getNodeId();
    s.started_unix_ns = (uint64_t)std::chrono::duration_cast<std::chrono::nanoseconds>(
        std::chrono::system_clock::now().time_since_epoch()).count();
    if (dynamic_cast<ShmemTransport*>(transport_.get()))
        std::strncpy(s.shm_region, cfg_.shm_name.c_str(), sizeof(s.shm_region) - 1);
    std::strncpy(s.zmq_fallback_endpoint, cfg_.zmq_endpoint.c_str(), sizeof(s.zmq_fallback_endpoint) - 1);
    std::strncpy(s.spec_version, "1.0", sizeof(s.spec_version) - 1);
    oec_sidecar_write(&s);
    continuous_enabled_.store(cfg_.enable_continuous);
    spikes_enabled_.store(cfg_.enable_spikes);
    ttl_enabled_.store(cfg_.enable_ttl);
    cfg_.acquisition_active = true;
    ++cfg_.acquisition_epoch;
    writeMetadata(*transport_, cfg_);
    active_.store(true, std::memory_order_release);
    startTimer(100);
    return true;
}

bool BonLinkProcessor::stopAcquisition() {
    active_.store(false, std::memory_order_release);
    while (callbacks_.load(std::memory_order_acquire) != 0)
        std::this_thread::yield();
    cfg_.enable_continuous = continuous_enabled_.load(std::memory_order_relaxed);
    cfg_.enable_spikes = spikes_enabled_.load(std::memory_order_relaxed);
    cfg_.enable_ttl = ttl_enabled_.load(std::memory_order_relaxed);
    cfg_.acquisition_active = false;
    if (drift_emitter_) drift_emitter_->stop();
    if (board_) board_->onStopAcquisition();
    pulse_sched_ = PulseScheduler{};
    if (alive_->load()) startTimer(100);
    return true;
}

void BonLinkProcessor::timerCallback() {
    if (auto* shared = dynamic_cast<ShmemTransport*>(transport_.get()))
        shared->refreshHeartbeat();
    if (transport_ && board_) captureState();
    if (!active_.load() && transport_ && board_) {
        drainStateOutbox(*transport_, state_outbox_);
        if (++idle_metadata_ticks_ % 10 == 0) writeMetadata(*transport_, cfg_);
        oec::plugin::processControl(sample_counter_.load(), cfg_, *transport_, *board_,
                                   outbox_, nullptr);
    }
}

void BonLinkProcessor::handleTTLEvent(TTLEventPtr event) {
    if (!cfg_.enable_ttl || !transport_ || event == nullptr) return;
    writeTtlEventFrame(*transport_,
                       (uint8_t)event->getLine(),
                       (uint8_t)(event->getState() ? 1 : 0),
                       /*board_id=*/0,
                       (uint64_t)event->getSampleNumber());
}

void BonLinkProcessor::handleSpike(SpikePtr spike) {
    if (!cfg_.enable_spikes || !transport_ || spike == nullptr) return;

    const SpikeChannel* info = spike->getChannelInfo();
    if (!info) return;

    const int n_chan = (int)info->getNumChannels();
    const int n_samp = (int)info->getTotalSamples();
    const size_t total = (size_t)n_chan * (size_t)n_samp;
    if (total == 0) return;

    /* OE hands us microvolts; ship int16 ADC counts like the continuous stream,
     * scaling each channel by its own bitVolts. */
    if (spike_scratch_.size() < total) { transport_->noteDropped(); return; }
    const float* src = spike->getDataPointer();
    if (!src) return;

    for (int c = 0; c < n_chan; ++c) {
        const float bv = info->getChannelBitVolts(c);
        const float inv = (bv > 0.0f) ? (1.0f / bv) : 1.0f;
        for (int s = 0; s < n_samp; ++s) {
            float v = src[(size_t)c * n_samp + s] * inv;
            spike_scratch_[(size_t)c * n_samp + s] = quantizeAdcCount(v);
        }
    }

    writeSpikeFrame(*transport_,
                    (uint16_t)info->getGlobalIndex(),
                    spike->getSortedId(),
                    spike->getThreshold(0),
                    spike_scratch_.data(), (uint32_t)total,
                    (uint64_t)spike->getSampleNumber());
}

void BonLinkProcessor::process(AudioBuffer<float>& buffer) {
    struct CallbackGuard {
        std::atomic<unsigned>& count;
        explicit CallbackGuard(std::atomic<unsigned>& value) : count(value) {
            count.fetch_add(1, std::memory_order_acq_rel);
        }
        ~CallbackGuard() { count.fetch_sub(1, std::memory_order_release); }
    } guard(callbacks_);
    if (!active_.load(std::memory_order_acquire) || !transport_ || !board_) return;
    // Keep liveness independent of successful writes when the data ring is full.
    if (auto* shared = dynamic_cast<ShmemTransport*>(transport_.get()))
        shared->refreshHeartbeat();
    cfg_.enable_continuous = continuous_enabled_.load(std::memory_order_relaxed);
    cfg_.enable_spikes = spikes_enabled_.load(std::memory_order_relaxed);
    cfg_.enable_ttl = ttl_enabled_.load(std::memory_order_relaxed);
    /* Dispatches incoming TTL events and spikes to handleTTLEvent/handleSpike.
     * Done before we publish our own edges so a TTL we emit this block is not
     * immediately re-read and echoed back to Bonsai. */
    if (cfg_.enable_ttl || cfg_.enable_spikes)
        checkForEvents(/*respondToSpikes=*/cfg_.enable_spikes);

    /* The control plane is per-callback, not per-stream. Timestamp it with the
     * first stream's counter -- that is the stream TTL edges are aligned to. */
    const uint64_t block_start =
        stream_ids_.empty() ? 0 : (uint64_t)getFirstSampleNumberForBlock(stream_ids_[0]);
    cfg_.block_size = stream_ids_.empty() ? 0 : getNumSamplesInBlock(stream_ids_[0]);
    if (ttl_adapter_) ttl_adapter_->setBlockStartSample(block_start);

    drainStateOutbox(*transport_, state_outbox_);
    bool sync_emitted = false;
    oec::plugin::processControl(block_start, cfg_, *transport_, *board_,
                                outbox_, &pulse_sched_, &sync_emitted);
    if (sync_emitted)
        for (int source = 0; source < cfg_.n_streams; ++source)
            writeStreamClock(*transport_, (uint8_t)source,
                (uint64_t)getFirstSampleNumberForBlock(stream_ids_[source]),
                getNumSamplesInBlock(stream_ids_[source]), cfg_.streams[source].sample_rate_hz, cfg_.acquisition_epoch);

    if (!stream_ids_.empty())
        sample_counter_.store(block_start + getNumSamplesInBlock(stream_ids_[0]),
                              std::memory_order_relaxed);
    if (!cfg_.enable_continuous) return;

    /* One RAW_BLOCK per DataStream. Streams carry different channel counts and
     * advance at different rates -- Neuropixels AP at 30 kHz alongside LFP at
     * 2.5 kHz -- so flattening them into a single block with one sample count
     * mis-shapes every stream but the first. */
    for (int s = 0; s < cfg_.n_streams; ++s) {
        const uint16 oe_stream_id = stream_ids_[(size_t)s];
        const auto&  globals      = stream_channels_[(size_t)s];
        const int    chans        = (int)globals.size();
        const int    ns           = (int)getNumSamplesInBlock(oe_stream_id);
        if (chans == 0 || ns == 0) continue;

        const size_t need = (size_t)chans * (size_t)ns;
        if (scratch_.size() < need || ns > 65535) { transport_->noteDropped(); continue; }

        /* Convert float -> int16, channel-major, per stream.
         *
         * OE continuous buffers hold MICROVOLTS, not normalised [-1,1] audio.
         * Scaling by 32767 (as if this were audio) saturates every sample above
         * ~1 uV, which clips real ephys into a square wave. Divide by the channel's
         * bitVolts instead to recover the raw ADC counts the recorder stores.
         * Consumers multiply by bitVolts to get microvolts back. */
        for (int c = 0; c < chans; ++c) {
            const int global = globals[(size_t)c];
            const float* in = buffer.getReadPointer(global);
            int16_t* out = scratch_.data() + (size_t)c * ns;

            const ContinuousChannel* chan = getContinuousChannel(global);
            const float bit_volts = (chan && chan->getBitVolts() > 0.0f)
                                        ? chan->getBitVolts() : 1.0f;
            const float inv_bit_volts = 1.0f / bit_volts;

            for (int i = 0; i < ns; ++i) {
                float v = in[i] * inv_bit_volts;
                out[i] = quantizeAdcCount(v);
            }
        }

        /* Each stream owns its sample counter: a shared one would misdate every
         * stream running slower than the fastest. */
        const uint64_t s0 = (uint64_t)getFirstSampleNumberForBlock(oe_stream_id);

        writeContinuousBlock(*transport_, cfg_, scratch_.data(),
                             (uint16_t)chans, (uint16_t)ns, s0,
                             /*source_id=*/(uint8_t)s);
    }

}

void BonLinkProcessor::applyConfig(const ProcessorConfig& cfg) { cfg_ = cfg; }
uint64_t BonLinkProcessor::droppedFrames() const { return transport_ ? transport_->totalDropped() : 0; }
std::string BonLinkProcessor::activeTransport() const { return transport_ ? transport_->name() : "-"; }
std::string BonLinkProcessor::activeBoard() const { return board_ ? board_->name() : "-"; }
bool BonLinkProcessor::readerActive() { return transport_ && transport_->readerActive(); }
BonLinkProcessor::ReaderStatus BonLinkProcessor::pollReader() {
    const bool active = readerActive();
    const uint64_t total = droppedFrames();
    if (active && !reader_status_.active) loss_baseline_ = total;
    if (total < loss_baseline_) loss_baseline_ = total;   /* transport restarted */
    reader_status_.active = active;
    reader_status_.lost = active ? total - loss_baseline_ : reader_status_.lost;
    return reader_status_;
}
std::string BonLinkProcessor::activeEndpoint() const {
    if (!transport_) return "";
    return transport_->name() == "Zmq" ? cfg_.zmq_endpoint : "shm://" + cfg_.shm_name;
}
const juce::StringArray& BonLinkProcessor::slotSizeLabels()  { return kSlotSizes; }
const juce::StringArray& BonLinkProcessor::slotCountLabels() { return kSlotCounts; }

}  // namespace oec::plugin

namespace oec::plugin {
void BonLinkProcessor::captureState(uint32_t request_cookie) {
    oec_state_head_t head{};
    head.acquiring = CoreServices::getAcquisitionStatus() ? 1 : 0;
    head.recording = CoreServices::getRecordingStatus() ? 1 : 0;
    copyUtf8(head.board_name, juce::String(activeBoard()));
    copyUtf8(head.prepend, CoreServices::getRecordingDirectoryPrependText());
    copyUtf8(head.parent_directory, CoreServices::getRecordingParentDirectory().getFullPathName());
    const auto ids = CoreServices::getAvailableRecordNodeIds();
    if (ids.size() > 1024) return;
    head.total_nodes = (uint16_t)ids.size();
    std::vector<oec_recording_node_t> nodes;
    for (int id : ids) {
        oec_recording_node_t node{};
        node.node_id = id;
        node.recording_number = CoreServices::RecordNode::getRecordingNumber(id);
        copyUtf8(node.directory, CoreServices::RecordNode::getRecordingDirectory(id).getFullPathName());
        nodes.push_back(node);
    }
    std::vector<uint8_t> signature(sizeof(head) + nodes.size() * sizeof(oec_recording_node_t));
    std::memcpy(signature.data(), &head, sizeof(head));
    if (!nodes.empty()) std::memcpy(signature.data() + sizeof(head), nodes.data(),
                                    nodes.size() * sizeof(oec_recording_node_t));
    if (signature != state_signature_ || request_cookie || state_pages_.empty()) {
        state_signature_ = std::move(signature);
        state_pages_.clear();
        state_page_cursor_ = 0;
        head.request_cookie = request_cookie;
        head.generation = ++state_generation_;
        size_t first = 0;
        do {
            StateEntry page{};
            page.head = head;
            page.head.first_node = (uint16_t)first;
            page.head.node_count = (uint16_t)std::min<size_t>(OEC_STATE_NODES_PER_PAGE, nodes.size() - first);
            for (size_t i = 0; i < page.head.node_count; ++i) page.nodes[i] = nodes[first + i];
            state_pages_.push_back(page);
            first += page.head.node_count;
        } while (first < nodes.size());
    }
    if (!state_pages_.empty() && state_outbox_.tryPush(state_pages_[state_page_cursor_]))
        state_page_cursor_ = (state_page_cursor_ + 1) % state_pages_.size();
}
}
