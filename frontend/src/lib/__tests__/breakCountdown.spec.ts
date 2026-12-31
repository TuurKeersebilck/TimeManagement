import { describe, expect, it } from "vitest";
import { breakSecondsRemaining } from "../breakCountdown";

const remaining = (minutesOnBreak: number, offsetMinutes = 0, completedMinutes = 0) =>
  breakSecondsRemaining({
    minimumMinutes: 30,
    completedSeconds: completedMinutes * 60,
    elapsedSeconds: minutesOnBreak * 60,
    offsetMinutes,
  });

describe("breakSecondsRemaining", () => {
  it("counts down to the minimum and stops at zero", () => {
    expect(remaining(0)).toBe(30 * 60);
    expect(remaining(29.5)).toBe(30);
    expect(remaining(30)).toBe(0);
    expect(remaining(45)).toBe(0);
  });

  it("waits longer when the end is recorded earlier, like the server's check", () => {
    // At 12:30 a break from 12:00 may end now, but not as "12:28": the server refuses 28 minutes.
    expect(remaining(30, -2)).toBe(2 * 60);
    expect(remaining(32, -2)).toBe(0);
  });

  it("doesn't let a later recorded time shorten the break", () => {
    expect(remaining(25, 5)).toBe(5 * 60);
  });

  it("counts breaks already finished today", () => {
    expect(remaining(0, 0, 30)).toBe(0);
    expect(remaining(5, 0, 20)).toBe(5 * 60);
    // Even a full earlier break leaves nothing to wait for when backdating.
    expect(remaining(1, -1, 30)).toBe(0);
  });
});
