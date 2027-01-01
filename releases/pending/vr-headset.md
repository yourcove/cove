## Watch and browse VR videos in the headset

- VR videos play more evenly in the headset: Cove now decodes them ahead (**Smooth**). Press **A** or **X** for a control panel with the timeline, rating, favorite, speed, subtitles and picture settings. **Focus** reduces double vision, and can be limited to close-ups.
- The video list in the headset has buttons for sort, VR layout, rating, favorites, watched and length. You can change its card size, distance and place.
- Filter the **Videos** list by VR projection, stereo type, field of view and whether the layout was set by hand. Bulk edit can set the layout of many videos.
- The new **Watch videos in VR** guide covers setup, controls and wrong layouts.
- For extension authors: `registerImmersiveAddon` from `@cove/runtime/webxr` adds buttons to the headset player's panel and can change how its picture is drawn. `registerVrListChoice` adds a choice to **Showing** in the headset's list.

Playback was tested with a Bigscreen Beyond 2 through SteamVR. Other headsets, and standalone ones in particular, are untested.
