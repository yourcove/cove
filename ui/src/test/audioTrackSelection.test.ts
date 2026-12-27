import { describe, expect, it } from "vitest";
import type { VideoFileAudioTrack } from "../api/types";
import { audioTrackLabels, initialAudioTrack, withAudioTrack } from "../utils/audioTrackSelection";

const track = (values: Partial<VideoFileAudioTrack> = {}): VideoFileAudioTrack => ({
  codec: "aac",
  isDefault: false,
  ...values,
});

describe("audio track selection", () => {
  it("names tracks by language, title and purpose", () => {
    expect(
      audioTrackLabels([
        track({ language: "fre" }),
        track({ language: "eng", title: "Director", isCommentary: true }),
        track({ language: "und" }),
      ]),
    ).toEqual(["French", "English · Director · commentary", "Track 3"]);
  });

  it("numbers tracks that would read the same and keeps a language it cannot name", () => {
    expect(
      audioTrackLabels([track({ language: "eng" }), track({ language: "eng" }), track({ language: "not a tag" })]),
    ).toEqual(["English (track 1)", "English (track 2)", "not a tag"]);
  });

  it("starts on the default track only where playback honors it", () => {
    const tracks = [track(), track({ isDefault: true })];
    expect(initialAudioTrack(tracks, true)).toBe(1);
    expect(initialAudioTrack(tracks, false)).toBe(0);
    expect(initialAudioTrack([track(), track()], true)).toBe(0);
  });

  it("adds the track to a URL with or without a query", () => {
    expect(withAudioTrack("/stream", undefined)).toBe("/stream");
    expect(withAudioTrack("/stream", 0)).toBe("/stream?audioTrack=0");
    expect(withAudioTrack("/stream?fileId=2", 1)).toBe("/stream?fileId=2&audioTrack=1");
  });
});
