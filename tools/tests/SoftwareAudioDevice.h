#pragma once

// Test-host clock only. This file is never compiled into the distributed plugin.
#include <atomic>
#include <chrono>
#include <thread>

class OecSoftwareAudioDevice final : public juce::AudioIODevice
{
public:
    OecSoftwareAudioDevice() : AudioIODevice("OEconnect software clock", "OEconnect software clock") {}
    ~OecSoftwareAudioDevice() override { close(); }
    juce::StringArray getOutputChannelNames() override { return { "Left", "Right" }; }
    juce::StringArray getInputChannelNames() override { return {}; }
    juce::Array<double> getAvailableSampleRates() override { return { 44100.0, 48000.0 }; }
    juce::Array<int> getAvailableBufferSizes() override { return { 256, 512, 1024, 2048 }; }
    int getDefaultBufferSize() override { return 1024; }
    juce::String open(const juce::BigInteger&, const juce::BigInteger&, double rate, int size) override
    {
        close();
        sampleRate = rate > 0 ? rate : 44100.0;
        bufferSize = size > 0 ? size : 1024;
        opened = true;
        return {};
    }
    void close() override { stop(); opened = false; }
    bool isOpen() override { return opened; }
    bool isPlaying() override { return running.load(); }
    juce::String getLastError() override { return {}; }
    int getCurrentBufferSizeSamples() override { return bufferSize; }
    double getCurrentSampleRate() override { return sampleRate; }
    int getCurrentBitDepth() override { return 32; }
    juce::BigInteger getActiveOutputChannels() const override
    {
        juce::BigInteger channels;
        channels.setRange(0, 2, true);
        return channels;
    }
    juce::BigInteger getActiveInputChannels() const override { return {}; }
    int getOutputLatencyInSamples() override { return 0; }
    int getInputLatencyInSamples() override { return 0; }
    void start(juce::AudioIODeviceCallback* next) override
    {
        stop();
        if (!opened || next == nullptr) return;
        callback = next;
        callback->audioDeviceAboutToStart(this);
        running.store(true);
        worker = std::thread([this] {
            juce::AudioBuffer<float> output(2, bufferSize);
            auto deadline = std::chrono::steady_clock::now();
            const auto period = std::chrono::duration_cast<std::chrono::steady_clock::duration>(
                std::chrono::duration<double>(bufferSize / sampleRate));
            while (running.load()) {
                output.clear();
                const juce::AudioIODeviceCallbackContext context {};
                callback->audioDeviceIOCallbackWithContext(nullptr, 0,
                    output.getArrayOfWritePointers(), 2, bufferSize, context);
                deadline += period;
                std::this_thread::sleep_until(deadline);
            }
        });
    }
    void stop() override
    {
        running.store(false);
        if (worker.joinable()) worker.join();
        if (callback != nullptr) callback->audioDeviceStopped();
        callback = nullptr;
    }
private:
    bool opened = false;
    double sampleRate = 44100.0;
    int bufferSize = 1024;
    std::atomic<bool> running { false };
    std::thread worker;
    juce::AudioIODeviceCallback* callback = nullptr;
};

class OecSoftwareAudioDeviceType final : public juce::AudioIODeviceType
{
public:
    OecSoftwareAudioDeviceType() : AudioIODeviceType("OEconnect software clock") {}
    void scanForDevices() override {}
    juce::StringArray getDeviceNames(bool input) const override
    {
        return input ? juce::StringArray {} : juce::StringArray { "OEconnect software clock" };
    }
    int getDefaultDeviceIndex(bool input) const override { return input ? -1 : 0; }
    int getIndexOfDevice(juce::AudioIODevice*, bool input) const override { return input ? -1 : 0; }
    bool hasSeparateInputsAndOutputs() const override { return false; }
    juce::AudioIODevice* createDevice(const juce::String& output, const juce::String&) override
    {
        return output == "OEconnect software clock" ? new OecSoftwareAudioDevice() : nullptr;
    }
};
