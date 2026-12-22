import { useQuery, type UseQueryResult } from "@tanstack/react-query";
import {
  Activity,
  BarChart3,
  Brain,
  Building2,
  CheckCircle2,
  Database,
  Eye,
  FileText,
  Film,
  Fingerprint,
  HardDrive,
  Headphones,
  Heart,
  ImageIcon,
  Images,
  Layers,
  ScanSearch,
  Sparkles,
  Tags,
  Users,
} from "lucide-react";
import type { LucideIcon } from "lucide-react";
import type { ReactNode } from "react";
import { system } from "../api/client";
import type { Stats, StatsEstimableCount, StatsFileTotals } from "../api/types";
import { formatAggregateDuration } from "../components/MediaAggregateMetadata";
import { formatFileSize } from "../components/shared";
import type { Route } from "../router/location";

type MetricTone = "cyan" | "emerald" | "amber" | "rose" | "violet" | "sky" | "slate";

interface MetricCardProps {
  label: string;
  value: string;
  detail?: string;
  /** Hover text for the whole card. */
  title?: string;
  icon: LucideIcon;
  tone?: MetricTone;
}

const estimateExplanation =
  "PostgreSQL's row estimate, rounded. Counting this table exactly takes seconds on large libraries; " +
  "the estimate follows the table's current size but can be off by 10% or more after many rows change.";

/** The counts the header's total adds up. */
const totalEntityCounts: StatsEstimableCount[] = [
  "videoCount",
  "imageCount",
  "galleryCount",
  "performerCount",
  "studioCount",
  "tagCount",
  "groupCount",
  "audioCount",
  "textCount",
  "segmentCount",
];

const toneClasses: Record<MetricTone, string> = {
  cyan: "border-cyan-500/30 bg-cyan-500/10 text-cyan-300",
  emerald: "border-emerald-500/30 bg-emerald-500/10 text-emerald-300",
  amber: "border-amber-500/30 bg-amber-500/10 text-amber-300",
  rose: "border-rose-500/30 bg-rose-500/10 text-rose-300",
  violet: "border-violet-500/30 bg-violet-500/10 text-violet-300",
  sky: "border-sky-500/30 bg-sky-500/10 text-sky-300",
  slate: "border-border bg-card text-secondary",
};

export function StatsPage(_props?: { onNavigate?: (route: Route) => void }) {
  const {
    data: stats,
    isLoading,
    error,
  } = useQuery({ queryKey: ["stats"], queryFn: ({ signal }) => system.stats(signal) });
  // Started with the counts, not after them: adding up every file's size is the slow part on a large
  // library, and only the Files section waits for it. A retry, or a refetch whenever the window regains
  // focus, would scan every file again.
  const fileTotals = useQuery({
    queryKey: ["stats", "files"],
    queryFn: ({ signal }) => system.statsFileTotals(signal),
    retry: false,
    refetchOnWindowFocus: false,
    staleTime: 5 * 60_000,
  });

  if (isLoading) {
    return <div className="p-6 text-secondary">Loading stats...</div>;
  }

  if (error) {
    return <div className="p-6 text-red-300">Failed to load stats: {(error as Error).message}</div>;
  }

  if (!stats) {
    return <div className="p-6 text-secondary">No stats available.</div>;
  }

  const totalEntities = totalEntityCounts.reduce((total, key) => total + stats[key], 0);
  const totalEstimated = totalEntityCounts.some((key) => isEstimated(stats, key));

  return (
    <div className="space-y-8 p-6">
      <div className="flex items-center justify-between gap-4">
        <div>
          <h1 className="text-3xl font-bold text-foreground">Stats</h1>
          <p className="mt-1 text-sm text-secondary" title={totalEstimated ? estimateExplanation : undefined}>
            {totalEstimated ? formatEstimate(totalEntities) : formatCount(totalEntities)} total entities
          </p>
        </div>
        <div className="inline-flex items-center gap-2 rounded-lg border border-border bg-card px-3 py-2 text-sm text-secondary">
          <BarChart3 className="h-4 w-4 text-accent" />
          Library totals
        </div>
      </div>

      <MetricSection title="Entities" icon={Database} metrics={entityMetrics(stats)} />
      <MetricSection
        title="Files"
        icon={HardDrive}
        metrics={fileTotals.data ? fileMetrics(fileTotals.data) : []}
        status={fileTotalsStatus(fileTotals)}
      />
      <MetricSection title="Playback" icon={Activity} metrics={engagementMetrics(stats)} />
      <MetricSection title="AI Data" icon={Sparkles} metrics={aiMetrics(stats)} />
      <MetricSection title="Engagement" icon={Heart} metrics={likeMetrics(stats)} />
    </div>
  );
}

