<script setup lang="ts">
import { ref, watch } from "vue";
import { useRoute, useRouter } from "vue-router";
import Sidebar from "@/components/Sidebar.vue";
import AppLogo from "@/components/AppLogo.vue";
import NotificationBell from "@/components/NotificationBell.vue";
import { authService } from "../services/authService";
import { useAuth } from "../composables/useAuth";
import { useAppToast } from "../composables/useAppToast";
import { useSidebar } from "../composables/useSidebar";
import { useNotifications } from "../composables/useNotifications";
import { MenuIcon } from "lucide-vue-next";

const route = useRoute();
const toast = useAppToast();
const router = useRouter();
const { sidebarOpen, toggle: toggleSidebar } = useSidebar();
const { clearUser } = useAuth();
const { reset: resetNotifications } = useNotifications();

// <main> now persists across navigation instead of remounting fresh on every
// route change, so its scroll position no longer resets on its own — reset
// it manually to match the previous (incidental) behavior.
const mainEl = ref<HTMLElement | null>(null);
watch(
  () => route.path,
  () => mainEl.value?.scrollTo({ top: 0 })
);

const handleLogout = async (): Promise<void> => {
  try {
    await authService.logout();
  } catch {
    toast.error("You're still signed in: the server couldn't be reached. Try again in a moment.");
    return;
  }
  resetNotifications();
  clearUser();
  router.push("/login");
};
</script>

<template>
  <div class="flex h-screen bg-background">
    <Sidebar :is-open="sidebarOpen" @toggle="toggleSidebar" @logout="handleLogout" />

    <!-- Main content -->
    <div
      :class="[
        'flex-1 flex flex-col min-w-0 transition-all duration-300 ease-out',
        sidebarOpen ? 'lg:ml-52' : 'lg:ml-0',
      ]"
    >
      <!-- Mobile top bar -->
      <header class="lg:hidden flex items-center h-14 px-4 bg-card border-b border-border shrink-0">
        <button @click="toggleSidebar" class="btn-ghost !px-2 !py-2" aria-label="Open menu">
          <MenuIcon class="size-5" />
        </button>
        <AppLogo class="ml-3 flex-1 min-w-0" />
        <NotificationBell side="bottom" align="end" />
      </header>

      <!-- Page content -->
      <main ref="mainEl" class="flex-1 overflow-y-auto">
        <router-view />
      </main>
    </div>
  </div>
</template>
