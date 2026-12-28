import { fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { RelatedFilterCriterion } from "../api/types";
import { VIDEO_CRITERIA } from "../components/filterCriteriaCatalogs";
import type { CriterionDefinition } from "../components/filterCriteriaTypes";
import { RelatedFilterWorkspace } from "../components/RelatedFilterWorkspace";

const { permissions } = vi.hoisted(() => ({ permissions: { allowed: new Set<string>() } }));

vi.mock("../auth/optionalAuth", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../auth/optionalAuth")>();
  return {
    ...actual,
    useOptionalAuth: () => ({ hasPermission: (permission: string) => permissions.allowed.has(permission) }),
  };
});

const relatedPerformers = VIDEO_CRITERIA.find(
  (criterion) => criterion.type === "related" && criterion.entityType === "performers",
) as CriterionDefinition;

function renderWorkspace(value?: RelatedFilterCriterion) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <RelatedFilterWorkspace
        criterion={relatedPerformers}
        value={value}
        onChange={vi.fn()}
        selection={null}
        onSelectionChange={vi.fn()}
      />
    </QueryClientProvider>,
  );
  fireEvent.change(screen.getByRole("searchbox", { name: "Search performer filter criteria" }), {
    target: { value: "face count" },
  });
}

describe("related filter permissions", () => {
  beforeEach(() => {
    permissions.allowed = new Set();
  });

  it("offers Face Count of related performers to users who can view faces", () => {
    permissions.allowed = new Set(["faces.read"]);
    renderWorkspace();
    expect(screen.getByRole("tab", { name: /Face Count/ })).toBeInTheDocument();
  });

  it("hides Face Count of related performers from users who cannot view faces", () => {
    renderWorkspace();
    expect(screen.queryByRole("tab", { name: /Face Count/ })).not.toBeInTheDocument();
  });

  it("keeps an active Face Count listed, so it can be removed", () => {
    renderWorkspace({
      objectFilter: { faceCountCriterion: { modifier: "EQUALS", value: 0 } },
    } as RelatedFilterCriterion);
    expect(screen.getAllByRole("tab", { name: /Face Count/ }).length).toBeGreaterThan(0);
  });
});
