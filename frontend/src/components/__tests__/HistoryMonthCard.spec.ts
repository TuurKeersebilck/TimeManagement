import { describe, expect, it } from "vitest";
import { mount } from "@vue/test-utils";
import HistoryMonthCard from "../HistoryMonthCard.vue";
import type { OvertimeResultDto } from "@/services/workSessionService";

const render = (balance: Partial<OvertimeResultDto> | null, over = {}) =>
  mount(HistoryMonthCard, {
    props: {
      label: "December 2026",
      balance: balance && ({ perDay: [], adjustments: [], settledBalanceHours: null, ...balance } as unknown as OvertimeResultDto),
      loading: false,
      failed: false,
      hasPrevious: true,
      hasNext: true,
      ...over,
    },
  });

describe("HistoryMonthCard", () => {
  it("explains a balance that isn't just the days", () => {
    const text = render({
      runningBalanceHours: 3.25,
      perDay: [{ flexDelta: 6 }, { flexDelta: -0.75 }] as OvertimeResultDto["perDay"],
      adjustments: [{ date: "2026-12-15", hours: -2, reason: "Training counted twice" }],
    }).text();

    expect(text).toContain("+3h15m");
    expect(text).toMatch(/All days together\s*\+5h15m/);
    expect(text).toMatch(/Training counted twice\s*-2h00m/);
  });

  it("adds the days up to the minute", () => {
    // 20 days of 10 minutes: 3h20m, while 20 x 0.17h would be 3h24m
    const perDay = Array.from({ length: 20 }, () => ({ flexDelta: 0.17 })) as OvertimeResultDto["perDay"];
    const text = render({ runningBalanceHours: 4.33, perDay, adjustments: [{ date: "2026-12-15", hours: 1, reason: "Training" }] }).text();

    expect(text).toMatch(/All days together\s*\+3h20m/);
    expect(text).toContain("+4h20m");
  });

  it("shows corrections that add up, also when each has part of a minute", () => {
    // 0.04h is 2.4 minutes: three of them are 7 minutes, not 3 x 2
    const adjustments = ["a", "b", "c"].map((reason) => ({ date: "2026-12-15", hours: 0.04, reason }));
    const text = render({ runningBalanceHours: 0.12, adjustments }).text();

    expect(text).toMatch(/a\s*\+0h02m.*b\s*\+0h03m.*c\s*\+0h02m/s);
    expect(text).toMatch(/Balance:\s*\+0h07m/);
  });

  it("shows what a month was settled with, and why it can differ", () => {
    expect(render({ runningBalanceHours: 2, settledBalanceHours: null }).text()).not.toContain("Settled");
    expect(render({ runningBalanceHours: 2, settledBalanceHours: 2 }).text()).toMatch(/Settled with a balance of \+2h00m\.$/);
    expect(render({ runningBalanceHours: 2.5, settledBalanceHours: 2 }).text()).toMatch(/\+2h00m\.\s*The balance above/);
  });

  it("offers to try again when the month couldn't be loaded", async () => {
    const wrapper = render(null, { failed: true });
    expect(wrapper.text()).not.toContain("Balance");
    await wrapper.findAll("button").find((b) => b.text() === "Try again")!.trigger("click");
    expect(wrapper.emitted("retry")).toHaveLength(1);
  });
});
