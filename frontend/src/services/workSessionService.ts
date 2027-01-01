import api from "./api";
import type { DayOfWeek, WorkdayTargetDto } from "./holidayService";

// ── Enums ──────────────────────────────────────────────────────────────────────

export type WorkSessionStatus = "Open" | "Closed" | "Invalidated";

// ── Response DTOs ──────────────────────────────────────────────────────────────

export interface BreakRecordDto {
  id: number;
  breakStart: string; // UTC ISO
  breakStartServerStamp: string;
  breakEnd: string | null;
  breakEndServerStamp: string | null;
}

export interface WorkSessionDto {
  id: number;
  date: string; // "yyyy-MM-dd"
  clockIn: string; // UTC ISO
  clockInServerStamp: string;
  clockOut: string | null;
  clockOutServerStamp: string | null;
  status: WorkSessionStatus;
  breaks: BreakRecordDto[];
}

export interface WorkDayDto {
  date: string;
  workedFromHome: boolean;
  description: string | null;
}

export interface TodayStatusDto {
  openSession: WorkSessionDto | null;
  closedSessions: WorkSessionDto[];
  workDay: WorkDayDto | null;
}


export interface WorkDaySummaryDto {
  date: string; // "yyyy-MM-dd"
  totalWorkedHours: number;
  hasOpenSession: boolean;
  workDay: WorkDayDto | null;
  sessions: WorkSessionDto[];
  vacationAmount: number | null;
  vacationTypeName: string | null;
}

export interface WorkScheduleDto {
  workdayTargets: WorkdayTargetDto[];
  minimumBreakMinutes: number | null;
  dailyOvertimeAllowanceHours: number | null;
  weeklyOvertimeAllowanceHours: number | null;
  defaultWfhWeekdays: DayOfWeek[];
}

// ── Overtime ───────────────────────────────────────────────────────────────────

export interface PerDayOvertimeDto {
  date: string;
  workedHours: number;
  targetHours: number;
  flexDelta: number;
  breakAutoDeductedMinutes: number | null;
  /** Today: a shortfall isn't counted until the day is over, so flexDelta is never negative. */
  isProvisional: boolean;
}

export interface OvertimeResultDto {
  year: number;
  month: number;
  perDay: PerDayOvertimeDto[];
  runningBalanceHours: number;
  /** Manual corrections and settlement carry-overs that are part of the balance. */
  adjustments: Array<{ date: string; hours: number; reason: string }>;
  /** The balance the month was settled with, or null while it isn't confirmed. */
  settledBalanceHours: number | null;
  complianceFlags: Array<{
    date: string;
    type: "DailyOvertime" | "WeeklyOvertime";
    hoursWorked: number;
    threshold: number;
  }>;
}

// ── Request payloads ──────────────────────────────────────────────────────────

export type ClockAction = "ClockIn" | "ClockOut" | "BreakStart" | "BreakEnd";

export interface ClockInPayload {
  recordedAt?: string; // UTC ISO — optional, server falls back to its own stamp
  workedFromHome?: boolean;
}

export interface ClockOutPayload {
  recordedAt?: string;
  description?: string;
}

export interface StartBreakPayload {
  recordedAt?: string;
}

export interface EndBreakPayload {
  recordedAt?: string;
}

export interface UpdateWorkDayPayload {
  description?: string;
  workedFromHome?: boolean;
}

// ── Service ──────────────────────────────────────────────────────────────────

function recordedAt(offsetMinutes = 0): string {
  const d = new Date();
  d.setMinutes(d.getMinutes() + offsetMinutes);
  d.setSeconds(0);
  d.setMilliseconds(0);
  return d.toISOString();
}

export const workSessionService = {
  clockIn(offsetMinutes = 0, workedFromHome = false): Promise<WorkSessionDto> {
    const payload: ClockInPayload = {
      recordedAt: recordedAt(offsetMinutes),
      workedFromHome,
    };
    return api.post("/worksessions/clock-in", payload).then((r) => r.data);
  },

  clockOut(offsetMinutes = 0, description?: string): Promise<WorkSessionDto> {
    const payload: ClockOutPayload = {
      recordedAt: recordedAt(offsetMinutes),
      description: description?.trim() || undefined,
    };
    return api.post("/worksessions/clock-out", payload).then((r) => r.data);
  },

  startBreak(offsetMinutes = 0): Promise<BreakRecordDto> {
    const payload: StartBreakPayload = { recordedAt: recordedAt(offsetMinutes) };
    return api.post("/worksessions/break/start", payload).then((r) => r.data);
  },

  endBreak(offsetMinutes = 0): Promise<BreakRecordDto> {
    const payload: EndBreakPayload = { recordedAt: recordedAt(offsetMinutes) };
    return api.post("/worksessions/break/end", payload).then((r) => r.data);
  },

  /** Reverts the most recent clock action if it is `action` and was taken in the last minute or two. */
  undo(action: ClockAction): Promise<void> {
    return api.post("/worksessions/undo", { action }).then(() => undefined);
  },

  getToday(): Promise<TodayStatusDto> {
    return api.get("/worksessions/today").then((r) => r.data);
  },

getSummaries(dateFrom?: string, dateTo?: string): Promise<WorkDaySummaryDto[]> {
    return api
      .get("/worksessions/summaries", { params: { dateFrom, dateTo } })
      .then((r) => r.data);
  },

  getMySchedule(): Promise<WorkScheduleDto> {
    return api.get("/worksessions/my-schedule").then((r) => r.data);
  },

  setDefaultWfhWeekdays(weekdays: DayOfWeek[]): Promise<void> {
    return api.put("/worksessions/default-wfh-weekdays", { weekdays }).then(() => undefined);
  },

  getOvertime(year?: number, month?: number): Promise<OvertimeResultDto> {
    const now = new Date();
    return api
      .get("/worksessions/overtime", {
        params: { year: year ?? now.getFullYear(), month: month ?? now.getMonth() + 1 },
      })
      .then((r) => r.data);
  },

  updateDay(date: string, payload: UpdateWorkDayPayload): Promise<WorkDayDto> {
    return api.patch(`/worksessions/${date}`, payload).then((r) => r.data);
  },
};
