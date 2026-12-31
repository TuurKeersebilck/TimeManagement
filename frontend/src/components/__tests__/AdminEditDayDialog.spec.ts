import { beforeEach, describe, expect, it, vi } from "vitest";
import { defineComponent, h } from "vue";
import { flushPromises, mount, type VueWrapper } from "@vue/test-utils";

// ─── Mocks ─────────────────────────────────────────────────────────────────────

vi.mock("@/composables/useAppToast", () => ({ useAppToast: () => ({ success: vi.fn(), error: vi.fn() }) }));

const admin = vi.hoisted(() => ({ getAllTimeLogs: vi.fn(), getWorkFromHome: vi.fn() }));
vi.mock("@/services/adminService", () => ({ adminService: admin }));

const requests = vi.hoisted(() => ({ adminEditDay: vi.fn() }));
vi.mock("@/services/adjustmentRequestService", () => ({ adjustmentRequestService: requests }));

vi.mock("@/services/settlementService", () => ({
  settlementService: { getEmployeeHistory: vi.fn(async () => []) },
}));

import AdminEditDayDialog from "../AdminEditDayDialog.vue";

// ─── Helpers ───────────────────────────────────────────────────────────────────

const Passthrough = defineComponent({
  setup: (_, { slots }) => () => h("div", slots.default?.()),
});

const dayOf = (employee: string, date: string, id: number) => ({
  userId: employee,
  date: `${date}T00:00:00`,
  hasOpenSession: false,
  sessions: [
    { id, clockIn: `${date}T08:00:00Z`, clockOut: `${date}T16:30:00Z`, status: "Closed", breaks: [] },
  ],
});

async function render(props: { employeeId: string; date: string | null }) {
  const wrapper = mount(AdminEditDayDialog, {
    props: { open: true, employeeName: "Emma", ...props },
    global: {
      stubs: {
        Dialog: Passthrough,
        DialogContent: Passthrough,
        DialogHeader: Passthrough,
        DialogTitle: Passthrough,
        DialogDescription: Passthrough,
        DialogFooter: Passthrough,
        Switch: true,
      },
    },
  });
  await flushPromises();
  return wrapper;
}

const button = (wrapper: VueWrapper, label: string) =>
  wrapper.findAll("button").find((b) => b.text() === label);
const savedSessionIds = () =>
  requests.adminEditDay.mock.calls[0][0].desiredDaySnapshot.sessions.map(
    (s: { workSessionId?: number }) => s.workSessionId
  );

beforeEach(() => {
  vi.clearAllMocks();
  admin.getAllTimeLogs.mockImplementation(async ({ userId, dateFrom }) => [
    dayOf(userId, dateFrom, userId === "emma" ? 7 : 8),
  ]);
  admin.getWorkFromHome.mockResolvedValue(false);
  requests.adminEditDay.mockResolvedValue(undefined);
});

// ─── Tests ─────────────────────────────────────────────────────────────────────

describe("AdminEditDayDialog", () => {
  it("saves the hours of the day it loaded", async () => {
    const wrapper = await render({ employeeId: "emma", date: "2026-03-10" });
    await button(wrapper, "Save")!.trigger("click");

    expect(requests.adminEditDay).toHaveBeenCalledWith(expect.objectContaining({ userId: "emma", date: "2026-03-10" }));
    expect(savedSessionIds()).toEqual([7]);
  });

  it("can't save a day that failed to load, since that would remove its hours", async () => {
    admin.getWorkFromHome.mockRejectedValueOnce(new Error("offline"));
    const wrapper = await render({ employeeId: "emma", date: "2026-03-10" });

    expect(wrapper.text()).toContain("couldn't be loaded");
    expect(button(wrapper, "Save")!.attributes("disabled")).toBeDefined();
    await button(wrapper, "Save")!.trigger("click");
    expect(requests.adminEditDay).not.toHaveBeenCalled();

    await button(wrapper, "Try again")!.trigger("click");
    await flushPromises();
    await button(wrapper, "Save")!.trigger("click");
    expect(savedSessionIds()).toEqual([7]);
  });

  it("doesn't keep the hours of the employee before when the next one fails to load", async () => {
    const wrapper = await render({ employeeId: "emma", date: "2026-03-10" });
    await wrapper.setProps({ open: false });
    admin.getAllTimeLogs.mockRejectedValueOnce(new Error("offline"));
    await wrapper.setProps({ open: true, employeeId: "dirk", employeeName: "Dirk" });
    await flushPromises();

    expect(wrapper.find("input[type=time]").exists()).toBe(false);
    expect(button(wrapper, "Delete day")).toBeUndefined();
    await button(wrapper, "Save")!.trigger("click");
    expect(requests.adminEditDay).not.toHaveBeenCalled();
  });
});
