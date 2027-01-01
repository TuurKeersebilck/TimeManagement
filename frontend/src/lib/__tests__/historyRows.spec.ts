import { describe, expect, it } from "vitest";
import { buildHistoryRows } from "../historyRows";
import type { PerDayOvertimeDto, WorkDaySummaryDto } from "@/services/workSessionService";
import type { PublicHoliday } from "@/services/holidayService";

const worked = (date: string) => ({ date, totalWorkedHours: 8, sessions: [] }) as unknown as WorkDaySummaryDto;
const holiday = (date: string, isWorkingDay = false) => ({ date, name: "Holiday", isWorkingDay }) as PublicHoliday;
const day = (date: string, flexDelta: number): PerDayOvertimeDto => ({
  date,
  workedHours: 8 + flexDelta,
  targetHours: 8,
  flexDelta,
  breakAutoDeductedMinutes: null,
  isProvisional: false,
});

describe("buildHistoryRows", () => {
  it("shows one month, newest first, with what each day counts for", () => {
    const rows = buildHistoryRows(
      "2026-12",
      "2027-01-01",
      [worked("2027-01-01"), worked("2026-12-01"), worked("2026-12-02"), worked("2026-11-30")],
      [],
      [day("2026-12-01", 0.5), day("2026-12-02", -1)]
    );

    expect(rows.map((r) => [r.date, r.kind])).toEqual([["2026-12-02", "summary"], ["2026-12-01", "summary"]]);
    expect(rows.map((r) => r.kind === "summary" && r.balance?.flexDelta)).toEqual([-1, 0.5]);
  });

  it("adds working days without hours, so the days add up to the balance", () => {
    const perDay = [day("2026-12-01", 0.5), day("2026-12-02", -8), day("2026-12-05", 0)];
    const rows = buildHistoryRows("2026-12", "2026-12-31", [worked("2026-12-01")], [], perDay);

    expect(rows.map((r) => [r.date, r.kind])).toEqual([["2026-12-02", "missing"], ["2026-12-01", "summary"]]);
    const shown = rows.reduce((sum, r) => sum + (r.kind === "holiday" ? 0 : (r.balance?.flexDelta ?? 0)), 0);
    expect(shown).toBe(perDay.reduce((sum, d) => sum + d.flexDelta, 0));
  });

  it("lists holidays of that month once, and not before they are there", () => {
    const rows = buildHistoryRows(
      "2026-12",
      "2026-12-25",
      [worked("2026-12-08")],
      [holiday("2026-11-11"), holiday("2026-12-08"), holiday("2026-12-24", true), holiday("2026-12-25"), holiday("2026-12-26")],
      []
    );

    expect(rows.map((r) => [r.date, r.kind])).toEqual([["2026-12-25", "holiday"], ["2026-12-08", "summary"]]);
  });
});
