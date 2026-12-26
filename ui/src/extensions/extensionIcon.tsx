import { forwardRef, type ReactNode } from "react";
import { Puzzle, type LucideIcon, type LucideProps } from "lucide-react";
import { DynamicIcon, iconNames, type IconName } from "lucide-react/dynamic.js";

// ============================================================================
// Icon resolver — maps manifest icons to components
// ============================================================================
const validIconNames = new Set<string>(iconNames);
const withoutSeparators = (name: string) => name.replace(/[^a-z0-9]/g, "");
const iconNamesWithoutHyphens = new Map(iconNames.map((name) => [withoutSeparators(name), name]));
const iconComponents = new Map<string, LucideIcon>();

/** The icon file is only a mask over the text color, so its markup never becomes part of the page. */
function ownIcon(address: string): LucideIcon {
  let Icon = iconComponents.get(address);
  if (!Icon) {
    const mask = `url("${address}") center / contain no-repeat`;
    Icon = forwardRef<SVGSVGElement, LucideProps>(({ className }, ref) => (
      <svg ref={ref} aria-hidden="true" className={className} style={{ mask, WebkitMask: mask }}>
        <rect width="100%" height="100%" fill="currentColor" />
      </svg>
    ));
    iconComponents.set(address, Icon);
  }
  return Icon;
}

/**
 * Component for a manifest icon: a Lucide name, or the asset address the server gives for an extension's own icon.
 * The fallback when the name is missing or unknown. Names without hyphens, such as "folderopen", work too. The
 * exact name wins: "letters" and "letter-s" are different icons.
 */
export function resolveExtensionIcon(name?: string, fallback: LucideIcon = Puzzle): LucideIcon {
  if (name?.startsWith("/api/extensions/assets/")) return ownIcon(name);

  const normalizedName = name?.toLowerCase();
  if (!normalizedName) return fallback;

  const iconName = validIconNames.has(normalizedName)
    ? (normalizedName as IconName)
    : iconNamesWithoutHyphens.get(withoutSeparators(normalizedName));
  if (!iconName) return fallback;

  let Icon = iconComponents.get(iconName);
  if (!Icon) {
    // Keep the component type stable when manifest refreshes register routes again.
    Icon = forwardRef<SVGSVGElement, LucideProps>((props, ref) => <DynamicIcon {...props} name={iconName} ref={ref} />);
    Icon.displayName = `ExtensionIcon(${iconName})`;
    iconComponents.set(iconName, Icon);
  }
  return Icon;
}

/**
 * Icon for an extension-contributed detail tab and its count card. A tab that declares no icon gets
 * none, so the page's own default applies.
 */
export function extensionTabIcon(name?: string): ReactNode {
  if (!name) return undefined;
  const Icon = resolveExtensionIcon(name);
  return <Icon className="h-4 w-4" />;
}
