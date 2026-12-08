#include <gtest/gtest.h>
#include <chrono>
#include <cstring>
#include <string>

#if defined(_WIN32)
#  define WIN32_LEAN_AND_MEAN
#  include <windows.h>
#else
#  include <unistd.h>
#endif

#include "Transport/ShmemTransport.h"
#include "Transport/Frame.h"

extern "C" {
#include "oeconnect/shm.h"
#include "oeconnect/version.h"
#include "oeconnect/ringbuf.h"
}

using oec::plugin::ShmemTransport;
using oec::plugin::FrameWriter;

namespace {
std::string unique_name() {
#if defined(_WIN32)
    return std::string("Local\\oeconnect.test.transport.") +
           std::to_string(::GetCurrentProcessId());
#else
    /* macOS caps shm_open names at 31 chars (PSHMNAMLEN); keep the POSIX name
     * short so "<name>.roundtrip" still fits. */
    return std::string("/oec.t.") + std::to_string(getpid());
#endif
}
}  // namespace

TEST(ShmemTransport, StartCreatesRegion) {
    ShmemTransport t;
    std::string name = unique_name() + ".start";
    ASSERT_TRUE(t.start(name));
    t.stop();
    oec_shm_unlink(name.c_str());
}

TEST(ShmemTransport, BatchedContinuousWakeupsDoNotDelayEvents) {
    ShmemTransport transport;
    const auto name = unique_name() + ".wake";
    transport.configureWakeupBatch(2);
    ASSERT_TRUE(transport.start(name));
    oec_wakeup_t* wakeup = nullptr;
    ASSERT_EQ(oec_wakeup_open(name.c_str(), 0, &wakeup), OEC_OK);
    auto publish = [&](uint16_t stream) {
        uint32_t capacity = 0;
        auto* slot = transport.acquireDataSlot(&capacity, false);
        EXPECT_NE(slot, nullptr);
        if (slot) transport.publishData((uint32_t)FrameWriter::write(slot, capacity, stream, 0, 0, 0, nullptr, 0));
    };
    publish(OEC_STREAM_RAW_BLOCK);
    EXPECT_EQ(oec_wakeup_wait(wakeup, 0), 0);
    publish(OEC_STREAM_RAW_BLOCK);
    EXPECT_EQ(oec_wakeup_wait(wakeup, 50), 1);
    publish(OEC_STREAM_TTL_EVENT);
    EXPECT_EQ(oec_wakeup_wait(wakeup, 50), 1);
    oec_wakeup_close(wakeup);
    transport.stop();
    oec_shm_unlink(name.c_str());
}

TEST(ShmemTransport, AcquirePublishDataRoundtrip) {
    ShmemTransport prod;
    std::string name = unique_name() + ".roundtrip";
    ASSERT_TRUE(prod.start(name));

    uint32_t cap = 0;
    uint8_t* slot = prod.acquireDataSlot(&cap, /*dropOldest=*/false);
    ASSERT_NE(slot, nullptr);
    EXPECT_GT(cap, 100u);

    const uint8_t payload[] = {1, 2, 3, 4};
    size_t written = FrameWriter::write(slot, cap, OEC_STREAM_TTL_EVENT,
                                        /*sample*/ 10, /*qpc*/ 20,
                                        /*flags*/ 0, payload, sizeof(payload));
    ASSERT_GT(written, 0u);
    prod.publishData((uint32_t)written);

    ShmemTransport cons;
    ASSERT_TRUE(cons.start(name));
    uint32_t size = 0;
    const uint8_t* peeked = cons.peekCmd(&size);
    EXPECT_EQ(peeked, nullptr) << "cmd ring should be empty";

    oec_shm_t* h = nullptr;
    void* mapped = nullptr;
    size_t msz = 0;
    ASSERT_EQ(oec_shm_open(name.c_str(), 0, &h, &mapped, &msz), OEC_OK);
    const auto heartbeat = static_cast<const oec_region_header_t*>(mapped)->producer_heartbeat_ns;
    const auto now = static_cast<uint64_t>(std::chrono::duration_cast<std::chrono::nanoseconds>(
        std::chrono::system_clock::now().time_since_epoch()).count());
    constexpr uint64_t tolerance_ns = 5'000'000'000ULL;
    EXPECT_GE(heartbeat, now - tolerance_ns);
    EXPECT_LE(heartbeat, now + tolerance_ns);
    oec_ringbuf_t* rb = nullptr;
    ASSERT_EQ(oec_ringbuf_attach(mapped, OEC_RING_DATA, &rb), OEC_OK);
    uint32_t sz = 0;
    const void* frame = oec_ringbuf_peek(rb, &sz);
    ASSERT_NE(frame, nullptr);
    const oec_frame_header_t* fh = (const oec_frame_header_t*)frame;
    EXPECT_EQ(fh->magic, OEC_FRAME_MAGIC);
    EXPECT_EQ(fh->stream_id, OEC_STREAM_TTL_EVENT);
    EXPECT_EQ(fh->sample_index, 10u);
    oec_ringbuf_detach(rb);
    oec_shm_close(h);

    cons.stop();
    prod.stop();
    oec_shm_unlink(name.c_str());
}
