import { videos } from "../api/client";
import type { VideoFileSubtitleTrack } from "../api/types";
import { canonicalLanguage, distinctTrackLabels, languageName } from "./trackLabels";
import { describeTrackPurpose } from "./videoStreamDetails";

/** A subtitle file beside the video. */
export interface CaptionFile {
  id: number;
  languageCode: string;
  captionType: string;
  filename: string;
}

/** One entry of the player's subtitle menu. */
export interface SubtitleOption {
  key: string;
  label: string;
  /** Canonical language code, or null when unknown. */
  language: string | null;
  /** A forced track holds only what the audio leaves untranslated, such as signs. */
  forced: boolean;
  /** The server has to read the track from the video first, which can take long. */
  embedded: boolean;
  src: string;
}

// Formats that hold text. The others, such as PGS and VobSub, hold pictures, which cannot become WebVTT.
const TEXT_CODECS = new Set(["mov_text", "subrip", "srt", "ass", "ssa", "webvtt", "text"]);

// The scanner takes the last part of the file name for the language, or "00" when it is too long to be one. These
// parts say that the subtitles are for people who are deaf or hard of hearing.
const NOT_A_CAPTION_LANGUAGE = new Set(["00", "sdh", "cc"]);

/** The subtitles the player can show: the files beside the video first, then the text tracks inside it. */
export function subtitleOptions(
  videoId: number,
  fileId: number | undefined,
  captions: readonly CaptionFile[] | null | undefined,
  tracks: readonly VideoFileSubtitleTrack[] | null | undefined,
): SubtitleOption[] {
  const options: SubtitleOption[] = (captions ?? []).map((caption) => {
    const code = NOT_A_CAPTION_LANGUAGE.has(caption.languageCode.toLowerCase()) ? null : caption.languageCode;
    return {
      key: `file-${caption.id}`,
      label: languageName(code) ?? caption.filename,
      language: canonicalLanguage(code),
      forced: false,
      embedded: false,
      src: videos.captionUrl(videoId, caption.id, caption.captionType.toLowerCase() === "srt" ? "vtt" : undefined),
    };
  });
  tracks?.forEach((track, index) => {
    if (!TEXT_CODECS.has(track.codec.toLowerCase())) return;
    options.push({
      key: `track-${index}`,
      label: [
        languageName(track.language),
        track.title?.trim(),
        ...describeTrackPurpose(track),
        track.isForced ? "forced" : null,
      ]
        .filter(Boolean)
        .join(" · "),
      language: canonicalLanguage(track.language),
      forced: track.isForced,
      embedded: true,
      src: videos.subtitleTrackUrl(videoId, index, fileId),
    });
  });
  const labels = distinctTrackLabels(options.map((option) => option.label));
  return options.map((option, index) => ({ ...option, label: labels[index] }));
}
