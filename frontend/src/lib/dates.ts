/** Calendar dates in the browser's time zone. `toISOString()` gives the UTC date, a day off around midnight. */
export function toLocalDateStr(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
}

/** Monday = 0 … Sunday = 6, unlike Date#getDay(), which starts at Sunday. */
export function weekdayIndex(d: Date): number {
  return (d.getDay() + 6) % 7;
}

/** Whether a calendar date (yyyy-MM-dd) is a Saturday or Sunday. */
export function isWeekendDate(isoDate: string): boolean {
  return weekdayIndex(new Date(`${isoDate}T00:00:00`)) >= 5;
}

/** The Monday of the week `d` is in. */
export function startOfWeek(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate() - weekdayIndex(d));
}

export function startOfMonth(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), 1);
}

export interface CalendarDay {
  iso: string;
  day: number;
  isCurrentMonth: boolean;
  isToday: boolean;
  isWeekend: boolean;
}

/** The six weeks (42 days, from a Monday) a month calendar shows. `month` is 0-based, like Date. */
export function buildMonthGrid(year: number, month: number, today = new Date()): CalendarDay[] {
  const first = new Date(year, month, 1);
  const offset = weekdayIndex(first);
  const todayIso = toLocalDateStr(today);

  return Array.from({ length: 42 }, (_, i) => {
    const d = new Date(year, month, 1 - offset + i);
    const iso = toLocalDateStr(d);
    const isCurrentMonth = d.getMonth() === first.getMonth();
    return {
      iso,
      day: d.getDate(),
      isCurrentMonth,
      // Only in its own month: a year overview shows the same date in two months.
      isToday: isCurrentMonth && iso === todayIso,
      isWeekend: weekdayIndex(d) >= 5,
    };
  });
}
