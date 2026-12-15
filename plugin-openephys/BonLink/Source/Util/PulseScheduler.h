#pragma once
#include "Boards/IBoardAdapter.h"

#include <cstdint>
#include <functional>
#include <array>

namespace oec::plugin {

/**
 * Tracks TTL pulses that must be auto-cleared after a fixed width. The audio
 * thread cannot sleep, so PULSE_TTL asserts the line immediately and records a
 * pending clear keyed by the FPGA sample index at which the line must flip
 * back. `serviceDue()` is called at the top of every process() tick and clears
 * any pulse whose deadline the block has reached.
 *
 * Not thread-safe: only ever touched from the audio thread.
 */
class PulseScheduler {
public:
    /** Assert `line` now (edge `high`) and schedule the opposite edge after
     *  `width_us`. `now_sample` is the block's starting sample index;
     *  `sample_rate_hz` converts the width into a sample count. */
    void arm(IBoardAdapter& board, uint8_t line, bool high,
             uint32_t width_us, uint64_t now_sample, double sample_rate_hz,
             const std::function<void(uint8_t, uint8_t, uint64_t)>& on_edge)
    {
        /* Record both edges on the event bus even when hardware generates the pulse. */
        uint64_t s = board.setTtl(line, high, /*sample_in_block=*/0);
        if (on_edge) on_edge(line, high ? 1 : 0, s);

        if (high) board.triggerPulse(line, width_us);

        uint64_t width_samples =
            (sample_rate_hz > 0.0)
                ? (uint64_t)((double)width_us * sample_rate_hz / 1'000'000.0 + 0.5)
                : 0;
        if (width_samples == 0) width_samples = 1;  /* never zero-width */
        for (size_t i = 0; i < count_; ++i) {
            if (pending_[i].line == line) {
                pending_[i] = Pending{line, !high, now_sample + width_samples};
                return;
            }
        }
        pending_[count_++] = Pending{line, !high, now_sample + width_samples};
    }

    /** Clear any pulse whose deadline falls within this block. `block_start_sample`
     *  lets the falling edge be timestamped at its exact offset inside the block
     *  rather than rounded to a block boundary. */
    void serviceDue(uint64_t block_start_sample, int block_size, IBoardAdapter& board,
                    const std::function<void(uint8_t, uint8_t, uint64_t)>& on_edge)
    {
        const uint64_t block_end_sample = block_start_sample + (uint64_t)block_size;
        for (size_t i = 0; i < count_;) {
            if (pending_[i].clear_at_sample < block_end_sample) {
                int offset = 0;
                if (pending_[i].clear_at_sample > block_start_sample) {
                    offset = (int)(pending_[i].clear_at_sample - block_start_sample);
                    if (offset >= block_size) offset = block_size - 1;
                    if (offset < 0) offset = 0;
                }
                uint64_t s = board.setTtl(pending_[i].line, pending_[i].clear_high, offset);
                if (on_edge) on_edge(pending_[i].line,
                                     pending_[i].clear_high ? 1 : 0, s);
                pending_[i] = pending_[--count_];
            } else {
                ++i;
            }
        }
    }

    bool empty() const { return count_ == 0; }

private:
    struct Pending {
        uint8_t  line;
        bool     clear_high;         /* edge to drive at the deadline */
        uint64_t clear_at_sample;
    };
    std::array<Pending, 256> pending_{};
    size_t count_ = 0;
};

}  // namespace oec::plugin
