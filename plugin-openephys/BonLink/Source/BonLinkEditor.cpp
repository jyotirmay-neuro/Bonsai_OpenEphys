#include "BonLinkEditor.h"
#include "Compat/OECompat.h"

namespace oec::plugin {

namespace {

constexpr int kRowY[] = { 29, 54, 79, 104 };   /* four 18 px rows below the title bar */

/*
 * Pop-up with the settings most users never touch, plus the information needed
 * to point Bonsai at this node. Plain JUCE widgets bound to the processor's
 * Parameters (rather than the GUI's ParameterEditor classes, whose API differs
 * between plugin API v8 and v10), so values still save with the signal chain.
 */
class AdvancedPanel final : public Component, private Timer
{
public:
    explicit AdvancedPanel(BonLinkProcessor* p) : proc_(p)
    {
        title_.setText("BonLink - advanced settings", dontSendNotification);
        title_.setFont(OEC_FONT(15.0f));
        addAndMakeVisible(title_);

        addCombo("slot_size", BonLinkProcessor::slotSizeLabels());
        addCombo("slot_count", BonLinkProcessor::slotCountLabels());
        addText("wakeup_batch");
        addText("zmq_bind");
        addText("zmq_data_port");
        addText("zmq_cmd_port");

        hint_.setFont(OEC_FONT(12.0f));
        hint_.setJustificationType(Justification::topLeft);
        hint_.setText("Hover a setting for help. Greyed-out settings are locked "
                      "while acquisition runs.", dontSendNotification);
        addAndMakeVisible(hint_);

        info_.setMultiLine(true, false);
        info_.setReadOnly(true);
        info_.setCaretVisible(false);
        info_.setFont(OEC_FONT(12.5f));
        info_.setScrollbarsShown(false);
        addAndMakeVisible(info_);

        setSize(520, 34 + (int)rows_.size() * 24 + 24 + 92 + 20);
        refresh();
        startTimerHz(2);
    }

    void resized() override
    {
        auto area = getLocalBounds().reduced(10);
        title_.setBounds(area.removeFromTop(24));
        for (auto& row : rows_) {
            auto line = area.removeFromTop(24);
            row.label->setBounds(line.removeFromLeft(150));
            row.control->setBounds(line.removeFromLeft(140).reduced(0, 2));
        }
        hint_.setBounds(area.removeFromTop(24));
        info_.setBounds(area.removeFromTop(92));
    }

private:
    struct Row {
        Parameter* param = nullptr;
        std::unique_ptr<Label> label;
        std::unique_ptr<Component> control;
    };

    Row& addRow(const String& name, Component* control)
    {
        Row row;
        row.param = proc_->getParameter(name);
        row.label = std::make_unique<Label>();
        row.label->setFont(OEC_FONT(14.0f));
        row.control.reset(control);
        if (row.param) {
#if defined(OEC_OE_API_V10)
            row.label->setText(row.param->getDisplayName(), dontSendNotification);
#else
            row.label->setText(name, dontSendNotification);
#endif
            row.label->setTooltip(row.param->getDescription());
            if (auto* tip = dynamic_cast<SettableTooltipClient*>(control))
                tip->setTooltip(row.param->getDescription());
        }
        addAndMakeVisible(*row.label);
        addAndMakeVisible(*row.control);
        rows_.push_back(std::move(row));
        return rows_.back();
    }

    void addCombo(const String& name, const StringArray& labels)
    {
        auto* combo = new ComboBox(name);
        combo->addItemList(labels, 1);
        Row& row = addRow(name, combo);
        Parameter* param = row.param;
        if (param) combo->setSelectedItemIndex((int)param->getValue(), dontSendNotification);
        combo->onChange = [combo, param] {
            if (param && combo->getSelectedItemIndex() >= 0)
                param->setNextValue(combo->getSelectedItemIndex());
        };
    }

    void addText(const String& name)
    {
        auto* text = new TextEditor(name);
        Row& row = addRow(name, text);
        Parameter* param = row.param;
        if (param) text->setText(param->getValue().toString(), false);
        auto commit = [text, param] {
            if (!param) return;
            const String value = text->getText().trim();
            if (param->getType() == Parameter::INT_PARAM) {
                if (value.containsOnly("0123456789") && value.isNotEmpty())
                    param->setNextValue(value.getIntValue());
            } else {
                param->setNextValue(value);
            }
            /* Show what the parameter accepted (range-checked values may differ). */
            text->setText(param->getValue().toString(), false);
        };
        text->onReturnKey = commit;
        text->onFocusLost = commit;
    }

    void timerCallback() override { refresh(); }

    void refresh()
    {
        const bool acquiring = CoreServices::getAcquisitionStatus();
        for (auto& row : rows_) {
            const bool locked = acquiring && row.param && row.param->shouldDeactivateDuringAcquisition();
            row.control->setEnabled(row.param != nullptr && !locked);
            if (auto* combo = dynamic_cast<ComboBox*>(row.control.get()))
                if (row.param && !combo->isPopupActive())
                    combo->setSelectedItemIndex((int)row.param->getValue(), dontSendNotification);
        }

        const auto reader = proc_->lastReaderStatus();
        String s;
        s << "Bonsai Endpoint for this node:  node:" << String(proc_->getNodeId())
          << "\n  (leave Endpoint empty if this is the only BonLink node)\n"
          << "Transport: " << String(proc_->activeTransport())
          << "   Source: " << String(proc_->activeBoard())
          << "   Streams: " << String(proc_->forwardedStreams()) << "\n"
          << "Address: " << String(proc_->activeEndpoint()) << "\n"
          << "Bonsai: " << (reader.active ? "reading" : "not connected")
          << "   Messages Bonsai missed: " << String((int64)reader.lost);
        if (info_.getText() != s) info_.setText(s, false);
    }

