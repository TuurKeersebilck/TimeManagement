<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted, watch } from "vue";
import {
  workSessionService,
  type TodayStatusDto,
  type WorkDaySummaryDto,
  type WorkScheduleDto,
  type OvertimeResultDto,
  type WorkSessionDto,
  type BreakRecordDto,
  type ClockAction,
} from "@/services/workSessionService";
import {
  adjustmentRequestService,
  type AdjustmentRequest,
} from "@/services/adjustmentRequestService";
import { vacationService, type VacationDay } from "@/services/vacationService";
import { holidayService, type PublicHoliday, type DayOfWeek } from "@/services/holidayService";
import { isWeekendDate, startOfWeek, toLocalDateStr, weekdayIndex } from "@/lib/dates";
import { getCodedError } from "@/utils/apiError";
import { useClockEventsStore } from "@/composables/useClockEventsStore";
import { useAppToast } from "@/composables/useAppToast";
import { extractApiError } from "@/utils/apiError";
import { breakDeductionLabel, formatDuration, formatSignedDuration } from "@/lib/hours";
import DaySessionsEditor from "@/components/DaySessionsEditor.vue";
import {
  emptySession,
  toSnapshot,
  toTimeString,
  validateDaySessions,
  type EditableSession,
} from "@/lib/daySessions";
import { breakSecondsRemaining } from "@/lib/breakCountdown";
import { buildHistoryRows } from "@/lib/historyRows";
import { useHistoryMonth } from "@/composables/useHistoryMonth";
import HistoryMonthCard from "@/components/HistoryMonthCard.vue";
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogFooter,
} from "@/components/ui/dialog";
import { Tabs, TabsList, TabsTrigger, TabsContent } from "@/components/ui/tabs";
import { Switch } from "@/components/ui/switch";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Table,
  TableBody,
  TableCell,
  TableEmpty,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import {
  ClockIcon,
  Loader2Icon,
  CheckCircleIcon,
  CheckIcon,
  SendIcon,
  MinusIcon,
  PlusIcon,
  PencilIcon,
  HomeIcon,
  BuildingIcon,
  CoffeeIcon,
  PlaneIcon,
  SunIcon,
  TimerIcon,
  StarIcon,
  CalendarDaysIcon,
  TrendingUpIcon,
  TrendingDownIcon,
  InfoIcon,
} from "lucide-vue-next";

const toast = useAppToast();
const { clearCache: clearSummariesCache } = useClockEventsStore();

// ─── State ────────────────────────────────────────────────────────────────────

// Live clock
const now = ref(new Date());
// Follows the clock, but only triggers what depends on it when the day changes.
const todayStr = computed(() => toLocalDateStr(now.value));
const weekStart = computed(() => startOfWeek(new Date(todayStr.value + "T00:00:00")));
let clockInterval: ReturnType<typeof setInterval> | null = null;

const schedule = ref<WorkScheduleDto | null>(null);
const today = ref<TodayStatusDto | null>(null);
const summaries = ref<WorkDaySummaryDto[]>([]);
const overtime = ref<OvertimeResultDto | null>(null);
const loadingToday = ref(false);
const loadingSummaries = ref(false);
const acting = ref<"clockIn" | "clockOut" | "startBreak" | "endBreak" | "undo" | null>(null);

const minuteOffset = ref(0);
const description = ref("");
const wfh = ref(false);
const todayVacation = ref<VacationDay | null>(null);
const holidays = ref<PublicHoliday[]>([]);
const weekVacations = ref<VacationDay[]>([]);

// Adjustment request dialog
const showAdjustDialog = ref(false);
const adjForm = ref(emptyAdjForm());
const adjSubmitting = ref(false);
const pendingRequests = ref<AdjustmentRequest[]>([]);

// Inline edit state for history tab
const editingDate = ref<string | null>(null);
const editingDescription = ref("");
const savingDate = ref<string | null>(null);

// ─── Derived clock state ──────────────────────────────────────────────────────

const isClockedIn = computed(() => today.value?.openSession != null);
const isOnBreak = computed(() => {
  const open = today.value?.openSession;
  return open != null && open.breaks.some((b) => b.breakEnd == null);
});
const openBreak = computed(() =>
  today.value?.openSession?.breaks.find((b) => b.breakEnd == null) ?? null
);

const todayWorkedSeconds = computed(() => {
  const status = today.value;
  if (!status) return 0;
  let total = 0;

  // Add up all closed sessions
  for (const s of status.closedSessions) {
    if (!s.clockOut) continue;
    const raw =
      (new Date(s.clockOut).getTime() - new Date(s.clockIn).getTime()) / 1000;
    const breakSecs = s.breaks
      .filter((b) => b.breakEnd)
      .reduce(
        (sum, b) =>
          sum + (new Date(b.breakEnd!).getTime() - new Date(b.breakStart).getTime()) / 1000,
        0
      );
    total += raw - breakSecs;
  }

  // Add open session (live, excluding ongoing break)
  const open = status.openSession;
  if (open) {
    const raw =
      (now.value.getTime() - new Date(open.clockIn).getTime()) / 1000;
    const closedBreakSecs = open.breaks
      .filter((b) => b.breakEnd)
      .reduce(
        (sum, b) =>
          sum + (new Date(b.breakEnd!).getTime() - new Date(b.breakStart).getTime()) / 1000,
        0
      );
    // Ongoing break time is excluded
    const ongoingBreakSecs = openBreak.value
      ? (now.value.getTime() - new Date(openBreak.value.breakStart).getTime()) / 1000
      : 0;
    total += Math.max(0, raw - closedBreakSecs - ongoingBreakSecs);
  }

  return total;
});

// Derived from the overtime endpoint's per-day resolved target (EffectiveTargetService
// on the backend) rather than the raw schedule, so weekend/holiday/leave-fraction
// adjustments match what the real flex-balance calculation uses.
const todayTargetHours = computed<number>(() => {
  return overtime.value?.perDay.find((p) => p.date === todayStr.value)?.targetHours ?? 0;
});

const todayFlexSeconds = computed(() => todayWorkedSeconds.value - todayTargetHours.value * 3600);

// Today's shortfall isn't held against the balance until the day is over, so while it lasts
// it reads as time still to go rather than as a deficit.
const todayRemainingSeconds = computed(() => Math.max(0, -todayFlexSeconds.value));

const monthlyFlexHours = computed(() => overtime.value?.runningBalanceHours ?? null);

// ─── Week / month summary (from DashboardView) ────────────────────────────────

const isWeekend = computed(() => {
  return weekdayIndex(new Date(todayStr.value + "T00:00:00")) >= 5;
});

const todayHoliday = computed(() => {
  return holidays.value.find((h) => h.date === todayStr.value && !h.isWorkingDay) ?? null;
});

const totalHoursThisWeek = computed(() => {
  const weekStartStr = toLocalDateStr(weekStart.value);

  return summaries.value
    .filter((s) => s.date >= weekStartStr)
    .reduce((sum, s) => sum + s.totalWorkedHours, 0);
});

