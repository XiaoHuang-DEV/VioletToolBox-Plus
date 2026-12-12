import { EmptyState } from "@heroui/react";
import { Inbox } from "lucide-react";

/**
 * Shared empty state wrapping the HeroUI EmptyState container.
 * Used for log areas, partition tables, lists and other "no data" scenes,
 * replacing scattered hand-written empty divs.
 */
export function PageEmpty({
  icon,
  title,
  hint,
  action,
  className,
}: {
  icon?: React.ReactNode;
  title: string;
  hint?: string;
  action?: React.ReactNode;
  className?: string;
}) {
  return (
    <EmptyState
      className={`flex h-full min-h-32 flex-col items-center justify-center gap-2 text-center ${className ?? ""}`}
    >
      <span className="grid h-9 w-9 place-items-center rounded-xl bg-foreground/5 text-foreground/40">
        {icon ?? <Inbox size={19} />}
      </span>
      <p className="text-[12.5px] font-medium text-foreground/70">{title}</p>
      {hint ? (
        <p className="max-w-[36ch] text-[12px] leading-relaxed text-muted">
          {hint}
        </p>
      ) : null}
      {action ? <div className="mt-1">{action}</div> : null}
    </EmptyState>
  );
}
