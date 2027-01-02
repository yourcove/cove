import { useRef, type ReactNode } from "react";
import { useOverlayFocus } from "../hooks/useOverlayFocus";
import { handleDialogConfirm } from "../keyboard/dialog";

export function DialogPanel({
  label,
  className,
  children,
  onClose,
}: {
  label: string;
  className: string;
  children: ReactNode;
  onClose: () => void;
}) {
  const panel = useRef<HTMLDivElement>(null);
  useOverlayFocus(true, panel, onClose);
  return (
    <div
      ref={panel}
      tabIndex={-1}
      role="dialog"
      aria-modal="true"
      aria-label={label}
      className={className}
      onKeyDown={handleDialogConfirm}
      onClick={(event) => event.stopPropagation()}
    >
      {children}
    </div>
  );
}
