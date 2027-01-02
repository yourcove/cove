import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { RouteRegistryProvider } from "../router/RouteRegistry";
import { ListPage } from "../components/ListPage";
import { customFieldDefinitionsQueryKey } from "../hooks/useCustomFieldDefinitions";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { it, expect, vi } from "vitest";
import { ActivitySortOptions } from "../components/ActivitySortOptions";
import { FilterDialog } from "../components/FilterDialog";
import { createExtensionCriterionDefinition } from "../extensions/extensionListFilters";

it("keeps extension filters in their category when searching by provider", () => {
  const contribution = {
    extensionId: "provider",
    extensionName: "Example Tools",
    entityType: "videos",
    criterionType: "number",
    order: 1,
  };
  const criteria = [
    createExtensionCriterionDefinition({
      ...contribution,
      id: "quality",
      label: "Quality",
      customFieldKey: "quality",
    })!,
    createExtensionCriterionDefinition({
      ...contribution,
      id: "score",
      label: "Score",
      customFieldKey: "score",
      category: "activity",
    })!,
  ];
  render(<FilterDialog open onClose={vi.fn()} onApply={vi.fn()} criteria={criteria} activeFilter={{}} />);
  fireEvent.change(screen.getByRole("searchbox"), { target: { value: "tools" } });
  for (const [region, name] of [
    ["Library", "Quality"],
    ["My Activity", "Score"],
  ]) {
    expect(within(screen.getByRole("region", { name: region })).getByRole("tab", { name })).toHaveAttribute(
      "title",
      "Example Tools",
    );
  }
});

it("groups sorts by declared category even for unfamiliar keys", () => {
  render(
    <select>
      <ActivitySortOptions
        options={[
          { value: "title", label: "Title" },
          {
            value: "custom:number:prediction",
            label: "Prediction",
            category: "activity",
            extensionName: "Example Tools",
          },
        ]}
      />
    </select>,
  );
  expect(screen.getByRole("option", { name: "Prediction" }).parentElement).toHaveAttribute("label", "My Activity");
  expect(screen.getByRole("option", { name: "Prediction" })).toHaveAttribute("title", "Example Tools");
  expect(screen.getByRole("option", { name: "Title" }).parentElement).toHaveAttribute("label", "Library");
});

vi.mock("../extensions/ExtensionLoader", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../extensions/ExtensionLoader")>();
  const getListSortsForEntity = () => [
    {
      id: "prediction",
      entityType: "videos",
      extensionId: "tools",
      extensionName: "Example Tools",
      label: "Prediction",
      customFieldKey: "prediction",
      customFieldType: "number",
      category: "activity",
      order: 1,
    },
  ];
  return { ...actual, useExtensions: () => ({ ...actual.useExtensions(), getListSortsForEntity }) };
});

it("uses the extension category and label once for a sortable custom field", () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(customFieldDefinitionsQueryKey("video"), [
    {
      id: 1,
      key: "prediction",
      type: "number",
      label: "Prediction",
      entityTypes: ["video"],
      sortable: true,
      filterable: true,
      options: [],
      isMultiValue: false,
    },
  ]);
  render(
    <QueryClientProvider client={client}>
      <RouteRegistryProvider>
        <ListPage
          title="Videos"
          filterMode="videos"
          sortOptions={[{ value: "title", label: "Title" }]}
          filter={{ page: 1, perPage: 40, sort: "custom:number:prediction" }}
          onFilterChange={vi.fn()}
          totalCount={0}
          isLoading={false}
        >
          <div />
        </ListPage>
      </RouteRegistryProvider>
    </QueryClientProvider>,
  );
  const select = screen.getByRole("combobox", { name: "Primary sort" });
  expect(select.querySelectorAll('option[value="custom:number:prediction"]')).toHaveLength(1);
  expect(select).toHaveAttribute("title", "Example Tools");
  expect(within(select).getByRole("option", { name: "Prediction" }).parentElement).toHaveAttribute(
    "label",
    "My Activity",
  );
});

vi.mock("../auth/AuthContext", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../auth/AuthContext")>()),
  useAuth: () => ({ user: null }),
}));
vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({ config: { ui: { keybindingOverrides: {} } } }),
  useOptionalAppConfig: () => undefined,
}));
