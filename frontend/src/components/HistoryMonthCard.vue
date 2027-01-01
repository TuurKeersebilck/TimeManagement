<script setup lang="ts">
import { computed } from "vue";
import { ChevronLeftIcon, ChevronRightIcon } from "lucide-vue-next";
import { Button } from "@/components/ui/button";
import { formatSignedDuration } from "@/lib/hours";
import type { OvertimeResultDto } from "@/services/workSessionService";

/** The month shown in the employee's history: its balance and what it is made of. */
const props = defineProps<{
  label: string;
  balance: OvertimeResultDto | null;
  loading: boolean;
  failed: boolean;
  hasPrevious: boolean;
  hasNext: boolean;
}>();

const emit = defineEmits<{ previous: []; next: []; retry: [] }>();

// The balance is counted in whole minutes, but each day arrives in hours with two decimals. Adding
// those up would be minutes off by the end of the month, so go back to minutes first.
const daysHours = computed(
  () => (props.balance?.perDay.reduce((sum, d) => sum + Math.round(d.flexDelta * 60), 0) ?? 0) / 60
);

// The balance rounds the corrections together, not one by one. Carrying the rounding along keeps
// every line within a minute and makes the lines add up to the balance.
const corrections = computed(() => {
  let hours = 0;
  let minutes = 0;
  return (props.balance?.adjustments ?? []).map((a) => {
    hours += a.hours;
    const shown = Math.round(hours * 60) - minutes;
    minutes += shown;
    return { ...a, hours: shown / 60 };
  });
});

// Both are shown in whole minutes, so compare them like that
const settledDiffers = computed(() => {
  const settled = props.balance?.settledBalanceHours;
  return settled != null && formatSignedDuration(settled) !== formatSignedDuration(props.balance!.runningBalanceHours);
});

const toneOf = (hours: number) =>
  hours >= 0 ? "text-emerald-600 dark:text-emerald-400" : "text-rose-600 dark:text-rose-400";

const shortDate = (iso: string) =>
  new Date(`${iso}T00:00:00`).toLocaleDateString(undefined, { day: "numeric", month: "short" });
</script>

<template>
  <div class="card p-4 space-y-3">
    <div class="flex items-center justify-between gap-3">
      <div class="flex items-center gap-1">
        <Button
          size="icon"
          variant="ghost"
          class="size-8"
          aria-label="Previous month"
          :disabled="!hasPrevious"
          @click="emit('previous')"
        >
          <ChevronLeftIcon class="size-4" />
        </Button>
        <h2 class="min-w-32 text-center text-sm font-semibold text-slate-900 dark:text-slate-100">{{ label }}</h2>
        <Button
          size="icon"
          variant="ghost"
          class="size-8"
          aria-label="Next month"
          :disabled="!hasNext"
          @click="emit('next')"
        >
          <ChevronRightIcon class="size-4" />
        </Button>
      </div>

      <p v-if="balance" class="text-right text-sm text-slate-600 dark:text-slate-400">
        Balance:
        <span class="font-mono font-semibold" :class="toneOf(balance.runningBalanceHours)">
          {{ formatSignedDuration(balance.runningBalanceHours) }}
        </span>
      </p>
      <p v-else-if="loading" class="text-sm text-slate-400">Loading…</p>
    </div>

    <div v-if="failed" class="flex items-center justify-between gap-2 text-sm text-destructive">
      This month couldn't be loaded.
      <Button size="sm" variant="outline" @click="emit('retry')">Try again</Button>
    </div>

    <ul
      v-if="corrections.length"
      class="space-y-1 border-t border-slate-100 pt-3 text-sm text-slate-600 dark:border-slate-800 dark:text-slate-400"
    >
      <li class="flex justify-between gap-4">
        <span>All days together</span>
        <span class="font-mono" :class="toneOf(daysHours)">{{ formatSignedDuration(daysHours) }}</span>
      </li>
      <li v-for="(a, i) in corrections" :key="i" class="flex justify-between gap-4">
        <span class="min-w-0 break-words">{{ shortDate(a.date) }}: {{ a.reason }}</span>
        <span class="font-mono" :class="toneOf(a.hours)">{{ formatSignedDuration(a.hours) }}</span>
      </li>
    </ul>

    <p v-if="balance?.settledBalanceHours != null" class="text-xs text-slate-500 dark:text-slate-400">
      Settled with a balance of {{ formatSignedDuration(balance.settledBalanceHours) }}.
      <template v-if="settledDiffers">
        The balance above follows the current hours and rules, so it can differ.
      </template>
    </p>
  </div>
</template>
