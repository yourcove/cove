import { describe, expect, it } from "vitest";
import { subtitleOptions } from "../utils/subtitleOptions";

const track = (values: object) => ({ codec: "subrip", isDefault: false, isForced: false, ...values });

describe("subtitleOptions", () => {
  it("lists files first and then text tracks, and keeps the position each track has in the file", () => {
    const options = subtitleOptions(
      4,
      undefined,
      [
        { id: 1, languageCode: "00", captionType: "vtt", filename: "movie.vtt" },
        { id: 2, languageCode: "sdh", captionType: "srt", filename: "movie.en.sdh.srt" },
      ],
      [
        track({ codec: "hdmv_pgs_subtitle", language: "eng" }),
        track({ language: "eng", isHearingImpaired: true }),
        track({ language: "eng", isForced: true }),
        track({ language: null }),
      ],
    );

    expect(options.map(({ label, language, src }) => [label, language, src])).toEqual([
      ["movie.vtt", null, "/api/stream/video/4/caption/1"],
      ["movie.en.sdh.srt", null, "/api/stream/video/4/caption/2?format=vtt"],
      ["English · for the hearing impaired", "en", "/api/stream/video/4/subtitles/1"],
      ["English · forced", "en", "/api/stream/video/4/subtitles/2"],
      ["Track 5", null, "/api/stream/video/4/subtitles/3"],
    ]);
  });
});
