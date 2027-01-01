import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { InteractiveRating } from "../components/Rating";
import { RATING_OPTIONS_STORAGE_KEY } from "../utils/ratingPreferences";

function useRatingSystem(type: "stars" | "decimal") {
  window.localStorage.setItem(RATING_OPTIONS_STORAGE_KEY, JSON.stringify({ type, starPrecision: "full" }));
}

afterEach(() => window.localStorage.removeItem(RATING_OPTIONS_STORAGE_KEY));

describe("InteractiveRating keyboard", () => {
  it.each([
    ["full", 80],
    ["half", 70],
    ["quarter", 65],
    ["tenth", 62],
  ] as const)("uses one Tab stop and %s precision", async (starPrecision, next) => {
    localStorage.setItem(RATING_OPTIONS_STORAGE_KEY, JSON.stringify({ type: "stars", starPrecision }));
    const user = userEvent.setup();
    const change = vi.fn();
    function Form() {
      const [value, setValue] = useState<number | undefined>(60);
      return (
        <>
          <InteractiveRating
            value={value}
            onChange={(v) => {
              change(v);
              setValue(v);
            }}
          />
          <button>After</button>
        </>
      );
    }
    render(<Form />);
    await user.tab();
    const rating = screen.getByRole("slider", { name: "Rating" });
    expect(rating).toHaveFocus();
    expect(rating).toHaveAttribute("aria-valuetext", "3 of 5 stars");
    expect(change).not.toHaveBeenCalled();
    await user.keyboard("{ArrowRight}");
    expect(change).toHaveBeenLastCalledWith(next);
    await user.keyboard("{ArrowLeft}");
    expect(change).toHaveBeenLastCalledWith(60);
    await user.keyboard("5{ArrowRight}");
    expect(change).toHaveBeenLastCalledWith(100);
    expect(change).toHaveBeenCalledTimes(3);
    await user.keyboard("2");
    expect(change).toHaveBeenLastCalledWith(40);
    await user.keyboard("0");
    expect(change).toHaveBeenLastCalledWith(undefined);
    expect(rating).toHaveAttribute("aria-valuetext", "Unrated");
    await user.tab();
    expect(screen.getByText("After")).toHaveFocus();
    await user.tab({ shift: true });
    expect(rating).toHaveFocus();
  });
  it("still maps clicks to parts of a star and clears the current rating", () => {
    localStorage.setItem(RATING_OPTIONS_STORAGE_KEY, JSON.stringify({ type: "stars", starPrecision: "half" }));
    const change = vi.fn();
    render(<InteractiveRating value={50} onChange={change} />);
    const third = screen.getAllByTitle("Set rating")[2];
    vi.spyOn(third.querySelector("[data-rating-star]")!, "getBoundingClientRect").mockReturnValue(
      new DOMRect(10, 0, 20, 20),
    );
    fireEvent.click(third, { clientX: 16, detail: 1 });
    expect(change).toHaveBeenLastCalledWith(undefined);
    fireEvent.click(third, { clientX: 26, detail: 1 });
    expect(change).toHaveBeenLastCalledWith(60);
    fireEvent.click(third, { detail: 0 });
    expect(change).toHaveBeenLastCalledWith(60);
  });
  it("keeps the keyboard slider usable while pending pointer actions are disabled", () => {
    useRatingSystem("stars");
    const change = vi.fn();
    render(<InteractiveRating value={20} onChange={change} pending />);
    const slider = screen.getByRole("slider");
    expect(screen.getAllByTitle("Set rating")[0]).toBeDisabled();
    fireEvent.keyDown(slider, { key: "ArrowRight" });
    expect(change).toHaveBeenCalledWith(40);
  });
});
describe("InteractiveRating disabled", () => {
  it("keeps the star buttons in place but ignores them, without the read-only label", () => {
    useRatingSystem("stars");
    const onChange = vi.fn();
    render(<InteractiveRating value={60} onChange={onChange} disabled />);

    const stars = screen.getAllByTitle("Set rating");
    expect(stars).toHaveLength(5);
    for (const star of stars) expect(star).toBeDisabled();
    fireEvent.click(stars[4]);
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.queryByText("Unrated")).not.toBeInTheDocument();
  });

  it("keeps the decimal field, read-only so typing focus stays, and ignores input", () => {
    useRatingSystem("decimal");
    const onChange = vi.fn();
    render(<InteractiveRating value={60} onChange={onChange} disabled />);

    const field = screen.getByRole("spinbutton");
    expect(field).toHaveAttribute("readonly");
    expect(field).not.toBeDisabled();
    // Leaving the field must not send its value again while a save is in flight.
    fireEvent.blur(field);
    expect(onChange).not.toHaveBeenCalled();
  });
});