function MetricSection({
  title,
  icon: Icon,
  metrics,
  status,
}: {
  title: string;
  icon: LucideIcon;
  metrics: MetricCardProps[];
  /** Shown in place of the cards while they load or when they failed to. */
  status?: ReactNode;
}) {
  return (
    <section className="space-y-3">
      <div className="flex items-center gap-2">
        <Icon className="h-5 w-5 text-accent" />
        <h2 className="text-lg font-semibold text-foreground">{title}</h2>
      </div>
      {status ? (
        <div className="rounded-lg border border-border bg-surface p-4 text-sm text-secondary">{status}</div>
      ) : (
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
          {metrics.map((metric) => (
            <MetricCard key={`${title}-${metric.label}`} {...metric} />
          ))}
        </div>
      )}
    </section>
  );
}

function MetricCard({ label, value, detail, title, icon: Icon, tone = "slate" }: MetricCardProps) {
  return (
    <div className="rounded-lg border border-border bg-surface p-4" title={title}>
      <div className="mb-3 flex items-center justify-between gap-3">
        <div className="min-w-0 text-sm font-medium text-secondary">{label}</div>
        <div className={`shrink-0 rounded-md border p-2 ${toneClasses[tone]}`}>
          <Icon className="h-4 w-4" />
        </div>
      </div>
      <div className="truncate text-2xl font-semibold text-foreground">{value}</div>
      {detail ? <div className="mt-1 truncate text-xs text-muted">{detail}</div> : null}
    </div>
  );
}

function entityMetrics(stats: Stats): MetricCardProps[] {
  return [
    { label: "Videos", ...countMetric(stats, "videoCount"), icon: Film, tone: "cyan" },
    { label: "Images", ...countMetric(stats, "imageCount"), icon: ImageIcon, tone: "emerald" },
    { label: "Audios", ...countMetric(stats, "audioCount"), icon: Headphones, tone: "amber" },
    { label: "Texts", ...countMetric(stats, "textCount"), icon: FileText, tone: "rose" },
    { label: "Galleries", ...countMetric(stats, "galleryCount"), icon: Images, tone: "sky" },
    { label: "Performers", ...countMetric(stats, "performerCount"), icon: Users, tone: "violet" },
    { label: "Studios", ...countMetric(stats, "studioCount"), icon: Building2, tone: "cyan" },
    { label: "Tags", ...countMetric(stats, "tagCount"), icon: Tags, tone: "emerald" },
    { label: "Groups", ...countMetric(stats, "groupCount"), icon: Layers, tone: "amber" },
  ];
}

/** What the Files section shows in place of its cards until the totals arrive. */
function fileTotalsStatus(query: UseQueryResult<StatsFileTotals>): ReactNode {
  if (query.data) return undefined;
  if (query.error) return <span className="text-red-300">Failed to load file totals: {query.error.message}</span>;
  return "Adding up file sizes and durations...";
}

function fileMetrics(totals: StatsFileTotals): MetricCardProps[] {
  return [
    { label: "Total File Size", value: formatFileSize(totals.totalFileSize), icon: HardDrive, tone: "slate" },
    {
      label: "Video Files",
      value: formatFileSize(totals.videoFileSize),
      detail: formatAggregateDuration(totals.videoDuration),
      icon: Film,
      tone: "cyan",
    },
    { label: "Image Files", value: formatFileSize(totals.imageFileSize), icon: ImageIcon, tone: "emerald" },
    {
      label: "Audio Files",
      value: formatFileSize(totals.audioFileSize),
      detail: formatAggregateDuration(totals.audioDuration),
      icon: Headphones,
      tone: "amber",
    },
    { label: "Text Files", value: formatFileSize(totals.textFileSize), icon: FileText, tone: "rose" },
  ];
}

