import { computed, ref, type Ref } from "vue";
import { workSessionService, type OvertimeResultDto } from "@/services/workSessionService";
import { holidayService, type PublicHoliday } from "@/services/holidayService";

/** Moves a month (yyyy-MM) by a number of months. */
function shiftMonth(month: string, by: number): string {
  const [year, index] = month.split("-").map(Number);
  const d = new Date(year, index - 1 + by, 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
}

/**
 * The month an employee looks at in their history, with its balance.
 *
 * @param today    yyyy-MM-dd; there is nothing to see after this month
 * @param firstDay the first day with hours, or null; there is nothing to see before that month
 */
export function useHistoryMonth(today: Ref<string>, firstDay: Ref<string | null>) {
  const currentMonth = computed(() => today.value.slice(0, 7));
  const month = ref(currentMonth.value);
  const balance = ref<OvertimeResultDto | null>(null);
  const holidays = ref<PublicHoliday[]>([]);
  const loading = ref(false);
  const failed = ref(false);

  const label = computed(() =>
    new Date(`${month.value}-01T00:00:00`).toLocaleDateString(undefined, { month: "long", year: "numeric" })
  );
  const hasNext = computed(() => month.value < currentMonth.value);
  const hasPrevious = computed(() => !!firstDay.value && month.value > firstDay.value.slice(0, 7));

  let latestLoad = 0;

  async function load() {
    // Going through the months quickly can overlap requests; only the latest may fill the page.
    const thisLoad = ++latestLoad;
    const [year, index] = month.value.split("-").map(Number);
    loading.value = true;
    failed.value = false;
    try {
      // First the holidays: the server stores those of a year when they are first asked for, and the
      // balance depends on them. Without them the balance is still worth showing.
      const loadedHolidays = await holidayService.getHolidays(year).catch(() => []);
      if (thisLoad !== latestLoad) return;
      const loadedBalance = await workSessionService.getOvertime(year, index);
      if (thisLoad !== latestLoad) return;
      balance.value = loadedBalance;
      holidays.value = loadedHolidays;
    } catch {
      if (thisLoad !== latestLoad) return;
      balance.value = null;
      failed.value = true;
    } finally {
      if (thisLoad === latestLoad) loading.value = false;
    }
  }

  function go(by: number) {
    month.value = shiftMonth(month.value, by);
    // Nothing of the month before may stay behind under the new heading
    balance.value = null;
    return load();
  }

  return {
    month,
    label,
    balance,
    holidays,
    loading,
    failed,
    hasNext,
    hasPrevious,
    load,
    next: () => go(1),
    previous: () => go(-1),
  };
}
