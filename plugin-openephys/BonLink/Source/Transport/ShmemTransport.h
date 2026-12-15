#pragma once
#include <atomic>
#include <chrono>
#include "ITransport.h"
#include <memory>
#include <string>

extern "C" {
#include "oeconnect/shm.h"
#include "oeconnect/ringbuf.h"
#include "oeconnect/wakeup.h"
}

namespace oec::plugin {

class ShmemTransport final : public ITransport {
public:
    ShmemTransport();
    ~ShmemTransport() override;

    /**
     * Ring geometry for a region this transport CREATES (spec §4.7). Must be called
     * before start(). `slot_count` must be a power of two; `slot_size` caps the
     * largest publishable frame at `slot_size - 40` payload bytes.
     *
     * Ignored when start() adopts an existing region: its header is authoritative.
     */
    void configure(uint32_t slot_size, uint32_t slot_count);
    void configureWakeupBatch(uint32_t count) { wakeup_batch_ = count ? count : 1; }

    bool start(const std::string& shm_name) override;
    void stop() override;
    void refreshHeartbeat();

    uint8_t* acquireDataSlot(uint32_t* out_cap, bool dropOldest) override;
    void publishData(uint32_t bytes_written) override;
    bool publishLargeFrame(const oec_frame_header_t& header,
                           const void* payload, size_t payload_len) override;

    uint8_t* acquireAckSlot(uint32_t* out_cap) override;
    void publishAck(uint32_t bytes_written) override;

    const uint8_t* peekCmd(uint32_t* out_size) override;
    void consumeCmd() override;

    void noteDropped() override { ++dropped_; lost_data_pending_ = true; }
    uint16_t consumePendingFlags() override {
        if (!lost_data_pending_) return 0;
        lost_data_pending_ = false;
        return OEC_FLAG_LOST_DATA;
    }
    uint64_t totalDropped() const override { return dropped_; }
    std::string name() const override { return "SharedMem"; }
    /** True if the consumer cursor moved in the last 3 s. Message thread only. */
    bool readerActive() override;

private:
    uint32_t wakeup_batch_ = 1;
    uint32_t pending_wakeups_ = 0;
    oec_wakeup_t* wakeup_ = nullptr;
    uint8_t* pending_data_ = nullptr;
    uint8_t* pending_ack_ = nullptr;
    uint32_t pending_data_cap_ = 0;
    uint32_t pending_ack_cap_ = 0;
    oec_shm_t*           shm_ = nullptr;
    void*                mapped_ = nullptr;
    size_t               mapped_size_ = 0;
    oec_region_header_t* region_header_ = nullptr;
    oec_ringbuf_t* data_ring_ = nullptr;
    oec_ringbuf_t* cmd_ring_  = nullptr;
    oec_ringbuf_t* ack_ring_  = nullptr;
    std::atomic<uint64_t> dropped_{0};
    bool           lost_data_pending_ = false;
    uint64_t       last_evictions_ = 0;   /* to detect ring-full evictions */
    std::string    name_;
    bool           owns_region_ = false;
    uint32_t       slot_size_  = OEC_DEFAULT_SLOT_SIZE;
    uint32_t       slot_count_ = OEC_DEFAULT_SLOT_COUNT;
    uint64_t       last_consumer_ = 0;
    std::chrono::steady_clock::time_point last_consumer_move_{};
};

}  // namespace oec::plugin
