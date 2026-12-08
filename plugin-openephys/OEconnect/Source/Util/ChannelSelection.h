#pragma once
#include <charconv>
#include <string>
#include <vector>
#include <stdexcept>
#include <cctype>

namespace oec::plugin {
/* Zero-based indices within each DataStream. Preserve requested order and
 * remove duplicates. A valid index outside a particular stream is omitted. */
inline std::vector<int> selectChannels(const std::string& expression, int count) {
    if (count < 0 || count > 65535) throw std::invalid_argument("Stream channel count exceeds the protocol range");
    std::vector<int> result;
    std::vector<bool> selected((size_t)count, false);
    size_t position = 0;
    auto whitespace = [&] {
        while (position < expression.size() &&
               std::isspace((unsigned char)expression[position])) ++position;
    };
    auto number = [&]() {
        whitespace();
        int value = 0;
        const char* begin = expression.data() + position;
        const auto parsed = std::from_chars(begin, expression.data() + expression.size(), value);
        if (parsed.ec != std::errc{} || parsed.ptr == begin || value < 0 || value > 65534)
            throw std::invalid_argument("Channels must contain indices or ranges from 0 to 65534");
        position = (size_t)(parsed.ptr - expression.data());
        return value;
    };
    whitespace();
    if (position < expression.size() && expression[position] == '*') {
        ++position;
        whitespace();
        if (position != expression.size()) throw std::invalid_argument("Wildcard must be the entire channel selection");
        for (int i = 0; i < count; ++i) result.push_back(i);
        return result;
    }
    if (position == expression.size()) {
        for (int i = 0; i < count; ++i) result.push_back(i);
        return result;
    }
    while (position < expression.size()) {
        const int first = number();
        whitespace();
        int last = first;
        if (position < expression.size() && expression[position] == '-') {
            ++position;
            last = number();
        }
        if (last < first) throw std::invalid_argument("Channel ranges must be ascending");
        for (int i = first; i <= last && i < count; ++i) {
            if (!selected[(size_t)i]) {
                selected[(size_t)i] = true;
                result.push_back(i);
            }
        }
        whitespace();
        if (position == expression.size()) break;
        if (expression[position++] != ',') throw std::invalid_argument("Separate channel ranges with commas");
        whitespace();
        if (position == expression.size()) throw std::invalid_argument("Channel list cannot end with a comma");
    }
    return result;
}
}
