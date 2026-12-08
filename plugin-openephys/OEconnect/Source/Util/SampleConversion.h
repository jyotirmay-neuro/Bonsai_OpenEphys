#pragma once
#include <cmath>
#include <cstdint>

namespace oec::plugin {
/* Recover integer ADC counts after the GUI's floating-point calibration.
 * Truncation loses a count when an integer round trip lands just below its
 * original value. Round to nearest, while preserving the wire's int16 bounds. */
inline int16_t quantizeAdcCount(float count) noexcept {
    if (!std::isfinite(count)) return 0;
    if (count >= 32767.0f) return 32767;
    if (count <= -32768.0f) return -32768;
    return static_cast<int16_t>(count + (count < 0.0f ? -0.5f : 0.5f));
}
}
