#include "ZmqTransport.h"

#include <atomic>
#include <array>
#include <chrono>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <mutex>
#include <thread>
#include <unordered_map>
#include <vector>
#include <zmq.hpp>

extern "C" {
#include "oeconnect/frame.h"
}

namespace oec::plugin {

namespace {

constexpr size_t kRingSlots   = 1024;
constexpr size_t kSlotBytes   = 65536;
constexpr int    kPubHwm      = 1024;
constexpr int    kHeartbeatMs = 500;

/* Exempt only explicit loopback addresses and kernel-local schemes from CURVE.
 * Match the entire TCP host, including the IPv6 brackets, before the port. */
bool is_loopback_endpoint(const std::string& ep) {
    if (ep.rfind("ipc://", 0) == 0 || ep.rfind("inproc://", 0) == 0) return true;
    if (ep.rfind("tcp://", 0) != 0) return false;
    const auto port = ep.rfind(':');
    if (port <= 6 || port + 1 == ep.size()) return false;
    const auto host = ep.substr(6, port - 6);
    return host == "127.0.0.1" || host == "[::1]";
}

/* Simple bounded SPSC vector ring used as the in-process audio->shipper buffer. */
struct LocalRing {
    std::vector<std::vector<uint8_t>> slots;
    std::vector<uint32_t>             sizes;
    std::atomic<size_t>               prod{0};
    std::atomic<size_t>               cons{0};
    uint8_t* pending = nullptr;
    uint32_t pending_capacity = 0;
    explicit LocalRing(size_t n_slots, size_t slot_bytes)
        : slots(n_slots), sizes(n_slots, 0)
    {
        for (auto& s : slots) s.resize(slot_bytes);
    }
    /** `*evicted` is set when the oldest unread slot had to be discarded. */
    uint8_t* acquire(uint32_t* cap, bool dropOldest, bool* evicted) {
        pending = nullptr;
        if (evicted) *evicted = false;
        size_t p = prod.load(std::memory_order_relaxed);
        size_t c = cons.load(std::memory_order_acquire);
        if (p - c >= slots.size()) {
            if (!dropOldest) return nullptr;
            if (evicted) *evicted = true;
            return nullptr;
        }
        size_t i = p % slots.size();
        if (cap) *cap = (uint32_t)slots[i].size();
        pending = slots[i].data();
        pending_capacity = static_cast<uint32_t>(slots[i].size());
        return pending;
    }
    void publish(uint32_t bytes) {
        if (!pending || bytes > pending_capacity) return;
        pending = nullptr;
        size_t p = prod.load(std::memory_order_relaxed);
        sizes[p % slots.size()] = bytes;
        prod.store(p + 1, std::memory_order_release);
    }
    bool peek(const uint8_t** out, uint32_t* out_sz) {
        size_t c = cons.load(std::memory_order_relaxed);
        size_t p = prod.load(std::memory_order_acquire);
        if (c == p) return false;
        size_t i = c % slots.size();
        *out = slots[i].data();
        *out_sz = sizes[i];
        return true;
    }
    void consume_one() {
        size_t c = cons.load(std::memory_order_relaxed);
        cons.store(c + 1, std::memory_order_release);
    }
};

}  // namespace

struct ZmqTransport::Impl {
    zmq::context_t ctx{1};
    zmq::socket_t  pub{ctx, zmq::socket_type::pub};
    zmq::socket_t  rep{ctx, zmq::socket_type::rep};

    zmq::socket_t zap{ctx, zmq::socket_type::rep};
    bool authenticate = false;
    std::array<uint8_t, 32> authorized_key{};

    /* Data ring slots are sized at start() from the configured frame size: the
     * shipper turns one slot into one PUB message, so a frame must fit a slot.
     * ZMQ has no continuation mechanism -- see publishLargeFrame(). */
    std::unique_ptr<LocalRing> data;
    LocalRing ack {64, kSlotBytes};

    /* One shipper producer, one audio consumer. No locks or allocations in peek. */
    LocalRing cmd{64, 4096};

