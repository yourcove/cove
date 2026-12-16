import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { SuggestionEvidenceText } from "../components/SuggestionEvidenceText";

const REFERENCE_LINE = "Reference match resolved to this local performer.";

describe("SuggestionEvidenceText", () => {
  it("does not call a match from saved faces or tags a reference match", () => {
    render(
      <SuggestionEvidenceText
        suggestion={{ why: "Already tagged on 2 videos or images that contain this face where this face appears" }}
        isReferenceOnly={false}
      />,
    );

    expect(screen.queryByText(REFERENCE_LINE)).toBeNull();
    expect(screen.getByText(/Already tagged on 2 videos or images/)).toBeTruthy();
  });

  it("says a reference match resolved to a local performer and links its record", () => {
    render(
      <SuggestionEvidenceText
        suggestion={{ why: "Matches an existing performer", externalUrl: "https://reference.example/performers/1" }}
        isReferenceOnly={false}
      />,
    );

    expect(screen.getByText(REFERENCE_LINE)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Open reference record" })).toBeTruthy();
  });

  it("offers to import a match that exists only in a reference database", () => {
    render(<SuggestionEvidenceText suggestion={{ why: "Found in a reference database" }} isReferenceOnly />);

    expect(screen.getByText("External reference match. Import it to create a local performer link.")).toBeTruthy();
  });
});
