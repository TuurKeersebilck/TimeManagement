/**
 * Seconds until the running break can end, given the day's minimum break. The server checks the
 * time that gets recorded, so ending "2 minutes ago" needs the break to run 2 minutes longer.
 * Recording a later time doesn't shorten the wait: the break has to be taken, not only entered.
 */
export function breakSecondsRemaining(input: {
  minimumMinutes: number;
  /** Breaks already finished today: the minimum is a daily total. */
  completedSeconds: number;
  /** How long the running break has lasted. */
  elapsedSeconds: number;
  /** The clock adjuster, -5 to 5. */
  offsetMinutes: number;
}): number {
  const recordedSeconds = input.elapsedSeconds + Math.min(0, input.offsetMinutes) * 60;
  return Math.max(0, input.minimumMinutes * 60 - input.completedSeconds - recordedSeconds);
}