    BonLinkProcessor* proc_;
    Label title_, hint_;
    TextEditor info_;
    std::vector<Row> rows_;
};

}  // namespace


BonLinkEditor::BonLinkEditor(GenericProcessor* p) : GenericEditor(p) {

    /* Parameter editors are built by the framework from the declarations in
     * BonLinkProcessor::registerOecParameters(); each shows the parameter's
     * description as a tooltip. The OEC_* spellings absorb the plugin API
     * v8 / v10 differences (see Compat/OECompat.h). */
#if defined(OEC_OE_API_V10)
    /* v10 editors are 18 px rows, name on the right. Column 1: what to send
     * and how; column 2: which data kinds are switched on. */
    desiredWidth = 400;
    OEC_ADD_COMBO_EDITOR("transport",    10, kRowY[0]);
    OEC_ADD_COMBO_EDITOR("stream_label", 10, kRowY[1]);
    OEC_ADD_TEXT_EDITOR ("channels",     10, kRowY[2]);

    const char* toggles[] = { "stream_continuous", "stream_spikes",
                              "stream_ttl", "direct_board_trigger" };
    for (int i = 0; i < 4; ++i) {
        OEC_ADD_TOGGLE_EDITOR(toggles[i], 196, kRowY[i]);
        /* The default 50/50 split leaves long names clipped and a needlessly
         * wide ON/OFF button: give the button 52 px and the name the rest. */
        if (auto* ed = getParameterEditor(toggles[i])) {
            ed->setBounds(196, kRowY[i], 196, 18);
            if (ed->getEditor() && ed->getLabel()) {
                ed->getEditor()->setBounds(0, 0, 52, 18);
                ed->getLabel()->setBounds(58, 0, 196 - 58, 18);
            }
        }
    }
    advancedButton_.setBounds(10, kRowY[3], 84, 18);
    status_.setBounds(98, kRowY[3], 94, 18);
#else
    /* v8 editors are 80 x 42 blocks, name on top: two rows. */
    desiredWidth = 370;
    OEC_ADD_COMBO_EDITOR("transport",    10, 24);
    OEC_ADD_COMBO_EDITOR("stream_label", 95, 24);
    OEC_ADD_TEXT_EDITOR ("channels",    180, 24);
    OEC_ADD_TOGGLE_EDITOR("stream_continuous",     10, 70);
    OEC_ADD_TOGGLE_EDITOR("stream_spikes",         95, 70);
    OEC_ADD_TOGGLE_EDITOR("stream_ttl",           180, 70);
    OEC_ADD_TOGGLE_EDITOR("direct_board_trigger", 265, 70);
    advancedButton_.setBounds(265, 30, 90, 20);
    status_.setBounds(265, 52, 100, 16);
#endif

    advancedButton_.setTooltip("Buffering, network (ZMQ) settings, and the "
                               "Endpoint Bonsai should use for this node.");
    advancedButton_.onClick = [this] { showAdvanced(); };
    addAndMakeVisible(advancedButton_);

    status_.setText("idle", dontSendNotification);
    status_.setJustificationType(Justification::centredLeft);
    status_.setFont(OEC_FONT(11.0f));
    addAndMakeVisible(status_);

    startTimerHz(2);
}

BonLinkEditor::~BonLinkEditor() { stopTimer(); }

String BonLinkEditor::shortStatus() {
    auto* p = proc();
    if (!p) return "-";
    const auto reader = p->pollReader();
    if (p->activeTransport() == "Zmq") return "zmq, " + String((int64)reader.lost) + " lost";
    if (!reader.active) return "no Bonsai";
    return "live, " + String((int64)reader.lost) + " lost";
}

String BonLinkEditor::longStatus() {
    auto* p = proc();
    if (!p) return {};
    const auto reader = p->lastReaderStatus();
    String s;
    s << "Bonsai Endpoint: node:" << String(p->getNodeId())
      << " (or empty for a single BonLink node)\n"
      << "Transport: " << String(p->activeTransport()) << "  " << String(p->activeEndpoint()) << "\n"
      << "Source: " << String(p->activeBoard()) << "\n"
      << (reader.active ? "Bonsai is reading. Messages it missed: " + String((int64)reader.lost)
                        : String("No Bonsai reader attached (start a Bonsai workflow)."));
    return s;
}

void BonLinkEditor::timerCallback() {
    status_.setText(shortStatus(), dontSendNotification);
    status_.setTooltip(longStatus());
}

void BonLinkEditor::resized() {
    GenericEditor::resized();
}

void BonLinkEditor::showAdvanced() {
    auto* p = proc();
    if (!p) return;
    CallOutBox::launchAsynchronously(std::make_unique<AdvancedPanel>(p),
                                     advancedButton_.getScreenBounds(), nullptr);
}

GenericEditor* createBonLinkEditor(BonLinkProcessor* p) {
    return new BonLinkEditor(p);
}

}  // namespace oec::plugin
