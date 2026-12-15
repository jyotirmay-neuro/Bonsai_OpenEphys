#include <gtest/gtest.h>
#include <chrono>
#include <cstdlib>
#include <cstring>
#include <thread>
#include <zmq.hpp>

#include "Transport/ZmqTransport.h"
#include "Transport/Frame.h"

extern "C" {
#include "oeconnect/version.h"
}

using oec::plugin::ZmqTransport;
using oec::plugin::FrameWriter;
using namespace std::chrono_literals;

namespace {
std::string ports() {
    return "tcp://127.0.0.1:55571|tcp://127.0.0.1:55572";
}
}  // namespace

TEST(ZmqTransport, StartBindsBothSockets) {
    ZmqTransport t;
    ASSERT_TRUE(t.start(ports()));
    std::this_thread::sleep_for(50ms);
    t.stop();
}

TEST(ZmqTransport, PublishedFrameReachesSubscriber) {
    ZmqTransport t;
    ASSERT_TRUE(t.start(ports()));

    zmq::context_t ctx(1);
    zmq::socket_t sub(ctx, zmq::socket_type::sub);
    sub.set(zmq::sockopt::subscribe, "");
    sub.set(zmq::sockopt::rcvtimeo, 2000);
    sub.connect("tcp://127.0.0.1:55571");
    std::this_thread::sleep_for(100ms);  /* sub slow-joiner */

    uint32_t cap = 0;
    uint8_t* slot = t.acquireDataSlot(&cap, false);
    ASSERT_NE(slot, nullptr);
    const uint8_t payload[] = {0xAA, 0xBB};
    size_t written = FrameWriter::write(slot, cap, OEC_STREAM_TTL_EVENT,
                                        1, 2, 0, payload, sizeof(payload));
    ASSERT_GT(written, 0u);
    t.publishData((uint32_t)written);

    zmq::message_t topic, body;
    auto res_topic = sub.recv(topic, zmq::recv_flags::none);
    auto res_body  = sub.recv(body,  zmq::recv_flags::none);
    ASSERT_TRUE(res_topic && res_body);
    ASSERT_EQ(topic.size(), 2u);
    uint16_t topic_id = 0;
    std::memcpy(&topic_id, topic.data(), 2);
    EXPECT_EQ(topic_id, OEC_STREAM_TTL_EVENT);
    EXPECT_GE(body.size(), sizeof(oec_frame_header_t) + sizeof(payload));

    t.stop();
}

TEST(ZmqTransport, ReqDeliversCmdToTransport) {
    ZmqTransport t;
    ASSERT_TRUE(t.start(ports()));

    zmq::context_t ctx(1);
    zmq::socket_t req(ctx, zmq::socket_type::req);
    req.set(zmq::sockopt::rcvtimeo, 2000);
    req.connect("tcp://127.0.0.1:55572");

    /* Build CMD frame: SET_TTL */
    uint8_t buf[64];
    #pragma pack(push, 1)
    struct { uint16_t cmd_id; uint32_t cookie; uint8_t line; uint8_t edge; } body{
        OEC_CMD_SET_TTL, 0xCAFEBABEu, 2, 1
    };
    #pragma pack(pop)
    size_t bytes = FrameWriter::write(buf, sizeof(buf), OEC_STREAM_CMD,
                                      0, 0, 0, &body, sizeof(body));
    ASSERT_GT(bytes, 0u);
    req.send(zmq::buffer(buf, bytes), zmq::send_flags::none);

    /* Audio thread peek */
    for (int i = 0; i < 50; ++i) {
        std::this_thread::sleep_for(10ms);
        uint32_t sz = 0;
        const uint8_t* p = t.peekCmd(&sz);
        if (p) {
            const auto* h = reinterpret_cast<const oec_frame_header_t*>(p);
            EXPECT_EQ(h->stream_id, OEC_STREAM_CMD);
            t.consumeCmd();
            /* Plugin would now emit an ACK; for this test we synthesise one. */
            uint32_t acap = 0;
            uint8_t* aslot = t.acquireAckSlot(&acap);
            ASSERT_NE(aslot, nullptr);
            struct { uint32_t cookie; uint16_t status; } ack{ 0xCAFEBABEu, OEC_ACK_OK };
            size_t aw = FrameWriter::write(aslot, acap, OEC_STREAM_ACK,
                                           0, 0, 0, &ack, sizeof(ack));
            t.publishAck((uint32_t)aw);

            zmq::message_t reply;
            auto r = req.recv(reply, zmq::recv_flags::none);
            ASSERT_TRUE(r);
            EXPECT_GE(reply.size(), sizeof(oec_frame_header_t));
            // A late completion for the previous request must not become the next reply.
            aslot = t.acquireAckSlot(&acap);
            ASSERT_NE(aslot, nullptr);
            ack.status = OEC_ACK_COMPLETED;
            aw = FrameWriter::write(aslot, acap, OEC_STREAM_ACK,
                                    0, 0, 0, &ack, sizeof(ack));
            t.publishAck((uint32_t)aw);
            ++body.cookie;
            bytes = FrameWriter::write(buf, sizeof(buf), OEC_STREAM_CMD,
                                       0, 0, 0, &body, sizeof(body));
            req.send(zmq::buffer(buf, bytes));
            bool delivered = false;
            for (int next = 0; next < 100; ++next) {
                if (t.peekCmd(&sz)) { delivered = true; t.consumeCmd(); break; }
                std::this_thread::sleep_for(10ms);
            }
            ASSERT_TRUE(delivered);
            aslot = t.acquireAckSlot(&acap);
            ASSERT_NE(aslot, nullptr);
            ack.cookie = body.cookie;
            ack.status = OEC_ACK_OK;
            aw = FrameWriter::write(aslot, acap, OEC_STREAM_ACK,
                                    0, 0, 0, &ack, sizeof(ack));
            t.publishAck((uint32_t)aw);
            ASSERT_TRUE(req.recv(reply));
            uint32_t received_cookie = 0;
            ASSERT_GE(reply.size(), sizeof(oec_frame_header_t) + 4);
            std::memcpy(&received_cookie,
                        (const uint8_t*)reply.data() + sizeof(oec_frame_header_t), 4);
            EXPECT_EQ(received_cookie, body.cookie);
            t.stop();
            return;
        }
    }
    FAIL() << "CMD never reached transport";
}

