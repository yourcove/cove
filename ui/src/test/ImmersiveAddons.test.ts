import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AttachedAddons, registerImmersiveAddon, type ImmersiveAddon } from "../vr/immersiveAddons";
import { FLAT_VR } from "../vr/immersiveVideo";

const effect = { shader: "", start: () => ({ prepare() {} }) };

describe("what extensions add to immersive playback", () => {
  let remove: (() => void)[] = [];
  const add = (addon: ImmersiveAddon) => remove.push(registerImmersiveAddon(addon));
  const attach = () => new AttachedAddons({ videoId: 5, fileId: 8, vr: FLAT_VR });

  beforeEach(() => {
    vi.spyOn(console, "error").mockImplementation(() => {});
  });
  afterEach(() => {
    for (const take of remove) take();
    remove = [];
    vi.restoreAllMocks();
  });

  it("tells add-ons which video plays, and presses the right button", () => {
    const asked = vi.fn();
    const pressed = vi.fn();
    add({ name: "Nothing", attach: () => null });
    for (const name of ["One", "Two"]) {
      add({
        name,
        attach: (video) => {
          asked(video);
          return { buttons: () => [{ id: "x", label: name, press: () => pressed(name) }] };
        },
      });
    }
    const addons = attach();
    expect(asked).toHaveBeenCalledWith({ videoId: 5, fileId: 8, vr: FLAT_VR });
    const buttons = addons.buttons();
    expect(buttons.map(({ label }) => label)).toEqual(["One", "Two"]);
    addons.press(buttons[1]!.id);
    expect(pressed.mock.calls).toEqual([["Two"]]);
  });

  it("no longer adds what was taken away", () => {
    add({ name: "One", attach: () => ({ buttons: () => [{ id: "x", label: "One", press: () => {} }] }) });
    remove.pop()!();
    expect(attach().buttons()).toEqual([]);
  });

  it("drops an add-on that fails, whenever it does, and says so on the panel", () => {
    const disposed = vi.fn();
    const boom = () => {
      throw new Error("boom");
    };
    add({ name: "Attach", attach: boom });
    add({ name: "Buttons", attach: () => ({ buttons: boom, dispose: () => disposed("Buttons") }) });
    add({
      name: "Press",
      attach: () => ({ buttons: () => [{ id: "p", label: "Press", press: boom }], dispose: () => disposed("Press") }),
    });
    const addons = attach();
    const before = addons.buttons();
    expect(before.map(({ label }) => label)).toEqual(["Attach: failed", "Buttons: failed", "Press"]);
    addons.press(before[2]!.id);
    expect(addons.buttons().map(({ label }) => label)).toEqual(["Attach: failed", "Buttons: failed", "Press: failed"]);
    addons.dispose();
    expect(disposed.mock.calls).toEqual([["Buttons"], ["Press"]]);
  });

  it("lets one add-on change the picture and says when another cannot", () => {
    add({ name: "First", attach: () => ({ effect }) });
    add({ name: "Second", attach: () => ({ effect: { ...effect } }) });
    const addons = attach();
    expect(addons.effect).toBe(effect);
    expect(addons.buttons().map(({ label }) => label)).toEqual(["Second: failed"]);
    addons.effectFailed(new Error("does not compile"));
    expect(addons.effect).toBeNull();
    expect(addons.buttons().map(({ label }) => label)).toEqual(["First: failed", "Second: failed"]);
  });
});
