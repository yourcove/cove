/**
 * Caption cues are timed against the original file, but a transcode restarted at an offset plays
 * media time 0 at that offset. Shifting each cue back by the offset keeps captions in sync. The
 * original times are remembered per cue so a later offset (or Direct playback, offset 0) is
 * applied to the file's times rather than compounding on an earlier shift.
 */
export type CueOriginalTimes = WeakMap<TextTrackCue, { start: number; end: number }>;

export function shiftTextTrackCues(track: TextTrack, offsetSec: number, originals: CueOriginalTimes): void {
  // A disabled track has not loaded its cues yet; its `load` event shifts them once it does.
  if (!track.cues) return;
  // The cue list is live and kept sorted by start time, so changing a cue's times can reorder it
  // mid-loop and skip a cue. Walk a snapshot instead.
  for (const cue of Array.from(track.cues)) {
    let original = originals.get(cue);
    if (!original) {
      original = { start: cue.startTime, end: cue.endTime };
      originals.set(cue, original);
    }
    const start = original.start - offsetSec;
    const end = original.end - offsetSec;
    if (cue.startTime !== start) cue.startTime = start;
    if (cue.endTime !== end) cue.endTime = end;
  }
}