const totalHoursThisMonth = computed(() => {
  const monthStartStr = `${todayStr.value.slice(0, 7)}-01`;

  return summaries.value
    .filter((s) => s.date >= monthStartStr)
    .reduce((sum, s) => sum + s.totalWorkedHours, 0);
});

// Indexed by JS Date#getDay() (0 = Sunday … 6 = Saturday), matching the backend DayOfWeek enum.
const ALL_DAY_NAMES: DayOfWeek[] =
  ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

// Resolves each day of the current week against the overtime endpoint's per-day target
// (holiday/vacation-adjusted) rather than the raw schedule, so a vacation day or public
// holiday already taken this week correctly lowers the weekly target. The overtime endpoint
// caps at today, so later-in-the-week days it hasn't resolved yet are computed the same way
// client-side (raw weekday hours reduced by any already-booked vacation/holiday for that date),
// mirroring OvertimeCalculationService.GetEffectiveTarget on the backend.
const weeklyTarget = computed<number | null>(() => {
  if (!schedule.value) return null;

  let total = 0;
  for (let i = 0; i < 7; i++) {
    const d = new Date(weekStart.value);
    d.setDate(weekStart.value.getDate() + i);
    const dateStr = toLocalDateStr(d);

    const resolved = overtime.value?.perDay.find((p) => p.date === dateStr);
    if (resolved) {
      total += resolved.targetHours;
      continue;
    }

    const holiday = holidays.value.find((h) => h.date === dateStr);
    if (holiday && !holiday.isWorkingDay) continue;

    const dayName = ALL_DAY_NAMES[d.getDay()];
    const rawHours = schedule.value.workdayTargets.find((t) => t.dayOfWeek === dayName)?.hours ?? 0;
    const leaveFraction = Math.min(
      1,
      weekVacations.value.filter((v) => v.date === dateStr).reduce((sum, v) => sum + v.amount, 0)
    );
    total += rawHours * (1 - leaveFraction);
  }

  return total > 0 ? total : null;
});

const weeklyProgress = computed(() =>
  weeklyTarget.value ? Math.min((totalHoursThisWeek.value / weeklyTarget.value) * 100, 100) : null
);

// Minimum break enforcement
const breakElapsedSeconds = computed<number>(() => {
  if (!isOnBreak.value || !openBreak.value) return 0;
  return Math.max(0, (now.value.getTime() - new Date(openBreak.value.breakStart).getTime()) / 1_000);
});

// Breaks already finished today count toward the minimum: it's a daily total, not per break.
const completedBreakSecondsToday = computed<number>(() => {
  const status = today.value;
  if (!status) return 0;
  // Same day as the server counts: the open session's date (closed sessions are loaded by UTC date).
  const date = status.openSession?.date;
  const sessions = [...status.closedSessions.filter((s) => s.date === date), ...(status.openSession ? [status.openSession] : [])];
  return sessions
    .flatMap((s) => s.breaks)
    .filter((b) => b.breakEnd)
    .reduce(
      (sum, b) => sum + (new Date(b.breakEnd!).getTime() - new Date(b.breakStart).getTime()) / 1_000,
      0
    );
});

const breakRemainingSeconds = computed<number | null>(() => {
  // Same rule as the server: no minimum in the weekend or on a half day of leave
  const date = today.value?.openSession?.date;
  const noMinimum = isHalfDayVacation.value || (!!date && isWeekendDate(date));
  const minimum = noMinimum ? null : schedule.value?.minimumBreakMinutes;
  if (!minimum || !isOnBreak.value) return null;
  return breakSecondsRemaining({
    minimumMinutes: minimum,
    completedSeconds: completedBreakSecondsToday.value,
    elapsedSeconds: breakElapsedSeconds.value,
    offsetMinutes: minuteOffset.value,
  });
});

const breakMinimumReached = computed(() => {
  if (schedule.value === null) return false;
  return breakRemainingSeconds.value === null || breakRemainingSeconds.value <= 0;
});

function formatMmSs(totalSeconds: number): string {
  const s = Math.ceil(totalSeconds);
  const m = Math.floor(s / 60);
  const sec = s % 60;
  return `${m}:${String(sec).padStart(2, "0")}`;
}

function formatElapsedBreak(totalSeconds: number): string {
  const s = Math.floor(totalSeconds);
  const m = Math.floor(s / 60);
  const sec = s % 60;
  return `${String(m).padStart(2, "0")}:${String(sec).padStart(2, "0")}`;
}

// Half-day vacation disables breaks
const isHalfDayVacation = computed(() => todayVacation.value?.amount === 0.5);
const isFullDayVacation = computed(() => todayVacation.value?.amount === 1.0);

const canClockIn = computed(() => !isClockedIn.value && !isFullDayVacation.value);
const canClockOut = computed(() => isClockedIn.value && !isOnBreak.value);
const canStartBreak = computed(() => isClockedIn.value && !isOnBreak.value && !isHalfDayVacation.value);
const canEndBreak = computed(() => isOnBreak.value && breakMinimumReached.value);

// ─── History helpers ──────────────────────────────────────────────────────────

const firstDay = computed(() =>
  summaries.value.reduce<string | null>((first, s) => (!first || s.date < first ? s.date : first), null)
);
const historyMonth = useHistoryMonth(todayStr, firstDay);
const {
  label: historyLabel,
  balance: historyBalance,
  loading: loadingHistory,
  failed: historyFailed,
  hasNext: historyHasNext,
  hasPrevious: historyHasPrevious,
} = historyMonth;

const historyRows = computed(() =>
  buildHistoryRows(
    historyMonth.month.value,
    todayStr.value,
    summaries.value,
    historyMonth.holidays.value,
    historyBalance.value?.perDay ?? []
  )
);

// ─── Helpers ──────────────────────────────────────────────────────────────────

function formatUtc(t: string | null | undefined): string {
  if (!t) return "—";
  const d = new Date(t);
  return `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

function formatDate(s: string): string {
  return new Date(s + "T00:00:00").toLocaleDateString(undefined, {
    weekday: "short",
    month: "short",
    day: "numeric",
  });
}



function sessionTimeline(session: WorkSessionDto): string {
  const ci = formatUtc(session.clockIn);
  const co = session.clockOut ? formatUtc(session.clockOut) : "…";
  const breaks = session.breaks
    .map((b) => ` ☕ ${formatUtc(b.breakStart)}–${b.breakEnd ? formatUtc(b.breakEnd) : "…"}`)
    .join("");
  return `${ci} → ${co}${breaks}`;
}

const selectedTime = computed(() => {
  const d = new Date(now.value);
  d.setMinutes(d.getMinutes() + minuteOffset.value);
  return `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
});

const offsetLabel = computed(() => {
  if (minuteOffset.value === 0) return "now";
  return minuteOffset.value > 0 ? `+${minuteOffset.value} min` : `${minuteOffset.value} min`;
});

function adjustMinutes(delta: number) {
  minuteOffset.value = Math.max(-5, Math.min(5, minuteOffset.value + delta));
}

function emptyAdjForm() {
  return {
    date: todayStr.value,
    sessions: [emptySession()] as EditableSession[],
    reason: "",
  };
}

const adjPrefilling = ref(false);