function engagementMetrics(stats: Stats): MetricCardProps[] {
  return [
    {
      label: "Video Plays",
      value: formatCount(stats.videoPlayCount),
      detail: `${formatCount(stats.videoCompleteCount)} completed`,
      icon: Film,
      tone: "cyan",
    },
    {
      label: "Audio Plays",
      value: formatCount(stats.audioPlayCount),
      detail: `${formatCount(stats.audioCompleteCount)} completed`,
      icon: Headphones,
      tone: "amber",
    },
    {
      label: "Text Reads",
      value: formatCount(stats.textReadCount),
      detail: `${formatCount(stats.textCompleteCount)} completed`,
      icon: FileText,
      tone: "rose",
    },
    {
      label: "Image Views",
      value: formatCount(stats.imageViewCount),
      detail: `${formatCount(stats.imageCompleteCount)} completed`,
      icon: Eye,
      tone: "emerald",
    },
    {
      label: "Segment Plays",
      value: formatCount(stats.segmentViewCount),
      detail: `${formatCount(stats.segmentCompleteCount)} completed`,
      icon: Layers,
      tone: "cyan",
    },
    {
      label: "Video Watch Time",
      value: formatAggregateDuration(stats.videoConsumedSeconds),
      icon: CheckCircle2,
      tone: "sky",
    },
    {
      label: "Audio Listen Time",
      value: formatAggregateDuration(stats.audioConsumedSeconds),
      icon: Activity,
      tone: "violet",
    },
    {
      label: "Text Read Time",
      value: formatAggregateDuration(stats.textConsumedSeconds),
      icon: FileText,
      tone: "slate",
    },
    {
      label: "Image View Time",
      value: formatAggregateDuration(stats.imageConsumedSeconds),
      icon: ImageIcon,
      tone: "emerald",
    },
    {
      label: "Segment Watch Time",
      value: formatAggregateDuration(stats.segmentConsumedSeconds),
      icon: Layers,
      tone: "cyan",
    },
  ];
}

function aiMetrics(stats: Stats): MetricCardProps[] {
  return [
    { label: "AI Runs", value: formatCount(stats.aiRunCount), icon: Sparkles, tone: "violet" },
    { label: "Segments", ...countMetric(stats, "segmentCount"), icon: Layers, tone: "cyan" },
    { label: "Embeddings", ...countMetric(stats, "embeddingCount"), icon: Brain, tone: "sky" },
    { label: "Detections", ...countMetric(stats, "detectionCount"), icon: ScanSearch, tone: "amber" },
    { label: "Tag Applications", ...countMetric(stats, "tagApplicationCount"), icon: Tags, tone: "emerald" },
    { label: "Faces", ...countMetric(stats, "faceCount"), icon: Fingerprint, tone: "rose" },
    { label: "Face Appearances", ...countMetric(stats, "faceAppearanceCount"), icon: Eye, tone: "slate" },
  ];
}

function likeMetrics(stats: Stats): MetricCardProps[] {
  return [
    { label: "Likes", value: formatCount(stats.totalLikes), icon: Heart, tone: "rose" },
    { label: "Derived Likes", value: formatCount(stats.totalDerivedLikes), icon: Activity, tone: "amber" },
    { label: "Favorites", value: formatCount(stats.totalFavorites), icon: CheckCircle2, tone: "emerald" },
    { label: "Consumed Time", value: formatAggregateDuration(stats.totalPlayDuration), icon: BarChart3, tone: "sky" },
  ];
}

function formatCount(value: number) {
  return Math.round(value || 0).toLocaleString();
}

function isEstimated(stats: Stats, key: StatsEstimableCount) {
  return stats.estimatedCounts?.includes(key) ?? false;
}

/** A count card's value, rounded and marked as an estimate when the API reports PostgreSQL's row estimate. */
function countMetric(stats: Stats, key: StatsEstimableCount): Pick<MetricCardProps, "value" | "detail" | "title"> {
  if (!isEstimated(stats, key)) return { value: formatCount(stats[key]) };
  return { value: formatEstimate(stats[key]), detail: "Estimated", title: estimateExplanation };
}

/** Three significant figures, such as ≈1.47M: an estimate is not exact to the last row. */
function formatEstimate(value: number) {
  return `≈${new Intl.NumberFormat(undefined, { notation: "compact", maximumSignificantDigits: 3 }).format(value)}`;
}
