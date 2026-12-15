#pragma once
/*
 * JUCE editor UI for BonLink. Compiled only into the loadable plugin.
 *
 * Layout (GUI 1.x, plugin API v10; editors are 18 px rows inside the 130 px
 * tall processor box, so at most four rows fit):
 *
 *   Transport      [Auto      v]   [ ON ] Send continuous
 *   Stream label   [Raw       v]   [ ON ] Send spikes
 *   Channels       [all        ]   [ ON ] Send TTL events
 *   [Advanced...]  status          [ OFF] Board trigger
 *
 * The face shows what most users change. Buffering and network settings sit
 * behind "Advanced...", a pop-up that also shows the Bonsai endpoint for this
 * node and live diagnostics. Every control is bound to a registered Parameter,
 * so all of them are saved and restored with the signal chain.
 */

#include <EditorHeaders.h>
#include "BonLinkProcessor.h"

namespace oec::plugin {

class BonLinkEditor final : public GenericEditor,
                            public Timer
{
public:
    explicit BonLinkEditor(GenericProcessor* p);
    ~BonLinkEditor() override;
    void timerCallback() override;
    void resized() override;

private:
    BonLinkProcessor* proc() {
        return static_cast<BonLinkProcessor*>(getProcessor());
    }
    void showAdvanced();
    /* One-line status under the Advanced button; full detail in its tooltip. */
    String shortStatus();
    String longStatus();

    TextButton advancedButton_ { "Advanced..." };
    Label status_;
};

/* Returns GenericEditor* so the processor can take ownership via its
 * std::unique_ptr<GenericEditor> editor member (see GenericProcessor). */
GenericEditor* createBonLinkEditor(BonLinkProcessor* p);

}  // namespace oec::plugin