async function prefillSessions(date: string) {
  adjPrefilling.value = true;
  try {
    const data = await workSessionService.getSummaries(date, date);
    const closed = data[0]?.sessions.filter((s) => s.status === "Closed") ?? [];
    if (closed.length) {
      adjForm.value.sessions = closed.map((s) => ({
        workSessionId: s.id,
        note: "prefilled",
        clockIn: toTimeString(s.clockIn),
        clockOut: toTimeString(s.clockOut ?? ""),
        breaks: (s.breaks as BreakRecordDto[])
          .filter((b) => b.breakEnd !== null)
          .map((b) => ({
            breakRecordId: b.id,
            breakStart: toTimeString(b.breakStart),
            breakEnd: toTimeString(b.breakEnd!),
          })),
      }));
    } else {
      adjForm.value.sessions = [emptySession()];
    }
  } catch {
    adjForm.value.sessions = [emptySession()];
  } finally {
    adjPrefilling.value = false;
  }
}

async function openAdjustDialog() {
  adjForm.value = emptyAdjForm();
  showAdjustDialog.value = true;
  await Promise.all([prefillSessions(adjForm.value.date), loadPendingRequests()]);
}

const pendingRequestsByDate = computed(() => {
  const map = new Map<string, AdjustmentRequest>();
  for (const r of pendingRequests.value) map.set(r.date, r);
  return map;
});

function pendingRequestForDate(date: string): AdjustmentRequest | undefined {
  return pendingRequestsByDate.value.get(date);
}

const pendingForSelectedDate = computed(() => pendingRequestForDate(adjForm.value.date));

async function loadPendingRequests() {
  try {
    const all = await adjustmentRequestService.getMine();
    pendingRequests.value = all.filter((r) => r.status === "Pending");
  } catch {
    // Non-critical
  }
}

watch(
  () => adjForm.value.date,
  async (newDate) => {
    if (showAdjustDialog.value && newDate) await prefillSessions(newDate);
  }
);

// ─── Clock actions ────────────────────────────────────────────────────────────

async function handleClockIn() {
  acting.value = "clockIn";
  // Clock-in overwrites the day's WFH flag; an undo puts back what was planned before.
  const plannedDay = today.value?.workDay;
  const plannedWfh =
    plannedDay && plannedDay.date === todayStr.value
      ? { date: plannedDay.date, workedFromHome: plannedDay.workedFromHome }
      : null;
  try {
    await workSessionService.clockIn(minuteOffset.value, wfh.value);
    await refreshAll();
    minuteOffset.value = 0;
    toast.successWithUndo("Clocked in", () => handleUndo("ClockIn", plannedWfh));
  } catch (err) {
    toast.error(extractApiError(err, "Failed to clock in"));
  } finally {
    acting.value = null;
  }
}

async function handleClockOut() {
  acting.value = "clockOut";
  try {
    // An unsaved edit goes first: clock-out skips an empty description, which would otherwise
    // keep an earlier draft the employee just cleared.
    await saveDescriptionDraft();
    await workSessionService.clockOut(minuteOffset.value, description.value);
    await refreshAll();
    minuteOffset.value = 0;
    description.value = "";
    descriptionStatus.value = "idle";
    resetWfh();
    toast.successWithUndo("Clocked out", () => handleUndo("ClockOut"));
  } catch (err) {
    toast.error(extractApiError(err, "Failed to clock out"));
  } finally {
    acting.value = null;
  }
}

async function handleStartBreak() {
  acting.value = "startBreak";
  try {
    await workSessionService.startBreak(minuteOffset.value);
    await refreshToday();
    minuteOffset.value = 0;
    toast.successWithUndo("Break started", () => handleUndo("BreakStart"));
  } catch (err) {
    toast.error(extractApiError(err, "Failed to start break"));
  } finally {
    acting.value = null;
  }
}

async function handleEndBreak() {
  acting.value = "endBreak";
  try {
    await workSessionService.endBreak(minuteOffset.value);
    await refreshToday();
    minuteOffset.value = 0;
    toast.successWithUndo("Break ended", () => handleUndo("BreakEnd"));
  } catch (err: unknown) {
    const tooShort = getCodedError<{ elapsedMinutes: number; requiredMinutes: number }>(err, "BREAK_TOO_SHORT");
    if (tooShort) {
      toast.error(
        `Minimum break not reached: ${tooShort.elapsedMinutes} / ${tooShort.requiredMinutes} min taken today`
      );
    } else {
      toast.error(extractApiError(err, "Failed to end break"));
    }
  } finally {
    acting.value = null;
  }
}

async function handleUndo(
  action: ClockAction,
  plannedWfh: { date: string; workedFromHome: boolean } | null = null
) {
  // The toast closes on click, so say why nothing happened instead of dropping it silently.
  if (acting.value != null) {
    toast.error("Could not undo", "Another action was still in progress. Try again.");
    return;
  }
  acting.value = "undo";
  try {
    await workSessionService.undo(action);
    if (plannedWfh) {
      await workSessionService.updateDay(plannedWfh.date, { workedFromHome: plannedWfh.workedFromHome });
    }
    await refreshAll();
    minuteOffset.value = 0;
    if (action === "ClockIn") resetWfh();
    toast.success("Undone");
  } catch (err) {
    toast.error(extractApiError(err, "Could not undo"));
    // Usually the state changed elsewhere (another tab or device): show what the server has.
    await refreshToday();
  } finally {
    acting.value = null;
  }
}

// ─── Data loading ─────────────────────────────────────────────────────────────

// ─── Day description draft ────────────────────────────────────────────────────
// While clocked in, the description is saved to the day as it's typed, so it can be filled in
// throughout the day and survives a reload or another device. Clocking out saves it as before.

const descriptionStatus = ref<"idle" | "saving" | "saved" | "error">("idle");
let descriptionTimer: ReturnType<typeof setTimeout> | null = null;
let descriptionDirty = false;

function onDescriptionInput() {
  descriptionDirty = true;
  descriptionStatus.value = "idle";
  if (descriptionTimer) clearTimeout(descriptionTimer);
  descriptionTimer = setTimeout(saveDescriptionDraft, 1_000);
}

// Saves run one after another: two in flight could land out of order and leave older text.
let descriptionSaves: Promise<void> = Promise.resolve();

function saveDescriptionDraft(): Promise<void> {
  if (descriptionTimer) clearTimeout(descriptionTimer);
  descriptionTimer = null;
  descriptionSaves = descriptionSaves.then(sendDescriptionDraft);
  return descriptionSaves;
}

async function sendDescriptionDraft() {
  const date = today.value?.openSession?.date;
  if (!date || !descriptionDirty) return;
  descriptionDirty = false;
  descriptionStatus.value = "saving";
  try {
    await workSessionService.updateDay(date, { description: description.value.trim() });
    // Typed more while this was saving: the next save reports its own status.
    if (!descriptionDirty) descriptionStatus.value = "saved";
  } catch {
    descriptionDirty = true;
    descriptionStatus.value = "error";
  }
}

/** Fills the box with what's saved for the open session's day, unless there's newer text in it. */
function loadDescriptionDraft() {
  const open = today.value?.openSession;
  if (!open || descriptionDirty || descriptionStatus.value === "saving") return;
  const workDay = today.value?.workDay;
  description.value = workDay?.date === open.date ? (workDay.description ?? "") : "";
}

