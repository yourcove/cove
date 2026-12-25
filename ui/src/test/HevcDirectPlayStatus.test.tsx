import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import { HevcDirectPlayStatus } from "../components/HevcDirectPlayStatus";
import type { VideoFile } from "../api/types";

const file = (overrides: Partial<VideoFile>): VideoFile => ({
  id: 1,
  path: "/library/video.mp4",
  basename: "video.mp4",
  format: "mp4",
  width: 1920,
  height: 1080,
  duration: 60,
  videoCodec: "hevc",
  audioCodec: "aac",
  frameRate: 30,
  bitRate: 6_000_000,
  size: 1,
  fingerprints: [],
  probe: { probeVersion: 2, videoCodecTag: "hvc1", videoProfile: "Main", videoLevel: 120 },
  ...overrides,
});

describe("HevcDirectPlayStatus", () => {
  let canPlayType: ReturnType<typeof vi.spyOn>;

  beforeEach(() => {
    // A native-HLS browser, as every browser on iOS is.
    canPlayType = vi
      .spyOn(HTMLMediaElement.prototype, "canPlayType")
      .mockImplementation((type: string) => (type === "application/vnd.apple.mpegurl" ? "maybe" : ""));
    Object.defineProperty(navigator, "mediaCapabilities", {
      configurable: true,
      value: { decodingInfo: vi.fn().mockResolvedValue({ supported: true, smooth: true, powerEfficient: true }) },
    });
  });

  afterEach(() => {
    delete (navigator as unknown as Record<string, unknown>).mediaCapabilities;
    vi.restoreAllMocks();
  });

  it("shows the decoder's answer for an HEVC file", async () => {
    render(
      <dl>
        <HevcDirectPlayStatus file={file({})} />
      </dl>,
    );

    expect(
      await screen.findByText("Direct: the decoder reports supported, smooth, power efficient for hvc1.1.6.L120.B0"),
    ).toBeInTheDocument();
  });

  it("says the file is transcoded when its audio needs it, whatever the decoder answers", () => {
    render(
      <dl>
        <HevcDirectPlayStatus file={file({ audioCodec: "eac3" })} />
      </dl>,
    );

    expect(screen.getByText("Transcoded: browsers cannot play eac3 audio")).toBeInTheDocument();
  });

  it("shows nothing for other codecs or browsers without native HLS", () => {
    const { container, rerender } = render(
      <dl>
        <HevcDirectPlayStatus file={file({ videoCodec: "h264" })} />
      </dl>,
    );
    expect(container.querySelector("dt")).toBeNull();

    canPlayType.mockReturnValue("");
    rerender(
      <dl>
        <HevcDirectPlayStatus file={file({ id: 2 })} />
      </dl>,
    );
    expect(container.querySelector("dt")).toBeNull();
  });
});