namespace {
class CurveEnvironment {
public:
    CurveEnvironment(const char* name, const char* value) : name_(name) {
        const char* previous = std::getenv(name);
        if (previous) previous_ = previous;
        set(value);
    }
    ~CurveEnvironment() { set(previous_.c_str()); }
private:
    void set(const char* value) {
#if defined(_WIN32)
        _putenv_s(name_, value);
#else
        if (*value) setenv(name_, value, 1);
        else unsetenv(name_);
#endif
    }
    const char* name_;
    std::string previous_;
};
}

TEST(ZmqTransport, CurveAllowsOnlyAuthorizedClient) {
    ASSERT_TRUE(zmq_has("curve"));
    char server_public[41], server_secret[41], client_public[41], client_secret[41];
    char outsider_public[41], outsider_secret[41];
    ASSERT_EQ(zmq_curve_keypair(server_public, server_secret), 0);
    ASSERT_EQ(zmq_curve_keypair(client_public, client_secret), 0);
    ASSERT_EQ(zmq_curve_keypair(outsider_public, outsider_secret), 0);
    CurveEnvironment secret("OEC_ZMQ_CURVE_SECRET", server_secret);
    CurveEnvironment allowed("OEC_ZMQ_AUTHORIZED_CLIENT", client_public);
    ZmqTransport t;
    ASSERT_TRUE(t.start("tcp://0.0.0.0:55571|tcp://0.0.0.0:55572"));
    zmq::context_t context(1);
    const uint8_t command_body[8] = {1, 0, 23, 0, 0, 0, 0, 1};
    uint8_t frame[64];
    const auto length = FrameWriter::write(frame, sizeof(frame), OEC_STREAM_CMD,
                                           0, 0, 0, command_body, sizeof(command_body));
    auto connect = [&](zmq::socket_t& request, const char* public_key, const char* private_key) {
        request.set(zmq::sockopt::linger, 0);
        request.set(zmq::sockopt::curve_serverkey, std::string(server_public));
        request.set(zmq::sockopt::curve_publickey, std::string(public_key));
        request.set(zmq::sockopt::curve_secretkey, std::string(private_key));
        request.connect("tcp://127.0.0.1:55572");
        request.send(zmq::buffer(frame, length));
    };
    {
        zmq::socket_t request(context, zmq::socket_type::req);
        connect(request, outsider_public, outsider_secret);
        std::this_thread::sleep_for(300ms);
        uint32_t size = 0;
        EXPECT_EQ(t.peekCmd(&size), nullptr);
    }
    zmq::socket_t request(context, zmq::socket_type::req);
    connect(request, client_public, client_secret);
    bool received = false;
    for (int i = 0; i < 100; ++i) {
        uint32_t size = 0;
        if (t.peekCmd(&size)) { received = true; t.consumeCmd(); break; }
        std::this_thread::sleep_for(10ms);
    }
    EXPECT_TRUE(received);
    t.stop();
}