/**
 * The clock-in switch starts with what's already set for today — planned by an admin, or by an
 * earlier session of a split day — and otherwise with the employee's default WFH weekdays.
 */
function resetWfh() {
  const workDay = today.value?.workDay;
  if (workDay && workDay.date === todayStr.value) {
    wfh.value = workDay.workedFromHome;
  } else {
    wfh.value = schedule.value?.defaultWfhWeekdays.includes(ALL_DAY_NAMES[new Date().getDay()]) ?? false;
  }
}

async function refreshToday() {
  loadingToday.value = true;
  try {
    today.value = await workSessionService.getToday();
    loadDescriptionDraft();
  } catch {
    toast.error("Failed to load today's status");
  } finally {
    loadingToday.value = false;
  }
}

async function refreshAll() {
  await Promise.allSettled([
    refreshToday(),
    historyMonth.load(),
    (async () => {
      loadingSummaries.value = true;
      try {
        [summaries.value, overtime.value] = await Promise.all([
          workSessionService.getSummaries(),
          workSessionService.getOvertime(),
        ]);
        clearSummariesCache();
      } catch {
        // Summaries are non-critical
      } finally {
        loadingSummaries.value = false;
      }
    })(),
  ]);
}

async function loadTodayVacation() {
  try {
    todayVacation.value = await vacationService.getVacationForDate(todayStr.value);
  } catch {
    // Non-critical
  }
}

async function loadHolidays() {
  try {
    holidays.value = await holidayService.getHolidays(new Date().getFullYear());
  } catch {
    // Non-critical
  }
}

async function loadWeekVacations() {
  try {
    const weekEnd = new Date(weekStart.value);
    weekEnd.setDate(weekStart.value.getDate() + 6);

    weekVacations.value = await vacationService.getVacationDays(
      undefined,
      toLocalDateStr(weekStart.value),
      toLocalDateStr(weekEnd)
    );
  } catch {
    // Non-critical
  }
}

// ─── History actions ──────────────────────────────────────────────────────────

function startEdit(summary: WorkDaySummaryDto) {
  editingDate.value = summary.date;
  editingDescription.value = summary.workDay?.description ?? "";
}

function cancelEdit() {
  editingDate.value = null;
  editingDescription.value = "";
}

async function saveDescription(date: string) {
  savingDate.value = date;
  try {
    await workSessionService.updateDay(date, {
      description: editingDescription.value.trim() || undefined,
    });
    clearSummariesCache();
    summaries.value = await workSessionService.getSummaries();
    editingDate.value = null;
    toast.success("Description saved");
  } catch (err) {
    toast.error(extractApiError(err, "Failed to save description"));
  } finally {
    savingDate.value = null;
  }
}

async function toggleWfh(summary: WorkDaySummaryDto) {
  savingDate.value = summary.date;
  try {
    await workSessionService.updateDay(summary.date, {
      workedFromHome: !(summary.workDay?.workedFromHome ?? false),
    });
    clearSummariesCache();
    summaries.value = await workSessionService.getSummaries();
    toast.success(
      !(summary.workDay?.workedFromHome ?? false)
        ? "Marked as working from home"
        : "Marked as office"
    );
  } catch (err) {
    toast.error(extractApiError(err, "Failed to update WFH status"));
  } finally {
    savingDate.value = null;
  }
}

// ─── Adjustment request ───────────────────────────────────────────────────────

async function submitAdjustmentRequest() {
  if (!adjForm.value.reason.trim()) {
    toast.error("Please provide a reason for the adjustment");
    return;
  }

  if (adjForm.value.date > todayStr.value) {
    toast.error("Adjustment requests cannot be for future dates");
    return;
  }

  if (pendingForSelectedDate.value) {
    toast.error("You already have a pending adjustment request for this date");
    return;
  }

  const invalid = validateDaySessions(adjForm.value.sessions);
  if (invalid) {
    toast.error(invalid);
    return;
  }

  adjSubmitting.value = true;
  try {
    await adjustmentRequestService.create({
      date: adjForm.value.date,
      desiredDaySnapshot: toSnapshot(adjForm.value.date, adjForm.value.sessions),
      reason: adjForm.value.reason.trim(),
    });
    showAdjustDialog.value = false;
    adjForm.value = emptyAdjForm();
    toast.success("Adjustment request sent to admin for approval");
    await loadPendingRequests();
  } catch (err) {
    toast.error(extractApiError(err, "Failed to submit adjustment request"));
  } finally {
    adjSubmitting.value = false;
  }
}

// ─── Visibility / mount ───────────────────────────────────────────────────────

function handleVisibilityChange() {
  if (document.hidden) {
    saveDescriptionDraft();
  } else {
    now.value = new Date();
    refreshToday();
    loadPendingRequests();
  }
}

onMounted(async () => {
  clockInterval = setInterval(() => { now.value = new Date(); }, 1_000);
  document.addEventListener("visibilitychange", handleVisibilityChange);

  await Promise.allSettled([
    refreshToday(),
    (async () => {
      try {
        schedule.value = await workSessionService.getMySchedule();
      } catch {}
    })(),
    (async () => {
      loadingSummaries.value = true;
      try {
        [summaries.value, overtime.value] = await Promise.all([
          workSessionService.getSummaries(),
          workSessionService.getOvertime(),
        ]);
      } catch {} finally {
        loadingSummaries.value = false;
      }
    })(),
    loadTodayVacation(),
    // After each other: both ask for this year's holidays, which the server may still have to fetch
    loadHolidays().then(historyMonth.load),
    loadWeekVacations(),
    loadPendingRequests(),
  ]);
  resetWfh();
});

onUnmounted(() => {
  saveDescriptionDraft();
  if (clockInterval) clearInterval(clockInterval);
  document.removeEventListener("visibilitychange", handleVisibilityChange);
});
</script>

