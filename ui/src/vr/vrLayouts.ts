import type { VrDescriptor, VrProjection, VrStereoMode } from "./immersiveVideo";

/** How a VR video's picture can be laid out, as offered when editing and filtering. */
export const VR_PROJECTIONS: { value: VrProjection; label: string; defaultFov: number }[] = [
  { value: "equirectangular", label: "Equirectangular", defaultFov: 180 },
  { value: "fisheye", label: "Fisheye", defaultFov: 190 },
  { value: "mkx200", label: "MKX200", defaultFov: 200 },
  // A 3D film: a screen in front of the viewer rather than a sphere around them.
  { value: "flat", label: "Flat screen (3D film)", defaultFov: 0 },
];

export const VR_STEREO_MODES: { value: VrStereoMode; label: string }[] = [
  { value: "sideBySide", label: "Side by side" },
  { value: "topBottom", label: "Top / bottom" },
  { value: "mono", label: "Mono" },
];

const preset = (
  key: string,
  label: string,
  projection: VrProjection,
  fieldOfView: number,
  stereoMode: VrStereoMode,
): { key: string; label: string; layout: VrDescriptor } => ({
  key,
  label,
  layout: { projection, fieldOfView, stereoMode },
});

/** The layouts videos really come in, for setting many at once. */
export const VR_LAYOUT_PRESETS = [
  preset("180sbs", "180° side by side", "equirectangular", 180, "sideBySide"),
  preset("180tb", "180° top / bottom", "equirectangular", 180, "topBottom"),
  preset("180mono", "180° mono", "equirectangular", 180, "mono"),
  preset("360mono", "360° mono", "equirectangular", 360, "mono"),
  preset("360tb", "360° top / bottom", "equirectangular", 360, "topBottom"),
  preset("360sbs", "360° side by side", "equirectangular", 360, "sideBySide"),
  preset("fisheye180", "Fisheye 180° side by side", "fisheye", 180, "sideBySide"),
  preset("fisheye190", "Fisheye 190° side by side", "fisheye", 190, "sideBySide"),
  preset("fisheye200", "Fisheye 200° side by side", "fisheye", 200, "sideBySide"),
  preset("mkx200", "MKX200 side by side", "mkx200", 200, "sideBySide"),
  preset("flatsbs", "3D film, side by side", "flat", 0, "sideBySide"),
  preset("flattb", "3D film, top / bottom", "flat", 0, "topBottom"),
];