    /* REP socket is stateful; track whether a req is outstanding awaiting reply. */
    bool req_pending = false;
    uint32_t pending_cookie = 0;
    std::chrono::steady_clock::time_point reply_deadline;
};

ZmqTransport::ZmqTransport() : impl_(std::make_unique<Impl>()) {}
ZmqTransport::~ZmqTransport() { stop(); }

bool ZmqTransport::start(const std::string& endpoint_pair) {
    stop();
    auto sep = endpoint_pair.find('|');
    if (sep == std::string::npos) return false;
    const std::string pub_ep = endpoint_pair.substr(0, sep);
    const std::string rep_ep = endpoint_pair.substr(sep + 1);

    /* Refuse an unauthenticated bind to any externally reachable address.
     * CURVE server key comes from OEC_ZMQ_CURVE_SECRET (Z85, 40 chars). */
    const bool loopback = is_loopback_endpoint(pub_ep) && is_loopback_endpoint(rep_ep);
    const char* curve_secret = std::getenv("OEC_ZMQ_CURVE_SECRET");
    if (!loopback && (!curve_secret || std::strlen(curve_secret) != 40)) {
        /* Non-loopback bind without a valid CURVE key: fail closed rather than
         * expose the neural data + control channel to the network. */
        return false;
    }

    const char* client_key = std::getenv("OEC_ZMQ_AUTHORIZED_CLIENT");
    if (!loopback && (!client_key || std::strlen(client_key) != 40 ||
                      !zmq_z85_decode(impl_->authorized_key.data(), client_key))) return false;
    try {
        if (!loopback && curve_secret) {
            impl_->authenticate = true;
            impl_->zap.bind("inproc://zeromq.zap.01");
            impl_->pub.set(zmq::sockopt::zap_domain, "oeconnect");
            impl_->rep.set(zmq::sockopt::zap_domain, "oeconnect");
            /* Both sockets act as CURVE servers; clients must present the
             * matching public key. */
            impl_->pub.set(zmq::sockopt::curve_server, true);
            impl_->pub.set(zmq::sockopt::curve_secretkey, std::string(curve_secret));
            impl_->rep.set(zmq::sockopt::curve_server, true);
            impl_->rep.set(zmq::sockopt::curve_secretkey, std::string(curve_secret));
        }
        impl_->pub.set(zmq::sockopt::linger, 0);
        impl_->rep.set(zmq::sockopt::linger, 0);
        impl_->zap.set(zmq::sockopt::linger, 0);
        impl_->pub.set(zmq::sockopt::sndhwm, kPubHwm);
        impl_->pub.bind(pub_ep);
        impl_->rep.set(zmq::sockopt::heartbeat_ivl, kHeartbeatMs);
        impl_->rep.set(zmq::sockopt::heartbeat_timeout, 2000);
        impl_->rep.bind(rep_ep);
    } catch (const zmq::error_t&) {
        stop();
        return false;
    }
    /* Size the internal ring so one slot holds one frame -> one PUB message. */
    impl_->data = std::make_unique<LocalRing>(kRingSlots, (size_t)slot_size_);

    running_.store(true, std::memory_order_release);
    shipper_ = std::thread(&ZmqTransport::shipperLoop, this);
    return true;
}

void ZmqTransport::stop() {
    running_.store(false, std::memory_order_release);
    if (shipper_.joinable()) shipper_.join();
    /* Release the ring so a subsequent start() re-sizes it from configure(). */
    impl_ = std::make_unique<Impl>();
}

void ZmqTransport::configure(uint32_t slot_size) {
    if (slot_size) slot_size_ = slot_size;
}

bool ZmqTransport::publishLargeFrame(const oec_frame_header_t&, const void*, size_t) {
    /* The shipper maps one ring slot to one PUB message, so a frame cannot span
     * slots the way the shared-memory ring allows. Raise the transport's slot size
     * (Ring slot size in the editor) instead; the caller reports FRAME_TOO_LARGE. */
    return false;
}

uint8_t* ZmqTransport::acquireDataSlot(uint32_t* out_cap, bool dropOldest) {
    if (!impl_->data) return nullptr;
    bool evicted = false;
    uint8_t* slot = impl_->data->acquire(out_cap, dropOldest, &evicted);
    /* Route through noteDropped() so the LOST_DATA flag is armed too, rather than
     * bumping the counter behind its back. */
    if (evicted) noteDropped();
    return slot;
}
void ZmqTransport::publishData(uint32_t bytes_written) {
    if (impl_->data && impl_->data->pending && bytes_written <= impl_->data->pending_capacity &&
        oec_frame_finalize(impl_->data->pending, bytes_written) == OEC_OK)
        impl_->data->publish(bytes_written);
}
uint8_t* ZmqTransport::acquireAckSlot(uint32_t* out_cap) {
    /* dropOldest=false: the ack ring returns nullptr when full rather than evicting. */
    return impl_->ack.acquire(out_cap, /*dropOldest=*/false, /*evicted=*/nullptr);
}
void ZmqTransport::publishAck(uint32_t bytes_written) {
    if (impl_->ack.pending && bytes_written <= impl_->ack.pending_capacity &&
        oec_frame_finalize(impl_->ack.pending, bytes_written) == OEC_OK)
        impl_->ack.publish(bytes_written);
}

const uint8_t* ZmqTransport::peekCmd(uint32_t* out_size) {
    const uint8_t* frame = nullptr;
    uint32_t size = 0;
    if (!impl_->cmd.peek(&frame, &size)) return nullptr;
    if (out_size) *out_size = size;
    return frame;
}
void ZmqTransport::consumeCmd() {
    const uint8_t* frame = nullptr;
    uint32_t size = 0;
    if (impl_->cmd.peek(&frame, &size)) impl_->cmd.consume_one();
}

void ZmqTransport::shipperLoop() {
    using namespace std::chrono_literals;
    zmq::pollitem_t items[] = {
        { impl_->rep.handle(), 0, ZMQ_POLLIN, 0 },
        { impl_->zap.handle(), 0, ZMQ_POLLIN, 0 }
    };

    try {
    while (running_.load(std::memory_order_acquire)) {
        /* Drain data ring -> PUB */
        const uint8_t* slot = nullptr;
        uint32_t sz = 0;
        while (impl_->data && impl_->data->peek(&slot, &sz)) {
            const auto* h = reinterpret_cast<const oec_frame_header_t*>(slot);
            uint16_t topic = h->stream_id;
            impl_->pub.send(zmq::buffer(&topic, sizeof(topic)), zmq::send_flags::sndmore);
            impl_->pub.send(zmq::buffer(slot, sz), zmq::send_flags::none);
            impl_->data->consume_one();
        }

        /* Drain ack ring -> REP reply (if a request is outstanding) */
        const uint8_t* aslot = nullptr;
        uint32_t asz = 0;
        while (impl_->ack.peek(&aslot, &asz)) {
            uint32_t cookie = 0;
            if (asz >= sizeof(oec_frame_header_t) + sizeof(cookie))
                std::memcpy(&cookie, aslot + sizeof(oec_frame_header_t), sizeof(cookie));
            const auto* ah = reinterpret_cast<const oec_frame_header_t*>(aslot);
            if (impl_->req_pending && ah->stream_id == OEC_STREAM_ACK && cookie == impl_->pending_cookie) {
                impl_->rep.send(zmq::buffer(aslot, asz), zmq::send_flags::none);
                impl_->req_pending = false;
            } else {
                const uint16_t topic = ah->stream_id;
                impl_->pub.send(zmq::buffer(&topic, sizeof(topic)), zmq::send_flags::sndmore);
                impl_->pub.send(zmq::buffer(aslot, asz), zmq::send_flags::none);
            }
            impl_->ack.consume_one();
        }

        if (impl_->req_pending && std::chrono::steady_clock::now() >= impl_->reply_deadline) {
            uint8_t timeout[sizeof(oec_frame_header_t) + 6]{};
            oec_frame_init(reinterpret_cast<oec_frame_header_t*>(timeout), OEC_STREAM_ACK, 6, 0, 0, 0);
            std::memcpy(timeout + sizeof(oec_frame_header_t), &impl_->pending_cookie, 4);
            const uint16_t status = OEC_ACK_TIMEOUT;
            std::memcpy(timeout + sizeof(oec_frame_header_t) + 4, &status, 2);
            oec_frame_finalize(timeout, sizeof(timeout));
            impl_->rep.send(zmq::buffer(timeout), zmq::send_flags::none);
            impl_->req_pending = false;
        }
        /* Poll REP for incoming CMD */
        zmq::poll(items, impl_->authenticate ? 2 : 1, std::chrono::milliseconds(5));
        if (impl_->authenticate && (items[1].revents & ZMQ_POLLIN)) {
            std::vector<zmq::message_t> parts;
            bool more = true;
            while (more) {
                zmq::message_t part;
                if (!impl_->zap.recv(part)) break;
                more = part.more();
                parts.push_back(std::move(part));
            }
            const bool allowed = parts.size() == 7 &&
                parts[0].to_string() == "1.0" &&
                parts[2].to_string() == "oeconnect" &&
                parts[5].to_string() == "CURVE" &&
                parts[6].size() == impl_->authorized_key.size() &&
                std::memcmp(parts[6].data(), impl_->authorized_key.data(), 32) == 0;
            const std::string sequence = parts.size() > 1 ? parts[1].to_string() : "";
            const std::array<std::string, 6> reply = {
                "1.0", sequence, allowed ? "200" : "400",
                allowed ? "OK" : "Denied", allowed ? "bonsai" : "", ""
            };
            for (size_t i = 0; i < reply.size(); ++i)
                impl_->zap.send(zmq::buffer(reply[i]),
                    i + 1 < reply.size() ? zmq::send_flags::sndmore : zmq::send_flags::none);
        }
        if (items[0].revents & ZMQ_POLLIN) {
            zmq::message_t msg;
            auto r = impl_->rep.recv(msg, zmq::recv_flags::dontwait);
            if (r) {
                bool multipart = msg.more();
                bool more = multipart;
                while (more) {
                    zmq::message_t extra;
                    if (!impl_->rep.recv(extra)) break;
                    more = extra.more();
                }
                const auto* h = static_cast<const oec_frame_header_t*>(msg.data());
                const bool valid = !multipart && msg.size() <= 4096 &&
                    oec_frame_validate_payload(msg.data(), msg.size()) == OEC_OK &&
                    h->stream_id == OEC_STREAM_CMD && h->payload_len >= 6 &&
                    sizeof(*h) + h->payload_len == msg.size();
                uint32_t cap = 0;
                uint8_t* dest = valid ? impl_->cmd.acquire(&cap, false, nullptr) : nullptr;
                if (!dest) {
                    // Every REP request needs a reply, even malformed input. A
                    // missing reply would permanently wedge the REP state machine.
                    uint8_t rejected[sizeof(oec_frame_header_t) + 6]{};
                    auto* rh = reinterpret_cast<oec_frame_header_t*>(rejected);
                    oec_frame_init(rh, OEC_STREAM_ACK, 6, 0, 0, 0);
                    if (msg.size() >= sizeof(*h) + 6)
                        std::memcpy(rejected + sizeof(*rh), static_cast<const uint8_t*>(msg.data()) + sizeof(*h) + 2, 4);
                    uint16_t status = valid ? OEC_ACK_BUSY : OEC_ACK_BAD_ARG;
                    std::memcpy(rejected + sizeof(*rh) + 4, &status, 2);
                    oec_frame_finalize(rejected, sizeof(rejected));
                    impl_->rep.send(zmq::buffer(rejected), zmq::send_flags::none);
                } else {
                    std::memcpy(&impl_->pending_cookie, static_cast<const uint8_t*>(msg.data()) + sizeof(*h) + 2, 4);
                    std::memcpy(dest, msg.data(), msg.size());
                    impl_->cmd.publish(static_cast<uint32_t>(msg.size()));
                    impl_->req_pending = true;
                    impl_->reply_deadline = std::chrono::steady_clock::now() + 2s;
                }
            }
        }
    }
    } catch (const zmq::error_t&) {
        // Never let a transport I/O exception terminate the host process.
        running_.store(false, std::memory_order_release);
    }
}

}  // namespace oec::plugin
