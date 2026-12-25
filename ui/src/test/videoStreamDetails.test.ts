import { describe, expect, it } from "vitest";
import {
  describeAudioTrack,
  describeColor,
  describeSubtitleTrack,
  describeVideoCodec,
  formatCodecLevel,
  isInterlaced,
} from "../utils/videoStreamDetails";

describe("formatCodecLevel", () => {
  it.each([
    ["h264", 41, "4.1"],
    ["h264", 31, "3.1"],
    ["hevc", 153, "5.1"],
    ["hevc", 120, "4.0"],
    ["hevc", 183, "6.1"],
    ["av1", 0, "2.0"],
    ["av1", 8, "4.0"],
    ["av1", 13, "5.1"],
    ["hevc", 0, null],
    ["av1", 31, null],
    ["mpeg4", 8, null],
    ["h264", null, null],
  ])("formats %s level %s as %s", (codec, level, expected) => {
    expect(formatCodecLevel(codec, level)).toBe(expected);
  });
});

describe("stream descriptions", () => {
  it("describes the video codec with its tag, profile, level and depth", () => {
    expect(
      describeVideoCodec("hevc", {
        probeVersion: 2,
        videoCodecTag: "hev1",
        videoProfile: "Main 10",
        videoLevel: 153,
        bitDepth: 10,
      }),
    ).toBe("hevc (hev1) · Main 10 · Level 5.1 · 10-bit");
    expect(describeVideoCodec("h264", null)).toBe("h264");
  });

  it("names HDR transfers and the colour primaries", () => {
    expect(describeColor({ probeVersion: 2, colorTransfer: "smpte2084", colorPrimaries: "bt2020" })).toBe(
      "HDR (PQ) · BT.2020",
    );
    expect(describeColor({ probeVersion: 2, colorTransfer: "bt709", colorPrimaries: "bt709" })).toBe("SDR · BT.709");
    expect(describeColor({ probeVersion: 2 })).toBeNull();
  });

  it("treats any field order but progressive as interlaced", () => {
    expect(isInterlaced({ probeVersion: 2, fieldOrder: "tt" })).toBe(true);
    expect(isInterlaced({ probeVersion: 2, fieldOrder: "progressive" })).toBe(false);
    expect(isInterlaced({ probeVersion: 2 })).toBe(false);
  });

  it("describes audio and subtitle tracks", () => {
    expect(
      describeAudioTrack({
        codec: "aac",
        profile: "LC",
        channels: 2,
        channelLayout: "stereo",
        sampleRate: 44100,
        bitRate: 128_476,
        language: "eng",
        title: null,
        isDefault: true,
      }),
    ).toBe("aac LC · stereo · 44.1 kHz · 128 kbps · eng · default");
    expect(describeAudioTrack({ codec: "ac3", channels: 6, title: "Commentary", isDefault: false })).toBe(
      "ac3 · 6 ch · Commentary",
    );
    expect(describeSubtitleTrack({ codec: "subrip", language: "fin", isDefault: false, isForced: true })).toBe(
      "subrip · fin · forced",
    );
  });

  it("describes what the file marks a track as", () => {
    expect(describeAudioTrack({ codec: "aac", isDefault: false, isDub: true, isVisualImpaired: true })).toBe(
      "aac · dub · audio description",
    );
    expect(
      describeSubtitleTrack({
        codec: "subrip",
        isDefault: true,
        isForced: false,
        isOriginal: true,
        isHearingImpaired: true,
      }),
    ).toBe("subrip · original language · for the hearing impaired · default");
    expect(describeAudioTrack({ codec: "aac", isDefault: false, isCommentary: true })).toBe("aac · commentary");
    expect(
      describeAudioTrack({ codec: "aac", title: "Director's Commentary", isDefault: false, isCommentary: true }),
    ).toBe("aac · Director's Commentary");
  });
});
