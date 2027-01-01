import type { PerDayOvertimeDto, WorkDaySummaryDto } from "@/services/workSessionService";
import type { PublicHoliday } from "@/services/holidayService";

/** One line in the employee's history. `balance` is what the day counts for in the month's balance. */
export type HistoryRow =
  | { kind: "summary"; date: string; data: WorkDaySummaryDto; balance: PerDayOvertimeDto | null }
  | { kind: "holiday"; date: string; data: PublicHoliday }
  | { kind: "missing"; date: string; balance: PerDayOvertimeDto };

/**
 * The days of one month, newest first. Working days without hours are in it too: they count
 * against the balance, so without them the days wouldn't add up to it.
 */
export function buildHistoryRows(
  month: string, // yyyy-MM
  today: string, // yyyy-MM-dd
  summaries: WorkDaySummaryDto[],
  holidays: PublicHoliday[],
  perDay: PerDayOvertimeDto[]
): HistoryRow[] {
  const balanceByDate = new Map(perDay.map((d) => [d.date, d]));
  const inMonth = (date: string) => date.startsWith(month);

  const rows: HistoryRow[] = summaries
    .filter((s) => inMonth(s.date))
    .map((s) => ({ kind: "summary", date: s.date, data: s, balance: balanceByDate.get(s.date) ?? null }));
  const listed = new Set(rows.map((r) => r.date));

  for (const h of holidays) {
    if (h.isWorkingDay || h.date > today || !inMonth(h.date) || listed.has(h.date)) continue;
    rows.push({ kind: "holiday", date: h.date, data: h });
    listed.add(h.date);
  }
  for (const d of perDay) {
    if (d.flexDelta < 0 && !listed.has(d.date)) rows.push({ kind: "missing", date: d.date, balance: d });
  }

  return rows.sort((a, b) => b.date.localeCompare(a.date));
}
