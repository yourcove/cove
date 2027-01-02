import type { ListSortOption } from "./listSortOptions";

function renderOption(option: ListSortOption) {
  return (
    <option key={option.value} value={option.value} title={option.extensionName}>
      {option.label}
    </option>
  );
}

export function ActivitySortOptions({ options }: { options: ListSortOption[] }) {
  const activity = options
    .filter((option) => option.category === "activity")
    .sort((a, b) => (a.activityOrder ?? Infinity) - (b.activityOrder ?? Infinity));
  if (!activity.length) return options.map(renderOption);
  const library = options.filter((option) => option.category !== "activity");
  return (
    <>
      {library.length > 0 && <optgroup label="Library">{library.map(renderOption)}</optgroup>}
      <optgroup label="My Activity">{activity.map(renderOption)}</optgroup>
    </>
  );
}
