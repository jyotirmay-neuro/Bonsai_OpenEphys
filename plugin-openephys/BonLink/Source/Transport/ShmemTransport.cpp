#include "ShmemTransport.h"
#include <cstring>

#if defined(_WIN32)
#  define WIN32_LEAN_AND_MEAN
#  include <windows.h>
#else
#  include <time.h>
#endif

namespace oec::plugin {

namespace {
uint64_t realtime_ns() {
#if defined(_WIN32)
    FILETIME ft; GetSystemTimePreciseAsFileTime(&ft);
    uint64_t t = ((uint64_t)ft.dwHighDateTime << 32) | ft.dwLowDateTime; /* 100ns since 1601 */
    constexpr uint64_t unix_epoch_100ns = 116444736000000000ull;
    return (t - unix_epoch_100ns) * 100ull;
#else
    struct timespec ts; clock_gettime(CLOCK_REALTIME, &ts);
    return (uint64_t)ts.tv_sec * 1000000000ull + (uint64_t)ts.tv_nsec;
#endif
}
}  // namespace

namespace {
/* Command and ack rings stay at spec §4.7's defaults: they carry sparse
 * start/stop/TTL traffic, so there is nothing to tune. */
constexpr uint32_t kCmdSlotSize  = OEC_DEFAULT_CMD_SLOT_SIZE;
constexpr uint32_t kCmdSlotCount = OEC_DEFAULT_CMD_SLOT_COUNT;
constexpr uint32_t kAckSlotSize  = OEC_DEFAULT_ACK_SLOT_SIZE;
constexpr uint32_t kAckSlotCount = OEC_DEFAULT_ACK_SLOT_COUNT;
}

void ShmemTransport::configure(uint32_t slot_size, uint32_t slot_count) {
    if (slot_size) slot_size_ = slot_size;
    if (slot_count) slot_count_ = slot_count;
}

ShmemTransport::ShmemTransport() = default;
ShmemTransport::~ShmemTransport() { stop(); }

bool ShmemTransport::start(const std::string& shm_name) {
    stop();
    name_ = shm_name;
    /* Zero here means the requested geometry is invalid (e.g. slot_count not a
     * power of two), so refuse rather than create an unusable region. */
    const size_t region_size = oec_region_size(
        slot_size_, slot_count_, kCmdSlotSize, kCmdSlotCount,
        kAckSlotSize, kAckSlotCount);
    if (region_size == 0) return false;

    /* First try to open an existing region. Map the WHOLE thing (size 0): an
     * adopted region's own header dictates its geometry, which may differ from
     * what we would have created. oec_region_open then validates it fits. */
    if (oec_shm_open(shm_name.c_str(), 0, &shm_,
                     &mapped_, &mapped_size_) == OEC_OK) {
        // Adopting an existing region: never trust its header blindly. Validate
        // magic, version and that the advertised layout fits what we mapped
        // before attaching — guards against a stale or hostile squatter on the
        // predictable region name.
        oec_region_header_t* hdr = nullptr;
        if (oec_region_open(mapped_, mapped_size_, &hdr) != OEC_OK) { stop(); return false; }
        region_header_ = hdr;
    } else {
        // Create fresh.
        if (oec_shm_create(shm_name.c_str(), region_size, /*truncate=*/1,
                           &shm_, &mapped_, &mapped_size_) != OEC_OK) {
            return false;
        }
        owns_region_ = true;
        if (oec_region_init(mapped_, mapped_size_,
                            slot_size_, slot_count_,
                            kCmdSlotSize, kCmdSlotCount,
                            kAckSlotSize, kAckSlotCount) != OEC_OK) {
            stop();
            return false;
        }
        region_header_ = reinterpret_cast<oec_region_header_t*>(mapped_);
    }
    if (oec_ringbuf_attach(mapped_, OEC_RING_DATA, &data_ring_) != OEC_OK) { stop(); return false; }
    if (oec_ringbuf_attach(mapped_, OEC_RING_CMD,  &cmd_ring_)  != OEC_OK) { stop(); return false; }
    if (oec_ringbuf_attach(mapped_, OEC_RING_ACK,  &ack_ring_)  != OEC_OK) { stop(); return false; }
    if (region_header_->slot_size < sizeof(oec_frame_header_t) ||
        region_header_->cmd_slot_size < sizeof(oec_frame_header_t) ||
        region_header_->ack_slot_size < sizeof(oec_frame_header_t) ||
        oec_wakeup_open(shm_name.c_str(), 1, &wakeup_) != OEC_OK) { stop(); return false; }
    refreshHeartbeat();
    return true;
}

void ShmemTransport::stop() {
    pending_data_ = pending_ack_ = nullptr;
    pending_data_cap_ = pending_ack_cap_ = 0;
    if (wakeup_) { oec_wakeup_signal(wakeup_); oec_wakeup_close(wakeup_); wakeup_ = nullptr; }
    if (owns_region_) oec_wakeup_unlink(name_.c_str());
    if (data_ring_) { oec_ringbuf_detach(data_ring_); data_ring_ = nullptr; }
    if (cmd_ring_)  { oec_ringbuf_detach(cmd_ring_);  cmd_ring_  = nullptr; }
    if (ack_ring_)  { oec_ringbuf_detach(ack_ring_);  ack_ring_  = nullptr; }
    if (shm_) { oec_shm_close(shm_); shm_ = nullptr; mapped_ = nullptr; mapped_size_ = 0; }
    if (owns_region_) oec_shm_unlink(name_.c_str());
    owns_region_ = false;
    region_header_ = nullptr;
    last_evictions_ = 0;
    pending_wakeups_ = 0;
}

uint8_t* ShmemTransport::acquireDataSlot(uint32_t* out_cap, bool dropOldest) {
    if (!data_ring_) return nullptr;
    void* slot = oec_ringbuf_acquire(data_ring_, dropOldest ? 1 : 0, out_cap);

    /* A full ring rejects the incoming frame and preserves consumer ownership.
     * The legacy evictions counter reports these rejected writes. */
    const uint64_t evictions = oec_ringbuf_evictions(data_ring_);
    for (uint64_t i = last_evictions_; i < evictions; ++i) noteDropped();
    last_evictions_ = evictions;

    pending_data_ = static_cast<uint8_t*>(slot);
    pending_data_cap_ = slot ? region_header_->slot_size : 0;
    return pending_data_;
}
void ShmemTransport::publishData(uint32_t bytes) {
    if (!pending_data_ || bytes > pending_data_cap_ ||
        oec_frame_finalize(pending_data_, bytes) != OEC_OK) { pending_data_ = nullptr; return; }
    const auto stream = reinterpret_cast<const oec_frame_header_t*>(pending_data_)->stream_id;
    const bool continuous = stream == OEC_STREAM_RAW_BLOCK || stream == OEC_STREAM_FILTERED_BLOCK;
    pending_data_ = nullptr;
    oec_ringbuf_publish(data_ring_);
    if (!continuous || ++pending_wakeups_ >= wakeup_batch_) {
        pending_wakeups_ = 0;
        if (wakeup_) oec_wakeup_signal(wakeup_);
    }
    /* Refresh the producer liveness stamp so consumers can tell this session
     * is alive (spec §4.6 discovery freshness). Off the SPSC hot indices. */
    refreshHeartbeat();
}
void ShmemTransport::refreshHeartbeat() {
    oec_region_set_heartbeat(region_header_, realtime_ns());
}

bool ShmemTransport::publishLargeFrame(const oec_frame_header_t& header,
                                       const void* payload, size_t payload_len)
{
    if (!data_ring_ || !region_header_ || !payload || payload_len != header.payload_len ||
        oec_frame_validate(&header) != OEC_OK ||
        payload_len > SIZE_MAX - sizeof(oec_frame_header_t)) return false;

    const uint32_t slot = region_header_->slot_size;
    const size_t total = sizeof(oec_frame_header_t) + payload_len;
    const uint64_t slots = (total + slot - 1) / slot;

    /* Spec §4.3 caps a span at 4 slots. Also refuse a span the ring cannot even
     * hold: the producer would evict its own earlier slots mid-frame. */
    if (slots > OEC_MAX_CONTINUATION_SLOTS || slots > region_header_->slot_count ||
        slots > region_header_->slot_count - oec_ringbuf_available(data_ring_))
        return false;

    /* Slot 0: header (with CONTINUATION) + as much payload as fits.
     * Slots 1..n-1: raw payload. Published in order, so the consumer -- which sees
     * how many slots are pending -- never starts reassembling a partial frame. */
    oec_frame_header_t h = header;
    h.flags = (uint16_t)(h.flags | OEC_FLAG_CONTINUATION);
    h.crc16 = oec_crc16(payload, payload_len);

    const uint8_t* src = static_cast<const uint8_t*>(payload);
    size_t remaining = payload_len;

    for (uint64_t i = 0; i < slots; ++i) {
        uint32_t cap = 0;
        uint8_t* dst = acquireDataSlot(&cap, /*dropOldest=*/true);
        if (!dst) return false;

        size_t off = 0;
        if (i == 0) {
            std::memcpy(dst, &h, sizeof(h));
            off = sizeof(h);
        }
        const size_t chunk = (remaining < (size_t)cap - off) ? remaining : (size_t)cap - off;
        if (chunk) std::memcpy(dst + off, src, chunk);
        src += chunk;
        remaining -= chunk;

        // The preflight above reserves enough free capacity under the SPSC
        // producer contract. Tail slots are raw bytes, never frame-finalized.
        pending_data_ = nullptr;
        oec_ringbuf_publish(data_ring_);
    }
    refreshHeartbeat();
    if (wakeup_) oec_wakeup_signal(wakeup_);
    return true;
}

uint8_t* ShmemTransport::acquireAckSlot(uint32_t* out_cap) {
    if (!ack_ring_) return nullptr;
    pending_ack_ = static_cast<uint8_t*>(oec_ringbuf_acquire(ack_ring_, 0, out_cap));
    pending_ack_cap_ = pending_ack_ ? region_header_->ack_slot_size : 0;
    return pending_ack_;
}
void ShmemTransport::publishAck(uint32_t bytes) {
    if (!pending_ack_ || bytes > pending_ack_cap_ ||
        oec_frame_finalize(pending_ack_, bytes) != OEC_OK) { pending_ack_ = nullptr; return; }
    pending_ack_ = nullptr;
    oec_ringbuf_publish(ack_ring_);
    if (wakeup_) oec_wakeup_signal(wakeup_);
}

const uint8_t* ShmemTransport::peekCmd(uint32_t* out_size) {
    if (!cmd_ring_) return nullptr;
    uint32_t size = 0;
    const auto* frame = static_cast<const uint8_t*>(oec_ringbuf_peek(cmd_ring_, &size));
    if (!frame) return nullptr;
    const auto* header = reinterpret_cast<const oec_frame_header_t*>(frame);
    if (out_size) *out_size = header->payload_len <= size - sizeof(*header)
        ? (uint32_t)(sizeof(*header) + header->payload_len) : size;
    return frame;
}
void ShmemTransport::consumeCmd() { oec_ringbuf_consume(cmd_ring_); }

}  // namespace oec::plugin

namespace oec::plugin {
bool ShmemTransport::readerActive() {
    if (!data_ring_) return false;
    const uint64_t consumer = oec_ringbuf_consumer_index(data_ring_);
    const auto now = std::chrono::steady_clock::now();
    if (consumer != last_consumer_) {
        last_consumer_ = consumer;
        last_consumer_move_ = now;
        return true;
    }
    return consumer != 0 && now - last_consumer_move_ < std::chrono::seconds(3);
}
}  // namespace oec::plugin
