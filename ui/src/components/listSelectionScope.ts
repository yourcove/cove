// Library pages use the primary action for the whole query in infinite mode.
// The secondary action only selects the items currently loaded.
export function listSelectionScope(selectLoaded?: () => void) {
  return {
    selectAllLabel: selectLoaded ? "Select all matching" : "Select page",
    onSelectAllMatching: selectLoaded,
    selectAllMatchingLabel: "Select loaded",
  };
}
