import { Chart } from "chart.js";
import { describe, expect, it } from "vitest";
import "../WeeklyHoursChart.vue";

describe("WeeklyHoursChart", () => {
  it("registers what a bar chart with a target line needs", () => {
    // Chart.js throws while drawing when one is missing, which leaves the card empty.
    expect(() => Chart.registry.getController("line")).not.toThrow();
    expect(() => Chart.registry.getController("bar")).not.toThrow();
  });
});
