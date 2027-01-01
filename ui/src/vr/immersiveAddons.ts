/**
 * What extensions can add to immersive playback: buttons on the control panel, and an effect on how the
 * picture is drawn. Cove knows nothing about what an add-on does. When one fails, the video plays on without
 * it and the panel says so.
 */
import type { VrDescriptor } from "./immersiveVideo";

/** The video an add-on is asked about. The ids are missing when whoever started playback did not give them. */
export interface ImmersiveVideoInfo {
  videoId?: number;
  /** The file being played, when it is not the video's primary one. */
  fileId?: number;
  vr: VrDescriptor;
}

export interface ImmersiveAddon {
  /** One or two words for the panel, should the add-on fail. */
  name: string;
  /** Called when a video starts in the headset. Returns what to add, or null when there is nothing to. */
  attach(video: ImmersiveVideoInfo): ImmersiveAttachment | null;
}

export interface ImmersiveAttachment {
  /** Read again on every redraw of the panel, so buttons can come, go and change. */
  buttons?: () => readonly ImmersiveButton[];
  /** One effect can be active at a time. */
  effect?: PictureEffect;
  /** Called once when the video stops, also after a failure. */
  dispose?: () => void;
}

export interface ImmersiveButton {
  /** Unique within the add-on. */
  id: string;
  label: string;
  /** Lit, for something that is switched on. */
  on?: boolean;
  /** Of the panel's 1280; 180 by default. Longer labels are cut off. */
  width?: number;
  press: () => void;
}

/**
 * Changes where each spot of the picture comes from, for each eye.
 *
 * `shader` is GLSL ES 3.00 that defines `vec2 effectPlace(vec2 at, float eye)`, along with any uniforms and
 * functions it needs. `at` is a spot in the picture this eye sees, from its upper left (0, 0) to its lower
 * right (1, 1), and may lie outside it on a screen; `eye` is 0 for the left and 1 for the right. The result is
 * the spot to show there instead; outside 0 to 1 nothing is shown.
 */
export interface PictureEffect {
  shader: string;
  /** Called once, with the linked program in use: the place to look up uniforms and create textures. */
  start(gl: WebGL2RenderingContext, program: WebGLProgram): RunningEffect;
  /**
   * Whether {@link PictureMoment.pictureTime} is wanted now. Finding it out takes a little time on every
   * frame, so say no while the effect does nothing.
   */
  wantsPictureTime?: () => boolean;
}

export interface RunningEffect {
  /**
   * Called for every headset frame before it is drawn, with the program in use: set the uniforms and bind the
   * textures here. Texture units 1 to 7 are the effect's; 0 is the video's. Uploads start with WebGL's defaults.
   */
  prepare(moment: PictureMoment): void;
  dispose?: () => void;
}

export interface PictureMoment {
  /**
   * The time in the video of the very picture drawn now, in seconds. Null while it is not certain, as during a
   * seek, and when the effect did not ask for it.
   */
  pictureTime: number | null;
  /** Where the video is, or is going while it seeks. */
  currentTime: number;
}

const registered = new Set<ImmersiveAddon>();

/** Adds to every video played in the headset from now on. Returns what takes the add-on away again. */
export function registerImmersiveAddon(addon: ImmersiveAddon): () => void {
  registered.add(addon);
  return () => void registered.delete(addon);
}

interface Attached {
  name: string;
  attachment: ImmersiveAttachment | null;
  failed: boolean;
}

/** The add-ons of one playback, kept from harming it. */
export class AttachedAddons {
  private readonly all: Attached[] = [];
  private readonly effectOwner: Attached | null = null;

  constructor(video: ImmersiveVideoInfo) {
    for (const addon of registered) {
      const attached: Attached = { name: addon.name, attachment: null, failed: false };
      try {
        attached.attachment = addon.attach(video);
      } catch (error) {
        this.fail(attached, error);
      }
      if (!attached.attachment && !attached.failed) continue;
      this.all.push(attached);
      if (!attached.attachment?.effect) continue;
      if (this.effectOwner) {
        this.fail(attached, new Error(`${this.effectOwner.name} already changes the picture`));
      } else {
        this.effectOwner = attached;
      }
    }
  }

  get effect(): PictureEffect | null {
    return this.effectOwner?.attachment?.effect ?? null;
  }

  effectFailed(error: unknown) {
    if (this.effectOwner) this.fail(this.effectOwner, error);
  }

  /** The buttons with ids unique among all add-ons, and one for each add-on that failed. */
  buttons(): ImmersiveButton[] {
    return this.all.flatMap((attached, index) => {
      if (!attached.failed) {
        try {
          const buttons = attached.attachment?.buttons?.() ?? [];
          return buttons.map((button) => ({ ...button, id: `${index}:${button.id}` }));
        } catch (error) {
          this.fail(attached, error);
        }
      }
      return [{ id: `${index}:failed`, label: `${attached.name}: failed`, width: 220, press: () => {} }];
    });
  }

  press(id: string) {
    const button = this.buttons().find((candidate) => candidate.id === id);
    try {
      button?.press();
    } catch (error) {
      this.fail(this.all[Number.parseInt(id)]!, error);
    }
  }

  dispose() {
    for (const attached of this.all) this.release(attached);
  }

  private fail(attached: Attached, error: unknown) {
    console.error(`The headset add-on "${attached.name}" failed:`, error);
    attached.failed = true;
    this.release(attached);
  }

  private release(attached: Attached) {
    const { attachment } = attached;
    attached.attachment = null;
    try {
      attachment?.dispose?.();
    } catch (error) {
      console.error(`The headset add-on "${attached.name}" did not end cleanly:`, error);
    }
  }
}
