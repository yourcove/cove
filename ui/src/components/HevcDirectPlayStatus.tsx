import { useEffect, useMemo, useState } from "react";
import type { VideoFile } from "../api/types";
import { assessHevcDirectPlay, describeHevcDirectPlay, type HevcDirectPlayAssessment } from "../utils/hevcDirectPlay";
import { isBrowserCompatibleAudio } from "../utils/directPlayCapability";
import { supportsNativeHls } from "../utils/transcodeSource";

/**
 * A File Info row explaining whether the player starts this HEVC file directly on this browser, with the decoder's
 * own answer. Rendered only on WebKit browsers with native HLS, the only ones the player's HEVC check applies to.
 */
export function HevcDirectPlayStatus({ file }: { file: VideoFile }) {
  const applies = useMemo(() => {
    const codec = file.videoCodec?.trim().toLowerCase();
    return (codec === "hevc" || codec === "h265") && supportsNativeHls();
  }, [file.videoCodec]);
  const [assessment, setAssessment] = useState<{ fileId: number; result: HevcDirectPlayAssessment } | null>(null);

  const audioPlays = isBrowserCompatibleAudio(file.audioCodec);
  const { id: fileId, format, width, height, frameRate, bitRate } = file;
  const probeVersion = file.probe?.probeVersion;
  const codecTag = file.probe?.videoCodecTag;
  const profile = file.probe?.videoProfile;
  const level = file.probe?.videoLevel;
  const videoBitRate = file.probe?.videoBitRate;
  useEffect(() => {
    if (!applies || !audioPlays) return;
    let cancelled = false;
    void assessHevcDirectPlay({
      format,
      width,
      height,
      frameRate,
      bitRate,
      probe: {
        probeVersion: probeVersion ?? 0,
        videoCodecTag: codecTag,
        videoProfile: profile,
        videoLevel: level,
        videoBitRate,
      },
    }).then((result) => {
      if (!cancelled) setAssessment({ fileId, result });
    });
    return () => {
      cancelled = true;
    };
  }, [
    applies,
    audioPlays,
    bitRate,
    codecTag,
    fileId,
    format,
    frameRate,
    height,
    level,
    probeVersion,
    profile,
    videoBitRate,
    width,
  ]);

  if (!applies) return null;
  const result = assessment?.fileId === fileId ? assessment.result : null;
  const status = !audioPlays
    ? `Transcoded: browsers cannot play ${file.audioCodec} audio`
    : result
      ? describeHevcDirectPlay(result, format)
      : "Checking…";
  return (
    <>
      <dt className="text-muted">HEVC Direct Play</dt>
      <dd className="text-foreground">{status}</dd>
    </>
  );
}
