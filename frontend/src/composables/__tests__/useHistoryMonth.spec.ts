import { beforeEach, describe, expect, it, vi } from "vitest";
import { ref } from "vue";

const getOvertime = vi.hoisted(() => vi.fn());
const getHolidays = vi.hoisted(() => vi.fn());
vi.mock("@/services/workSessionService", () => ({ workSessionService: { getOvertime } }));
vi.mock("@/services/holidayService", () => ({ holidayService: { getHolidays } }));

import { useHistoryMonth } from "../useHistoryMonth";

const balanceOf = (year: number, month: number) => ({ year, month, runningBalanceHours: month, perDay: [], adjustments: [] });

beforeEach(() => {
  vi.clearAllMocks();
  getOvertime.mockImplementation(async (year: number, month: number) => balanceOf(year, month));
  getHolidays.mockImplementation(async (year: number) => [{ date: `${year}-12-25` }]);
});

describe("useHistoryMonth", () => {
  it("goes back over a new year, with the holidays of that year", async () => {
    const m = useHistoryMonth(ref("2027-01-01"), ref("2026-11-20"));
    await m.load();
    expect(getOvertime).toHaveBeenLastCalledWith(2027, 1);

    await m.previous();

    expect(m.month.value).toBe("2026-12");
    expect(getOvertime).toHaveBeenLastCalledWith(2026, 12);
    expect(m.holidays.value).toEqual([{ date: "2026-12-25" }]);
    await m.next();
    expect(m.month.value).toBe("2027-01");
  });

  it("stays between the first month with hours and this month", async () => {
    const firstDay = ref<string | null>(null);
    const m = useHistoryMonth(ref("2027-01-01"), firstDay);
    expect([m.hasPrevious.value, m.hasNext.value]).toEqual([false, false]);

    firstDay.value = "2026-12-31";
    expect(m.hasPrevious.value).toBe(true);
    await m.previous();
    expect([m.hasPrevious.value, m.hasNext.value]).toEqual([false, true]);
  });

  it("never shows the balance of one month under another", async () => {
    const m = useHistoryMonth(ref("2027-01-01"), ref("2026-01-01"));
    await m.load();
    let answerDecember!: (value: unknown) => void;
    getOvertime.mockReturnValueOnce(new Promise((resolve) => (answerDecember = resolve)));

    const december = m.previous();
    expect(m.balance.value).toBeNull(); // January is gone at once
    await vi.waitFor(() => expect(getOvertime).toHaveBeenLastCalledWith(2026, 12)); // now December is under way
    await m.previous();
    expect(m.balance.value?.month).toBe(11);

    answerDecember(balanceOf(2026, 12));
    await december;
    expect(m.balance.value?.month).toBe(11);
    expect(m.loading.value).toBe(false);
  });

  it("asks for the balance after the holidays it depends on, and does without them if need be", async () => {
    const m = useHistoryMonth(ref("2027-01-01"), ref("2026-01-01"));
    let answerHolidays!: (value: unknown) => void;
    getHolidays.mockReturnValueOnce(new Promise((resolve) => (answerHolidays = resolve)));
    const loaded = m.load();
    await Promise.resolve();
    expect(getOvertime).not.toHaveBeenCalled();
    answerHolidays([]);
    await loaded;
    expect(m.balance.value?.month).toBe(1);

    getHolidays.mockRejectedValueOnce(new Error("offline"));
    await m.previous();
    expect([m.failed.value, m.balance.value?.month, m.holidays.value]).toEqual([false, 12, []]);
  });

  it("says when a month couldn't be loaded, and can try again", async () => {
    const m = useHistoryMonth(ref("2027-01-01"), ref("2026-01-01"));
    getOvertime.mockRejectedValueOnce(new Error("offline"));
    await m.previous();
    expect([m.failed.value, m.balance.value]).toEqual([true, null]);

    await m.load();
    expect([m.failed.value, m.balance.value?.month]).toEqual([false, 12]);
  });
});
