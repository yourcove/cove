import { forwardRef, type ReactNode } from "react";
import { Puzzle, type LucideIcon, type LucideProps } from "lucide-react";
import { DynamicIcon, iconNames, type IconName } from "lucide-react/dynamic.js";

// ============================================================================
// Icon resolver — maps manifest icon names to Lucide components
// ============================================================================
const validIconNames = new Set<string>(iconNames);
const withoutSeparators = (name: string) => name.replace(/[^a-z0-9]/g, "");
const iconNamesWithoutHyphens = new Map(iconNames.map((name) => [withoutSeparators(name), name]));
const iconComponents = new Map<IconName, LucideIcon>();

/**
 * Lucide component for a manifest icon name, or the fallback when the name is missing or unknown. Names without
 * hyphens, such as "folderopen", work too. The exact name wins: "letters" and "letter-s" are different icons.
 */
export function resolveExtensionIcon(name?: string, fallback: LucideIcon = Puzzle): LucideIcon {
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
