#pragma once
/*
 * JUCE GenericProcessor wrapper for OEconnect.
 *
 * This translation unit is compiled only when the OEconnect bundle is built
 * (OEC_PLUGIN_BUILD_BUNDLE=ON); the unit-test executable excludes it because
 * it has no JUCE/plugin-GUI toolchain wired in. The hot-path implementation
 * proper lives in OEconnectProcessor.h/.cpp and is pure C++.
 */

#include "OEconnectProcessor.h"
#include "Boards/EventBusTtlAdapter.h"
#include "Compat/OECompat.h"             /* plugin API v8 / v10 shim */
#include "Util/SlowCmdWorker.h"
#include "Util/PulseScheduler.h"
#include <ProcessorHeaders.h>            /* from external/plugin-GUI */

namespace oec::plugin {

class OEconnectEditor;   /* fwd */

class OEconnectJuceProcessor : public GenericProcessor,
                               public ITtlEventEmitter, private juce::Timer {
public:
    OEconnectJuceProcessor();
    ~OEconnectJuceProcessor() override;

    AudioProcessorEditor* createEditor() override;
    void updateSettings() override;
    void process(AudioBuffer<float>& buffer) override;
    bool startAcquisition() override;
    bool stopAcquisition() override;

    /** Declares the editor-visible parameters. Each carries a description (shown
     *  as the control's tooltip) and is saved/restored with the signal chain.
     *  Called from registerParameters() on API v10, from the constructor on v8. */
    void registerOecParameters();
    OEC_REGISTER_PARAMS_HOOK

    /** Pushes a changed parameter into cfg_. */
    void parameterValueChanged(Parameter* param) override;

    /* Dispatched by checkForEvents() from process(), on the audio thread. Republish
     * OE's event stream to Bonsai as TTL_EVENT / SPIKE frames. */
    void handleTTLEvent(TTLEventPtr event) override;
    void handleSpike(SpikePtr spike) override;

    /* --- ITtlEventEmitter. GenericProcessor::setTTLState and broadcastMessage
     *     are protected, so only this subclass can reach them. --- */
    void emitTtlEdge(int sample_in_block, int line, bool state) override {
        setTTLState(sample_in_block, line, state);
    }
    void sendBoardTrigger(int line, int width_ms) override {
        /* Documented Open Ephys acquisition-board remote-control grammar.
         * Delivered only while acquisition is active; ignored by boards that do
         * not implement handleBroadcastMessage(). */
        broadcastMessage("ACQBOARD TRIGGER " + String(line) + " " + String(width_ms));
    }

    /** Called by the editor when UI knobs change. */
    void applyConfig(const ProcessorConfig& cfg);

    /** Forwarded by Editor to inspect status. */
    uint64_t droppedFrames() const;
    std::string activeTransport() const;
    std::string activeBoard() const;

private:
    void timerCallback() override;
    void captureState(uint32_t request_cookie = 0);
    StateOutbox state_outbox_{16};
    std::vector<StateEntry> state_pages_;
    std::vector<uint8_t> state_signature_;
    size_t state_page_cursor_ = 0;
    uint32_t state_generation_ = 0;
    uint32_t metadata_generation_ = 0;
    uint32_t idle_metadata_ticks_ = 0;
    std::shared_ptr<std::atomic<bool>> alive_ = std::make_shared<std::atomic<bool>>(true);
    std::atomic<bool> active_{false};
    std::atomic<bool> continuous_enabled_{true};
    std::atomic<bool> spikes_enabled_{true};
    std::atomic<bool> ttl_enabled_{true};
    std::atomic<unsigned> callbacks_{0};
    std::atomic<bool> slow_pending_{false};
    void selectBoardAdapter();
    bool selectTransport();
    /** Snapshots the incoming DataStreams (channel indices, rates) for process(). */
    void rebuildStreamTable();
    /** Rebuilds cfg_.zmq_endpoint from the bind-address / port parameters. */
    void rebuildZmqEndpoint();

    ProcessorConfig cfg_;
    std::unique_ptr<ITransport>     transport_;
    std::unique_ptr<IBoardAdapter>  board_;
    /* Non-owning view of board_ (always the event-bus adapter in the shipped
     * plugin); lets us push per-block state without a downcast. */
    EventBusTtlAdapter*             ttl_adapter_ = nullptr;
    std::unique_ptr<DriftEmitter>   drift_emitter_;
    std::unique_ptr<SlowCmdWorker>  slow_worker_;
    AckOutbox                       outbox_{1024};
    std::atomic<uint64_t>           sample_counter_{0};
    std::vector<int16_t>            scratch_;
    std::vector<int16_t>            spike_scratch_;   /* waveform float -> int16 */
    PulseScheduler                  pulse_sched_;

    /* Per-DataStream layout, rebuilt in updateSettings() and read on the audio
     * thread. Parallel arrays indexed by source_id (= index into cfg_.streams). */
    std::vector<uint16>              stream_ids_;              /* OE stream ids */
    std::vector<std::vector<int>>    stream_channels_;         /* global channel indices */
};

}  // namespace oec::plugin
