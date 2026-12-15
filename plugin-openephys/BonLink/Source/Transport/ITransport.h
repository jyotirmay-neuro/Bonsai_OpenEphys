#pragma once
#include <cstdint>
#include <string>

extern "C" {
#include "oeconnect/frame.h"
}

namespace oec::plugin {

/**
 * Transport contract — the BonLink plugin uses this to publish data frames
 * and consume command frames. One implementation per transport mode.
 *
 * All methods except start()/stop() may be called from the audio thread;
 * implementations must be wait-free on those.
 */
class ITransport {
public:
    virtual ~ITransport() = default;

    virtual bool start(const std::string& endpoint) = 0;
    virtual void stop() = 0;

    /**
     * Acquire a slot for the next outgoing data frame.
     * Returns a writable pointer of size `out_cap`, or nullptr if the
     * ring/buffer is full and `dropOldest=false`. When `dropOldest=true`
     * the oldest unconsumed slot is discarded to make room.
     */
    virtual uint8_t* acquireDataSlot(uint32_t* out_cap, bool dropOldest) = 0;

    /** Publish the slot most recently returned by acquireDataSlot. */
    virtual void publishData(uint32_t bytes_written) = 0;

    /**
     * Publish a frame too large for one slot, spanning consecutive slots with
     * BIT_CONTINUATION set on the header (spec §4.3). Kept off the normal path so
     * frames that do fit stay zero-copy: the caller writes straight into the slot.
     *
     * `header` is copied verbatim except for the CONTINUATION flag, which this
     * function sets. Returns false when the frame exceeds
     * OEC_MAX_CONTINUATION_SLOTS or the transport cannot span slots at all — the
     * caller then reports ERROR(FRAME_TOO_LARGE).
     */
    virtual bool publishLargeFrame(const oec_frame_header_t& header,
                                   const void* payload, size_t payload_len) = 0;

    /** Same pair for the ACK ring. */
    virtual uint8_t* acquireAckSlot(uint32_t* out_cap) = 0;
    virtual void publishAck(uint32_t bytes_written) = 0;

    /**
     * Try to read one pending command frame. Returns nullptr if none.
     * The returned pointer is valid until the next call to peekCmd().
     */
    virtual const uint8_t* peekCmd(uint32_t* out_size) = 0;
    virtual void consumeCmd() = 0;

    /** Record data the consumer will never see: a frame too large to publish, or a
     *  slot evicted because the ring was full. Bumps totalDropped() and arms the
     *  LOST_DATA flag for the next frame. Wait-free. */
    virtual void noteDropped() = 0;

    /**
     * Header flags to OR into the frame about to be written, consuming any armed
     * state. Returns OEC_FLAG_LOST_DATA exactly once after a drop, so the consumer
     * learns of the gap on the next frame it receives (spec §4.3).
     */
    virtual uint16_t consumePendingFlags() = 0;

    /** Diagnostics. */
    virtual uint64_t totalDropped() const = 0;
    virtual std::string name() const = 0;

    /** True while a consumer is evidently reading. Message thread only. Transports
     *  that cannot tell (ZMQ PUB has no subscriber count) report true. */
    virtual bool readerActive() { return true; }
};

}  // namespace oec::plugin