<template>
  <div class="p-6 lg:p-8">
    <div class="max-w-4xl mx-auto">

      <!-- Header -->
      <div class="flex items-center justify-between mb-8">
        <div>
          <h1 class="text-2xl font-semibold text-slate-900 dark:text-slate-100">Time Tracking</h1>
          <p class="text-sm text-slate-500 dark:text-slate-400 mt-0.5">
            {{ new Date().toLocaleDateString(undefined, { weekday: "long", year: "numeric", month: "long", day: "numeric" }) }}
          </p>
        </div>
        <Button variant="outline" size="sm" @click="openAdjustDialog">
          <SendIcon class="size-3.5" />
          Request adjustment
        </Button>
      </div>

      <Tabs default-value="today">
        <TabsList class="w-full mb-6">
          <TabsTrigger value="today" class="flex-1">Today</TabsTrigger>
          <TabsTrigger value="history" class="flex-1">History</TabsTrigger>
        </TabsList>

        <!-- ── Today tab ───────────────────────────────────────────────── -->
        <TabsContent value="today" class="space-y-6">

          <!-- Week / month summary -->
          <div class="grid grid-cols-1 sm:grid-cols-2 gap-4">
            <div class="stat-card">
              <div class="flex items-center gap-2 mb-1">
                <ClockIcon class="size-3.5 text-slate-400" />
                <p class="text-xs font-medium uppercase tracking-wider text-muted-foreground">This week</p>
                <!-- Legal limits on voluntary overtime -->
                <Popover>
                  <PopoverTrigger
                    class="text-slate-400 hover:text-foreground transition-colors rounded-full focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                    aria-label="Limits on voluntary overtime"
                  >
                    <InfoIcon class="size-3.5" />
                  </PopoverTrigger>
                  <PopoverContent align="start" class="w-64 p-3 text-xs text-muted-foreground" :collision-padding="12">
                    <p class="font-medium text-foreground mb-1">Limits on voluntary overtime</p>
                    <ul class="space-y-0.5">
                      <li>At most <span class="font-medium text-foreground">11h per day</span></li>
                      <li>At most <span class="font-medium text-foreground">50h per week</span></li>
                      <li>At most <span class="font-medium text-foreground">240h of overtime</span> per calendar year</li>
                    </ul>
                  </PopoverContent>
                </Popover>
              </div>
              <p class="text-3xl font-bold font-mono text-foreground">
                <span v-if="loadingSummaries" class="animate-pulse text-muted-foreground/40">--</span>
                <span v-else>{{ formatDuration(totalHoursThisWeek) }}</span>
              </p>
              <template v-if="!loadingSummaries && weeklyTarget != null">
                <div class="mt-2 w-full bg-muted rounded-full h-1.5">
                  <div
                    :class="['h-1.5 rounded-full transition-all', weeklyProgress === 100 ? 'bg-emerald-500' : 'bg-primary']"
                    :style="{ width: `${weeklyProgress}%` }"
                  />
                </div>
                <p class="text-xs font-mono text-muted-foreground mt-1">/ {{ formatDuration(weeklyTarget) }} target</p>
              </template>
            </div>

            <div class="stat-card">
              <div class="flex items-center gap-2 mb-1">
                <ClockIcon class="size-3.5 text-slate-400" />
                <p class="text-xs font-medium uppercase tracking-wider text-muted-foreground">This month</p>
              </div>
              <p class="text-3xl font-bold font-mono text-foreground">
                <span v-if="loadingSummaries" class="animate-pulse text-muted-foreground/40">--</span>
                <span v-else>{{ formatDuration(totalHoursThisMonth) }}</span>
              </p>
            </div>
          </div>

          <!-- Full vacation -->
          <div
            v-if="isFullDayVacation"
            class="card flex flex-col items-center gap-3 py-8 text-center"
          >
            <div class="size-10 rounded-full bg-violet-100 dark:bg-violet-900/40 flex items-center justify-center">
              <PlaneIcon class="size-5 text-violet-500" />
            </div>
            <div>
              <p class="font-medium text-slate-900 dark:text-slate-100">Full vacation day</p>
              <p class="text-sm text-slate-500 dark:text-slate-400 mt-0.5">
                {{ todayVacation?.vacationTypeName }} vacation today — enjoy!
              </p>
            </div>
          </div>

          <template v-else>
            <!-- Public holiday note -->
            <div
              v-if="todayHoliday"
              class="flex items-center gap-3 rounded-lg border border-sky-200 dark:border-sky-800 bg-sky-50 dark:bg-sky-950/30 px-4 py-3"
            >
              <StarIcon class="size-4 text-sky-500 shrink-0" />
              <p class="text-sm text-sky-800 dark:text-sky-200">
                Public holiday — {{ todayHoliday.name }}
              </p>
            </div>

            <!-- Weekend note -->
            <div
              v-else-if="isWeekend"
              class="flex items-center gap-3 rounded-lg border border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-900 px-4 py-3"
            >
              <CalendarDaysIcon class="size-4 text-slate-400 shrink-0" />
              <p class="text-sm text-slate-600 dark:text-slate-400">Enjoy your weekend!</p>
            </div>

            <!-- Half-day banner -->
            <div
              v-if="isHalfDayVacation"
              class="flex items-center gap-3 rounded-lg border border-violet-200 dark:border-violet-800 bg-violet-50 dark:bg-violet-950/30 px-4 py-3"
            >
              <SunIcon class="size-4 text-violet-500 shrink-0" />
              <p class="text-sm text-violet-800 dark:text-violet-200">
                Half-day {{ todayVacation?.vacationTypeName }} vacation — clock in/out only, no break.
              </p>
            </div>

            <!-- Clock action card -->
            <div class="card p-6 space-y-5">
              <!-- Live elapsed -->
              <div class="flex items-center justify-between">
                <div>
                  <p class="text-xs font-medium uppercase tracking-wide text-slate-400 dark:text-slate-500">
                    Today
                  </p>
                  <p class="text-4xl font-mono font-bold text-slate-900 dark:text-slate-100 tabular-nums">
                    {{ (() => {
                      const s = Math.floor(todayWorkedSeconds);
                      const h = Math.floor(s / 3600);
                      const m = Math.floor((s % 3600) / 60);
                      const sec = s % 60;
                      return `${String(h).padStart(2, "0")}:${String(m).padStart(2, "0")}:${String(sec).padStart(2, "0")}`;
                    })() }}
                  </p>
                </div>
                <!-- Daily progress: time still to go, then overtime once the target is reached -->
                <div v-if="todayRemainingSeconds > 0" class="text-right">
                  <p class="text-xs font-medium uppercase tracking-wide text-slate-400 dark:text-slate-500">
                    To go
                  </p>
                  <p class="text-xl font-mono font-semibold tabular-nums text-slate-700 dark:text-slate-300">
                    {{ formatDuration(Math.ceil(todayRemainingSeconds / 60) / 60) }}
                  </p>
                  <p class="text-xs text-slate-400 mt-0.5">of {{ formatDuration(todayTargetHours) }} target</p>
                </div>
                <div v-else class="text-right">
                  <p class="text-xs font-medium uppercase tracking-wide text-slate-400 dark:text-slate-500">
                    Today's Δ
                  </p>
                  <p class="text-xl font-mono font-semibold tabular-nums text-emerald-600 dark:text-emerald-400">
                    {{ formatSignedDuration(Math.floor(todayFlexSeconds) / 3600) }}
                  </p>
                  <p class="text-xs text-slate-400 mt-0.5">vs {{ formatDuration(todayTargetHours) }} target</p>
                </div>
              </div>

              <!-- Monthly flex balance -->
              <div
                v-if="monthlyFlexHours !== null"
                class="flex items-center gap-2 rounded-lg px-4 py-2.5 text-sm"
                :class="monthlyFlexHours >= 0
                  ? 'bg-emerald-50 dark:bg-emerald-950/40'
                  : 'bg-rose-50 dark:bg-rose-950/40'"
              >
                <component
                  :is="monthlyFlexHours >= 0 ? TrendingUpIcon : TrendingDownIcon"
                  class="size-4 shrink-0"
                  :class="monthlyFlexHours >= 0 ? 'text-emerald-500' : 'text-rose-500'"
                />
                <span class="text-slate-600 dark:text-slate-400">Monthly balance:</span>
                <span
                  class="font-semibold font-mono"
                  :class="monthlyFlexHours >= 0 ? 'text-emerald-600 dark:text-emerald-400' : 'text-rose-600 dark:text-rose-400'"
                >
                  {{ formatSignedDuration(monthlyFlexHours) }}
                </span>
                <span v-if="monthlyFlexHours < 0" class="text-slate-500 text-xs ml-1">below target</span>
              </div>

              <!-- On-break status / countdown -->
              <div
                v-if="isOnBreak"
                class="flex items-center justify-center gap-2 rounded-lg px-4 py-2.5 text-sm"
                :class="breakMinimumReached
                  ? 'bg-emerald-50 dark:bg-emerald-950/40'
                  : 'bg-amber-50 dark:bg-amber-950/40'"
              >
                <CoffeeIcon
                  class="size-4 shrink-0"
                  :class="breakMinimumReached ? 'text-emerald-500' : 'text-amber-500'"
                />
                <template v-if="!breakMinimumReached && breakRemainingSeconds !== null">
                  <span class="text-slate-600 dark:text-slate-400">End Break available in</span>
                  <span class="font-semibold font-mono text-amber-600 dark:text-amber-400">
                    {{ formatMmSs(breakRemainingSeconds) }}
                  </span>
                </template>
                <template v-else>
                  <span class="text-slate-600 dark:text-slate-400">On break —</span>
                  <span class="font-semibold font-mono text-emerald-600 dark:text-emerald-400">
                    {{ formatElapsedBreak(breakElapsedSeconds) }}
                  </span>
                </template>
              </div>

              <!-- Time offset adjuster (only when an action is available, or to undo an offset that
                   makes ending the break wait) -->
              <div
                v-if="canClockIn || canClockOut || canStartBreak || canEndBreak || minuteOffset !== 0"
                class="flex items-center justify-center gap-4"
              >
                <Button variant="outline" size="icon" :disabled="minuteOffset <= -5" @click="adjustMinutes(-1)">
                  <MinusIcon class="size-4" />
                </Button>
                <div class="text-center w-28">
                  <p class="text-3xl font-mono font-bold text-slate-900 dark:text-slate-100">
                    {{ selectedTime }}
                  </p>
                  <p class="text-xs text-slate-400 dark:text-slate-500 mt-0.5">{{ offsetLabel }}</p>
                </div>
                <Button variant="outline" size="icon" :disabled="minuteOffset >= 5" @click="adjustMinutes(1)">
                  <PlusIcon class="size-4" />
                </Button>
              </div>

              <!-- WFH toggle (only when clock-in is available) -->
              <div v-if="canClockIn" class="flex items-center gap-3">
                <Switch v-model="wfh" />
                <Label>Working from home today</Label>
              </div>

              <!-- Description (only when clocked in and break not active) -->
              <div v-if="canClockOut" class="space-y-1.5">
                <div class="flex items-baseline justify-between gap-2">
                  <Label>Description <span class="font-normal text-slate-400 ml-1">(optional)</span></Label>
                  <span
                    class="text-xs"
                    :class="descriptionStatus === 'error' ? 'text-destructive' : 'text-slate-400'"
                  >
                    {{
                      descriptionStatus === "saving" ? "Saving…"
                      : descriptionStatus === "saved" ? "Saved"
                      : descriptionStatus === "error" ? "Not saved yet"
                      : "Saved as you type"
                    }}
                  </span>
                </div>
                <textarea
                  v-model="description"
                  rows="3"
                  maxlength="1000"
                  class="input-field resize-none"
                  placeholder="What are you working on today?"
                  @input="onDescriptionInput"
                />
              </div>

              <!-- Action buttons -->
              <div class="grid gap-2" :class="isClockedIn ? 'grid-cols-2' : 'grid-cols-1'">
                <Button
                  v-if="canClockIn"
                  class="w-full"
                  size="lg"
                  :disabled="acting != null"
                  @click="handleClockIn"
                >
                  <Loader2Icon v-if="acting === 'clockIn'" class="size-4 animate-spin" />
                  <ClockIcon v-else class="size-4" />
                  Clock In
                </Button>

                <template v-if="isClockedIn">
                  <Button
                    v-if="isOnBreak"
                    class="col-span-2 w-full"
                    size="lg"
                    variant="secondary"
                    :disabled="acting != null || !breakMinimumReached"
                    @click="handleEndBreak"
                  >
                    <Loader2Icon v-if="acting === 'endBreak'" class="size-4 animate-spin" />
                    <CoffeeIcon v-else class="size-4" />
                    End Break
                  </Button>

                  <template v-else>
                    <Button
                      variant="secondary"
                      size="lg"
                      :disabled="acting != null || !canStartBreak"
                      @click="handleStartBreak"
                    >
                      <Loader2Icon v-if="acting === 'startBreak'" class="size-4 animate-spin" />
                      <CoffeeIcon v-else class="size-4" />
                      Start Break
                    </Button>

                    <Button
                      size="lg"
                      :disabled="acting != null || !canClockOut"
                      @click="handleClockOut"
                    >
                      <Loader2Icon v-if="acting === 'clockOut'" class="size-4 animate-spin" />
                      <CheckIcon v-else class="size-4" />
                      Clock Out
                    </Button>
                  </template>
                </template>
              </div>
            </div>

            <!-- Today's sessions -->
            <div class="card overflow-hidden">
              <div class="px-4 py-3 border-b border-slate-100 dark:border-slate-800">
                <h2 class="text-sm font-semibold text-slate-700 dark:text-slate-300">Today's sessions</h2>
              </div>

              <div v-if="loadingToday" class="divide-y divide-slate-100 dark:divide-slate-800">
                <div v-for="i in 2" :key="i" class="flex items-center gap-4 px-4 py-3">
                  <div class="h-3 bg-slate-200 dark:bg-slate-700 rounded w-32 animate-pulse" />
                  <div class="h-3 bg-slate-200 dark:bg-slate-700 rounded w-20 animate-pulse ml-auto" />
                </div>
              </div>

              <div v-else>
                <div
                  v-if="!today || (today.closedSessions.length === 0 && !today.openSession)"
                  class="flex flex-col items-center gap-2 py-8 text-center"
                >
                  <ClockIcon class="size-8 text-slate-300 dark:text-slate-600" />
                  <p class="text-sm text-slate-500 dark:text-slate-400">
                    No sessions yet. Use the button above to clock in.
                  </p>
                </div>

                <div v-else class="divide-y divide-slate-100 dark:divide-slate-800">
                  <!-- Open session -->
                  <div
                    v-if="today?.openSession"
                    class="flex items-center gap-3 px-4 py-3"
                  >
                    <span class="inline-flex size-2 rounded-full bg-emerald-500 animate-pulse" />
                    <span class="text-sm font-mono text-slate-700 dark:text-slate-300 flex-1">
                      {{ sessionTimeline(today.openSession) }}
                    </span>
                    <span
                      class="text-xs px-2 py-0.5 rounded-full font-medium"
                      :class="isOnBreak
                        ? 'bg-amber-100 dark:bg-amber-900/40 text-amber-700 dark:text-amber-300'
                        : 'bg-emerald-100 dark:bg-emerald-900/40 text-emerald-700 dark:text-emerald-300'"
                    >
                      {{ isOnBreak ? 'On break' : 'Active' }}
                    </span>
                  </div>

                  <!-- Closed sessions -->
                  <div
                    v-for="session in today?.closedSessions"
                    :key="session.id"
                    class="flex items-center gap-3 px-4 py-3"
                  >
                    <span class="inline-flex size-2 rounded-full bg-slate-300 dark:bg-slate-600" />
                    <span class="text-sm font-mono text-slate-700 dark:text-slate-300 flex-1">
                      {{ sessionTimeline(session) }}
                    </span>
                    <span class="text-xs px-2 py-0.5 rounded-full bg-slate-100 dark:bg-slate-800 text-slate-500 font-medium">
                      Closed
                    </span>
                  </div>
                </div>
              </div>
            </div>
          </template>
        </TabsContent>

        <!-- ── History tab ─────────────────────────────────────────────── -->
        <TabsContent value="history" class="space-y-4">
          <div v-if="pendingRequests.length > 0" class="card p-4 space-y-2">
            <h2 class="text-sm font-semibold text-slate-700 dark:text-slate-300 flex items-center gap-1.5">
              <SendIcon class="size-3.5 text-amber-500" />
              Pending adjustment requests
            </h2>
            <div
              v-for="req in pendingRequests"
              :key="req.id"
              class="flex items-center gap-3 text-sm px-3 py-2 rounded-lg bg-amber-50 dark:bg-amber-950/30"
            >
              <span class="font-medium text-slate-900 dark:text-slate-100 whitespace-nowrap">{{ formatDate(req.date) }}</span>
              <span class="text-slate-500 dark:text-slate-400 truncate">{{ req.reason }}</span>
            </div>
          </div>

          <HistoryMonthCard
            :label="historyLabel"
            :balance="historyBalance"
            :loading="loadingHistory"
            :failed="historyFailed"
            :has-previous="historyHasPrevious"
            :has-next="historyHasNext"
            @previous="historyMonth.previous"
            @next="historyMonth.next"
            @retry="historyMonth.load"
          />

          <!-- Without the balance the days would show hours that can't be explained -->
          <div v-if="!historyFailed" class="card overflow-hidden">
            <div v-if="loadingSummaries || !historyBalance" class="divide-y divide-slate-100 dark:divide-slate-800">
              <div v-for="i in 5" :key="i" class="flex items-center gap-4 px-4 py-3.5">
                <div class="h-3 bg-slate-200 dark:bg-slate-700 rounded w-24 animate-pulse" />
                <div class="h-3 bg-slate-200 dark:bg-slate-700 rounded w-16 animate-pulse" />
                <div class="h-3 bg-slate-200 dark:bg-slate-700 rounded w-20 animate-pulse" />
                <div class="ml-auto h-5 bg-slate-200 dark:bg-slate-700 rounded w-12 animate-pulse" />
              </div>
            </div>

            <Table v-else>
              <TableHeader>
                <TableRow>
                  <TableHead>Date</TableHead>
                  <TableHead>Hours</TableHead>
                  <TableHead>Δ</TableHead>
                  <TableHead>Sessions</TableHead>
                  <TableHead class="text-center">WFH</TableHead>
                  <TableHead class="text-center">Vacation</TableHead>
                  <TableHead>Description</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                <TableEmpty v-if="historyRows.length === 0" :colspan="7">
                  <ClockIcon class="size-8 text-slate-300 dark:text-slate-600 mb-2 mx-auto" />
                  <p class="text-slate-500 dark:text-slate-400">No clocked days in this month.</p>
                </TableEmpty>

                <template v-else v-for="row in historyRows" :key="row.date + '-' + row.kind">
                  <!-- Holiday row -->
                  <TableRow
                    v-if="row.kind === 'holiday'"
                    class="bg-sky-50/40 dark:bg-sky-950/20 hover:bg-sky-50/70 dark:hover:bg-sky-950/30"
                  >
                    <TableCell class="font-medium text-slate-900 dark:text-slate-100 whitespace-nowrap">
                      {{ formatDate(row.data.date) }}
                    </TableCell>
                    <TableCell :colspan="6">
                      <div class="flex items-center gap-2">
                        <StarIcon class="size-3.5 text-sky-500 shrink-0" />
                        <span class="text-sm text-slate-600 dark:text-slate-400">{{ row.data.name }}</span>
                        <span class="text-xs text-slate-400">Public holiday</span>
                      </div>
                    </TableCell>
                  </TableRow>

                  <!-- Working day without hours -->
                  <TableRow v-else-if="row.kind === 'missing'">
                    <TableCell class="font-medium text-slate-900 dark:text-slate-100 whitespace-nowrap">
                      {{ formatDate(row.date) }}
                    </TableCell>
                    <TableCell><span class="text-slate-400 text-xs">0h00m</span></TableCell>
                    <TableCell>
                      <span class="inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-xs font-semibold font-mono bg-rose-50 dark:bg-rose-950 text-rose-700 dark:text-rose-300">
                        <TrendingDownIcon class="size-3" />
                        {{ formatSignedDuration(row.balance.flexDelta) }}
                      </span>
                    </TableCell>
                    <TableCell :colspan="4" class="text-sm text-slate-500 dark:text-slate-400">
                      No hours counted on this working day
                    </TableCell>
                  </TableRow>

                  <!-- Summary row -->
                  <TableRow v-else>
                    <!-- Date -->
                    <TableCell class="font-medium text-slate-900 dark:text-slate-100 whitespace-nowrap">
                      {{ formatDate(row.data.date) }}
                      <span
                        v-if="row.data.date === todayStr"
                        class="ml-1.5 inline-flex items-center px-1.5 py-0.5 rounded text-[10px] font-semibold bg-primary/10 text-primary"
                      >Today</span>
                      <span
                        v-if="pendingRequestForDate(row.data.date)"
                        class="ml-1.5 inline-flex items-center px-1.5 py-0.5 rounded text-[10px] font-semibold bg-amber-100 dark:bg-amber-950 text-amber-700 dark:text-amber-300"
                        :title="`Pending adjustment request: ${pendingRequestForDate(row.data.date)!.reason}`"
                      >Pending</span>
                    </TableCell>

                    <!-- Hours -->
                    <TableCell>
                      <span
                        v-if="row.data.totalWorkedHours > 0"
                        class="inline-flex items-center px-2 py-0.5 rounded-md text-xs font-semibold font-mono bg-primary/10 text-primary"
                      >
                        {{ formatDuration(row.data.totalWorkedHours) }}
                      </span>
                      <span v-else class="text-slate-400 text-xs">—</span>
                      <!-- In the open, not only in a tooltip: a phone doesn't show those -->
                      <p
                        v-if="row.balance?.breakAutoDeductedMinutes"
                        class="mt-0.5 text-[11px] whitespace-nowrap text-amber-600 dark:text-amber-400"
                        :title="breakDeductionLabel(row.balance.breakAutoDeductedMinutes)"
                      >
                        {{ row.balance.breakAutoDeductedMinutes }} min break deducted
                      </p>
                    </TableCell>

                    <!-- Flex delta -->
                    <TableCell>
                      <span
                        v-if="row.balance?.isProvisional && row.balance.flexDelta === 0 && row.balance.targetHours > 0"
                        class="text-slate-400 text-xs italic"
                        title="Counts once the day is over"
                      >in progress</span>
                      <span
                        v-else-if="row.balance"
                        class="inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-xs font-semibold font-mono"
                        :class="row.balance.flexDelta >= 0
                          ? 'bg-emerald-50 dark:bg-emerald-950 text-emerald-700 dark:text-emerald-300'
                          : 'bg-rose-50 dark:bg-rose-950 text-rose-700 dark:text-rose-300'"
                      >
                        <component :is="row.balance.flexDelta >= 0 ? TrendingUpIcon : TrendingDownIcon" class="size-3" />
                        {{ formatSignedDuration(row.balance.flexDelta) }}
                      </span>
                      <span v-else class="text-slate-400 text-xs">-</span>
                    </TableCell>

                    <!-- Sessions timeline -->
                    <TableCell class="font-mono text-xs text-slate-600 dark:text-slate-400 whitespace-nowrap max-w-[220px] truncate">
                      <div v-for="s in row.data.sessions.filter(s => s.status === 'Closed')" :key="s.id" class="truncate">
                        {{ sessionTimeline(s) }}
                      </div>
                      <span v-if="row.data.sessions.filter(s => s.status === 'Closed').length === 0" class="text-slate-400">—</span>
                    </TableCell>

                    <!-- WFH -->
                    <TableCell class="text-center">
                      <div class="flex items-center justify-center gap-1.5">
                        <Switch
                          :model-value="row.data.workDay?.workedFromHome ?? false"
                          :disabled="savingDate === row.data.date"
                          @update:model-value="toggleWfh(row.data)"
                        />
                        <component
                          :is="(row.data.workDay?.workedFromHome ?? false) ? HomeIcon : BuildingIcon"
                          class="size-3.5"
                          :class="(row.data.workDay?.workedFromHome ?? false) ? 'text-primary' : 'text-slate-400'"
                        />
                      </div>
                    </TableCell>

                    <!-- Vacation -->
                    <TableCell class="text-center">
                      <span
                        v-if="row.data.vacationAmount === 1.0"
                        class="inline-flex items-center px-2 py-0.5 rounded-md text-xs font-medium bg-violet-50 dark:bg-violet-950 text-violet-700 dark:text-violet-300"
                        :title="row.data.vacationTypeName ?? undefined"
                      >Full</span>
                      <span
                        v-else-if="row.data.vacationAmount === 0.5"
                        class="inline-flex items-center px-2 py-0.5 rounded-md text-xs font-medium bg-violet-50 dark:bg-violet-950 text-violet-700 dark:text-violet-300"
                        :title="row.data.vacationTypeName ?? undefined"
                      >Half</span>
                      <span v-else class="text-slate-400 text-xs">—</span>
                    </TableCell>

                    <!-- Description -->
                    <TableCell class="max-w-[200px]">
                      <div v-if="editingDate === row.data.date" class="flex items-start gap-1.5">
                        <textarea
                          v-model="editingDescription"
                          rows="2"
                          class="input-field resize-none text-xs py-1 px-2 flex-1"
                          placeholder="Add a description…"
                          @keydown.enter.exact.prevent="saveDescription(row.data.date)"
                          @keydown.escape="cancelEdit"
                        />
                        <div class="flex flex-col gap-1">
                          <Button
                            size="icon"
                            class="size-6"
                            :disabled="savingDate === row.data.date"
                            @click="saveDescription(row.data.date)"
                          >
                            <Loader2Icon v-if="savingDate === row.data.date" class="size-3 animate-spin" />
                            <CheckIcon v-else class="size-3" />
                          </Button>
                          <Button size="icon" variant="ghost" class="size-6" @click="cancelEdit">
                            <MinusIcon class="size-3" />
                          </Button>
                        </div>
                      </div>
                      <button
                        v-else
                        class="group flex cursor-pointer items-center gap-1.5 text-left w-full disabled:cursor-not-allowed"
                        :disabled="row.data.sessions.every(s => s.status !== 'Closed')"
                        @click="row.data.sessions.some(s => s.status === 'Closed') ? startEdit(row.data) : undefined"
                      >
                        <span class="text-xs text-slate-600 dark:text-slate-400 truncate" :title="row.data.workDay?.description ?? undefined">
                          {{ row.data.workDay?.description || (row.data.sessions.some(s => s.status === 'Closed') ? "Add description…" : "—") }}
                        </span>
                        <PencilIcon
                          v-if="row.data.sessions.some(s => s.status === 'Closed')"
                          class="size-3 text-slate-300 dark:text-slate-600 group-hover:text-slate-500 shrink-0"
                        />
                      </button>
                    </TableCell>
                  </TableRow>
                </template>
              </TableBody>
            </Table>
          </div>
        </TabsContent>
      </Tabs>

    </div>
  </div>

  <!-- Adjustment request dialog -->
  <Dialog v-model:open="showAdjustDialog">
    <DialogContent class="sm:max-w-[520px] max-h-[90vh] overflow-y-auto">
      <DialogHeader>
        <DialogTitle>Request time adjustment</DialogTitle>
      </DialogHeader>

      <div class="space-y-4 py-1">
        <p class="text-sm text-slate-500 dark:text-slate-400">
          Enter the session times you need recorded. Existing sessions for the selected date are prefilled. An admin can approve with one click.
        </p>

        <div class="space-y-1.5">
          <Label>Date</Label>
          <Input v-model="adjForm.date" type="date" class="cursor-pointer" />
        </div>

        <div
          v-if="pendingForSelectedDate"
          class="flex items-center gap-2 rounded-lg border border-amber-200 dark:border-amber-800 bg-amber-50 dark:bg-amber-950/30 px-3 py-2 text-xs text-amber-700 dark:text-amber-300"
        >
          <ClockIcon class="size-3.5 shrink-0" />
          You already have a pending adjustment request for this date.
        </div>

        <!-- Sessions -->
        <div class="space-y-2">
          <div v-if="adjPrefilling" class="flex items-center gap-2 text-xs text-slate-400 py-1">
            <Loader2Icon class="size-3 animate-spin" />
            Loading existing sessions…
          </div>
          <template v-else>
            <DaySessionsEditor v-model="adjForm.sessions" />
          </template>
        </div>

        <div class="space-y-1.5">
          <Label>Reason <span class="text-destructive">*</span></Label>
          <textarea
            v-model="adjForm.reason"
            rows="3"
            class="input-field resize-none"
            placeholder="Why couldn't you log your time at the normal time?"
          />
        </div>
      </div>

      <DialogFooter>
        <Button variant="outline" @click="showAdjustDialog = false">Cancel</Button>
        <Button
          :disabled="adjSubmitting || adjPrefilling || !!pendingForSelectedDate"
          @click="submitAdjustmentRequest"
        >
          <Loader2Icon v-if="adjSubmitting" class="size-4 animate-spin" />
          Send request
        </Button>
      </DialogFooter>
    </DialogContent>
  </Dialog>
</template>
