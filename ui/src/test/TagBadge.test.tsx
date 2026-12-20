import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { TagBadge } from "../components/shared";

const groupedTag = { color: null, tagGroupColor: "#5f95ce", tagGroupName: "Example group" };

describe("TagBadge group marker", () => {
  it("names the tag's group in the marker tooltip", () => {
    render(<TagBadge name="Grouped tag" tag={groupedTag} />);

    expect(screen.getByTitle("Tag group: Example group")).toBeInTheDocument();
  });

  it("prefers an explicit group name over the tag's", () => {
    render(<TagBadge name="Grouped tag" tag={groupedTag} groupName="Other group" />);

    expect(screen.getByTitle("Tag group: Other group")).toBeInTheDocument();
  });

  it("falls back to a generic tooltip when the group name is unknown", () => {
    render(<TagBadge name="Grouped tag" groupColor="#5f95ce" />);

    expect(screen.getByTitle("Tag group")).toBeInTheDocument();
  });

  it("keeps the tag's group name when given the tag's own group color", () => {
    render(<TagBadge name="Grouped tag" tag={groupedTag} groupColor="#5F95CE" />);

    expect(screen.getByTitle("Tag group: Example group")).toBeInTheDocument();
  });

  it("doesn't borrow the tag's group name for an explicit color from another group", () => {
    render(<TagBadge name="Grouped tag" tag={groupedTag} groupColor="#a43737" />);

    expect(screen.getByTitle("Tag group")).toBeInTheDocument();
  });

  it("marks a group that has no color with a neutral dot", () => {
    render(<TagBadge name="Grouped tag" tag={{ color: null, tagGroupColor: null, tagGroupName: "Plain group" }} />);

    expect(screen.getByTitle("Tag group: Plain group")).toBeInTheDocument();
  });

  it("shows no marker for an ungrouped tag", () => {
    render(<TagBadge name="Ungrouped tag" tag={{ color: null, tagGroupColor: null, tagGroupName: null }} />);

    expect(screen.queryByTitle(/Tag group/)).not.toBeInTheDocument();
  });
});

describe("TagBadge link", () => {
  it("is a link to its route that leaves modified clicks to the browser", () => {
    const onClick = vi.fn();
    render(<TagBadge name="Linked tag" route={{ page: "tag", id: 5 }} onClick={onClick} />);

    const link = screen.getByRole("link", { name: "Linked tag" });
    expect(link).toHaveAttribute("href", "/tag/5");
    expect(fireEvent.click(link, { ctrlKey: true })).toBe(true);
    expect(onClick).not.toHaveBeenCalled();

    fireEvent.click(link);
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it("keeps the link beside the action menu of a reportable tag", () => {
    render(
      <TagBadge
        name="Detected tag"
        route={{ page: "tag", id: 5 }}
        onClick={() => {}}
        reportable
        onReportIncorrect={() => {}}
      />,
    );

    expect(screen.getByRole("link", { name: "Detected tag" })).toHaveAttribute("href", "/tag/5");
  });

  it("stays a button without a route", () => {
    render(<TagBadge name="Action tag" onClick={() => {}} />);

    expect(screen.getByRole("button", { name: "Action tag" })).toBeInTheDocument();
    expect(screen.queryByRole("link")).not.toBeInTheDocument();
  });
});
