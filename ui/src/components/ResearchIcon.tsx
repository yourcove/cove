import { forwardRef, type SVGProps } from "react";

/**
 * Research: a conical flask with a magnifier over its lower right corner. The flask's outline stops short
 * of the lens, so the two shapes stay apart at 16 pixels.
 */
export const ResearchIcon = forwardRef<SVGSVGElement, SVGProps<SVGSVGElement>>(function ResearchIcon(props, ref) {
  return (
    <svg
      ref={ref}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      {...props}
    >
      <path d="M7 2h8" />
      <path d="M13 2v6l1 2" />
      <path d="M9 2v6L3.3 18.6A2 2 0 0 0 5 21.5h4.5" />
      <circle cx="15.5" cy="16" r="3.75" />
      <path d="m18.3 18.8 3.2 3.2" />
    </svg>
  );
});
