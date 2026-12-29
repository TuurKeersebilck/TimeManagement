<script setup lang="ts">
import { computed, ref, watch } from "vue";
import { useRoute } from "vue-router";
import { CheckIcon, Loader2Icon } from "lucide-vue-next";
import { Button } from "@/components/ui/button";
import { toTimeString } from "@/lib/daySessions";
import {
  adjustmentRequestService,
  type AdjustmentApprovalPreview,
} from "@/services/adjustmentRequestService";
import { extractApiError } from "@/utils/apiError";

// Where the emailed link of a time adjustment request leads. Opening it only shows the request:
// mail scanners and link previews open every link, so nothing may change until someone clicks
// Approve. The token is in the #fragment, which browsers don't send to a server.
const route = useRoute();

const loading = ref(true);
const approving = ref(false);
const done = ref(false);
const request = ref<AdjustmentApprovalPreview | null>(null);
/** The link can't be used (any more), so there is nothing to approve. */
const linkError = ref("");
const approveError = ref("");

const token = computed(() => new URLSearchParams(route.hash.replace(/^#/, "")).get("token") ?? "");

const dateLabel = computed(() =>
  request.value
    ? new Date(`${request.value.date}T00:00:00`).toLocaleDateString(undefined, {
        weekday: "long",
        year: "numeric",
        month: "long",
        day: "numeric",
      })
    : ""
);

async function load() {
  const current = token.value;
  request.value = null;
  linkError.value = "";
  approveError.value = "";
  done.value = false;

  if (!current) {
    loading.value = false;
    linkError.value = "This link is incomplete. Open it again from the email.";
    return;
  }

  loading.value = true;
  try {
    const preview = await adjustmentRequestService.previewByToken(current);
    if (current === token.value) request.value = preview;
  } catch (err: unknown) {
    if (current === token.value)
      linkError.value = extractApiError(err, "The request couldn't be loaded. Try the link again.");
  } finally {
    if (current === token.value) loading.value = false;
  }
}

async function approve() {
  approveError.value = "";
  approving.value = true;
  try {
    await adjustmentRequestService.approveByToken(token.value);
    done.value = true;
  } catch (err: unknown) {
    approveError.value = extractApiError(err, "The request couldn't be approved. Try again.");
  } finally {
    approving.value = false;
  }
}

// Another link opened in the same tab only changes the fragment, which doesn't remount the page.
watch(token, load, { immediate: true });
</script>

<template>
  <div class="min-h-screen flex items-center justify-center py-12 px-4 bg-background">
    <main class="max-w-md w-full">
      <div class="text-center mb-8">
        <h1 class="text-3xl font-bold text-foreground">Time adjustment request</h1>
      </div>

      <div
        class="bg-card text-card-foreground rounded-xl border border-border shadow-sm p-8"
        aria-live="polite"
      >
        <div v-if="loading" class="flex justify-center py-6">
          <Loader2Icon class="size-6 animate-spin text-muted-foreground" />
          <span class="sr-only">Loading the request</span>
        </div>

        <div v-else-if="linkError" class="text-center space-y-3">
          <p class="text-sm text-slate-700 dark:text-slate-300">{{ linkError }}</p>
          <RouterLink
            to="/admin/adjustment-requests"
            class="inline-block text-sm font-medium text-primary hover:underline"
          >
            Open all adjustment requests
          </RouterLink>
        </div>

        <div v-else-if="done" class="text-center space-y-3">
          <div
            class="w-12 h-12 rounded-full bg-emerald-100 dark:bg-emerald-950 flex items-center justify-center mx-auto"
          >
            <CheckIcon class="size-6 text-emerald-600 dark:text-emerald-400" />
          </div>
          <p class="text-sm font-medium text-slate-900 dark:text-slate-100">Request approved</p>
          <p class="text-sm text-slate-500 dark:text-slate-400">
            The hours of {{ request?.employeeName }} on {{ dateLabel }} have been updated. You can
            close this page.
          </p>
        </div>

        <div v-else-if="request" class="space-y-6">
          <dl class="space-y-4 text-sm">
            <div>
              <dt class="text-slate-500 dark:text-slate-400">Employee</dt>
              <dd class="font-medium text-slate-900 dark:text-slate-100 break-words">
                {{ request.employeeName }}
              </dd>
            </div>
            <div>
              <dt class="text-slate-500 dark:text-slate-400">Date</dt>
              <dd class="font-medium text-slate-900 dark:text-slate-100">{{ dateLabel }}</dd>
            </div>
            <div>
              <dt class="text-slate-500 dark:text-slate-400">Requested hours</dt>
              <dd
                v-for="(session, i) in request.desiredDaySnapshot.sessions"
                :key="i"
                class="font-medium text-slate-900 dark:text-slate-100 tabular-nums"
              >
                {{ toTimeString(session.clockIn) }} – {{ toTimeString(session.clockOut) }}
                <span
                  v-for="(pause, j) in session.breaks"
                  :key="j"
                  class="block font-normal text-slate-500 dark:text-slate-400"
                >
                  Break {{ toTimeString(pause.breakStart) }} – {{ toTimeString(pause.breakEnd) }}
                </span>
              </dd>
            </div>
            <div>
              <dt class="text-slate-500 dark:text-slate-400">Reason</dt>
              <dd class="text-slate-700 dark:text-slate-300 whitespace-pre-wrap break-words">{{ request.reason }}</dd>
            </div>
          </dl>

          <div
            v-if="approveError"
            role="alert"
            class="bg-destructive/10 border border-destructive/30 text-destructive text-sm px-4 py-3 rounded-lg"
          >
            {{ approveError }}
          </div>

          <div class="space-y-3">
            <Button class="w-full" :disabled="approving" @click="approve">
              <Loader2Icon v-if="approving" class="size-4 animate-spin" />
              {{ approving ? "Approving…" : "Approve" }}
            </Button>
            <p class="text-xs text-center text-slate-500 dark:text-slate-400">
              Approving replaces the logged hours of this day. To reject it instead,
              <RouterLink to="/admin/adjustment-requests" class="font-medium text-primary hover:underline">
                open it in the app</RouterLink>.
            </p>
          </div>
        </div>
      </div>
    </main>
  </div>
</template>
