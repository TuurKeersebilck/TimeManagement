import { describe, expect, it } from "vitest";
import { buildMonthGrid, isWeekendDate, startOfMonth, startOfWeek, toLocalDateStr, weekdayIndex } from "../dates";

describe("dates", () => {
  it("formats the local date, also right after midnight", () => {
    expect(toLocalDateStr(new Date(2026, 0, 5, 0, 10))).toBe("2026-01-05");
    expect(toLocalDateStr(new Date(2026, 11, 31, 23, 59))).toBe("2026-12-31");
  });

  it("counts weekdays from Monday", () => {
    expect(weekdayIndex(new Date(2026, 2, 2))).toBe(0); // Monday
    expect(weekdayIndex(new Date(2026, 2, 8))).toBe(6); // Sunday
  });

  it("knows the weekend", () => {
    const week = ["2026-03-06", "2026-03-07", "2026-03-08", "2026-03-09"]; // Friday to Monday
    expect(week.map(isWeekendDate)).toEqual([false, true, true, false]);
  });

  it("finds the Monday, across a month, a year and the clock change", () => {
    expect(toLocalDateStr(startOfWeek(new Date(2026, 2, 8, 23, 0)))).toBe("2026-03-02");
    expect(toLocalDateStr(startOfWeek(new Date(2026, 2, 2)))).toBe("2026-03-02");
    expect(toLocalDateStr(startOfWeek(new Date(2027, 0, 1)))).toBe("2026-12-28");
    expect(toLocalDateStr(startOfWeek(new Date(2026, 2, 29, 12)))).toBe("2026-03-23");
    expect(toLocalDateStr(startOfMonth(new Date(2026, 1, 28)))).toBe("2026-02-01");
  });

  it("builds six full weeks around the month", () => {
    const grid = buildMonthGrid(2026, 2, new Date(2026, 2, 17, 15)); // March starts on a Sunday
    expect(grid).toHaveLength(42);
    expect([grid[0].iso, grid[6].iso, grid[41].iso]).toEqual(["2026-02-23", "2026-03-01", "2026-04-05"]);
    expect(grid.filter((d) => d.isCurrentMonth)).toHaveLength(31);
    expect(grid.filter((d) => d.isToday).map((d) => d.iso)).toEqual(["2026-03-17"]);
    expect(grid.slice(0, 7).map((d) => d.isWeekend)).toEqual([false, false, false, false, false, true, true]);
  });

  it("marks today only in its own month", () => {
    const april = buildMonthGrid(2026, 3, new Date(2026, 2, 31));
    expect(april[1].iso).toBe("2026-03-31");
    expect(april.some((d) => d.isToday)).toBe(false);
  });
});
