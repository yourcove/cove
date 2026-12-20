export const LIST_PER_PAGE_OPTIONS = [20, 40, 60, 120, 250, 500, 1000];

export const toolbarControlClass = "min-h-11 rounded-lg sm:min-h-9";
export const toolbarActionClass = `${toolbarControlClass} inline-flex items-center justify-center gap-1 border border-border bg-card/70 min-w-11 sm:min-w-9 px-2 text-sm text-secondary transition-colors hover:border-accent/50 hover:text-accent sm:text-xs`;

// Leave room for the segment's 1px border and 2px padding on both sides.
export const toolbarInsetClass = "min-h-[2.375rem] sm:min-h-[1.875rem]";
export const toolbarSegmentClass = `${toolbarControlClass} flex items-center gap-1 border border-border bg-card/70 p-0.5 shadow-sm`;
export const toolbarSelectClass = `${toolbarInsetClass} rounded-md border border-border/60 bg-input px-2.5 py-1 text-sm text-foreground focus:outline-none focus:border-accent sm:px-2 sm:text-xs`;
export const toolbarIconButtonClass = `${toolbarInsetClass} inline-flex min-w-[2.375rem] items-center justify-center rounded-md border border-transparent p-1.5 text-secondary hover:bg-card hover:text-foreground focus:outline-none focus:border-accent sm:min-w-[1.875rem]`;
