import { beforeEach, describe, expect, it, vi } from "vitest";
import { flushPromises, mount } from "@vue/test-utils";
import { createMemoryHistory, createRouter } from "vue-router";
import ApproveAdjustmentView from "../ApproveAdjustmentView.vue";

const service = vi.hoisted(() => ({ previewByToken: vi.fn(), approveByToken: vi.fn() }));
vi.mock("@/services/adjustmentRequestService", () => ({ adjustmentRequestService: service }));

const PREVIEW = {
  employeeName: "Lotte Janssens",
  date: "2026-12-07",
  loggedSessions: [{ clockIn: "2026-12-07T09:05:00", clockOut: null, breaks: [] }],
  desiredDaySnapshot: {
    sessions: [
      {
        clockIn: "2026-12-07T09:00:00",
        clockOut: "2026-12-07T17:00:00",
        breaks: [{ breakStart: "2026-12-07T12:00:00", breakEnd: "2026-12-07T12:30:00" }],
      },
    ],
  },
  reason: "Forgot to clock out",
  requestedAt: "2026-12-07T18:00:00Z",
};

const refused = (message: string) => ({ response: { status: 400, data: { message } } });

async function open(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: "/approve-adjustment", component: ApproveAdjustmentView },
      { path: "/admin/adjustment-requests", component: { template: "<div />" } },
    ],
  });
  await router.push(path);
  const wrapper = mount(ApproveAdjustmentView, { global: { plugins: [router] } });
  await flushPromises();
  return { wrapper, router };
}

describe("ApproveAdjustmentView", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    vi.spyOn(console, "error").mockImplementation(() => {});
    service.previewByToken.mockResolvedValue(PREVIEW);
    service.approveByToken.mockResolvedValue(undefined);
  });

  it("shows the request without approving it", async () => {
    const { wrapper } = await open("/approve-adjustment#token=abc-123");

    expect(service.previewByToken).toHaveBeenCalledExactlyOnceWith("abc-123");
    expect(service.approveByToken).not.toHaveBeenCalled();
    expect(wrapper.text()).toContain("Lotte Janssens");
    expect(wrapper.text()).toContain("09:05 – no clock-out");
    expect(wrapper.text()).toContain("09:00 – 17:00");
    expect(wrapper.text()).toContain("Break 12:00 – 12:30");
    expect(wrapper.text()).toContain("Forgot to clock out");
  });

  it("approves only when the button is clicked", async () => {
    const { wrapper } = await open("/approve-adjustment#token=abc-123");

    await wrapper.get("button").trigger("click");
    await flushPromises();

    expect(service.approveByToken).toHaveBeenCalledExactlyOnceWith("abc-123");
    expect(wrapper.text()).toContain("Request approved");
    expect(wrapper.find("button").exists()).toBe(false);
  });

  it("explains a link that can't be used and offers no Approve button", async () => {
    service.previewByToken.mockRejectedValue(refused("This approval link has expired."));
    const { wrapper } = await open("/approve-adjustment#token=old");

    expect(wrapper.text()).toContain("This approval link has expired.");
    expect(wrapper.find("button").exists()).toBe(false);
  });

  it("handles a link without a token without calling the server", async () => {
    const { wrapper } = await open("/approve-adjustment");

    expect(service.previewByToken).not.toHaveBeenCalled();
    expect(wrapper.text()).toContain("This link is incomplete");
  });

  it("keeps the request and the button when the connection fails, to try again", async () => {
    service.approveByToken.mockRejectedValue({ request: {} });
    const { wrapper } = await open("/approve-adjustment#token=abc-123");

    await wrapper.get("button").trigger("click");
    await flushPromises();

    expect(wrapper.get('[role="alert"]').text()).toContain("Network error");
    expect(wrapper.text()).toContain("Lotte Janssens");
    expect(wrapper.get("button").attributes("disabled")).toBeUndefined();
  });

  it("offers no second try when the server refuses the approval", async () => {
    service.approveByToken.mockRejectedValue(refused("This request was just reviewed by someone else."));
    const { wrapper } = await open("/approve-adjustment#token=abc-123");

    await wrapper.get("button").trigger("click");
    await flushPromises();

    expect(wrapper.get('[role="alert"]').text()).toContain("just reviewed by someone else");
    expect(wrapper.find("button").exists()).toBe(false);
  });

  it("doesn't show one request's approval on another one opened meanwhile", async () => {
    let finish = () => {};
    service.approveByToken.mockReturnValue(new Promise<void>((resolve) => (finish = resolve)));
    const { wrapper, router } = await open("/approve-adjustment#token=first");
    await wrapper.get("button").trigger("click");

    service.previewByToken.mockResolvedValue({ ...PREVIEW, employeeName: "Second Person" });
    await router.push("/approve-adjustment#token=second");
    await flushPromises();
    finish();
    await flushPromises();

    expect(wrapper.text()).not.toContain("Request approved");
    expect(wrapper.text()).toContain("Second Person");
    expect(wrapper.get("button").attributes("disabled")).toBeUndefined();
  });

  it("loads the other request when a second link opens in the same tab", async () => {
    const { wrapper, router } = await open("/approve-adjustment#token=first");
    service.previewByToken.mockResolvedValue({ ...PREVIEW, employeeName: "Second Person" });

    await router.push("/approve-adjustment#token=second");
    await flushPromises();

    expect(service.previewByToken).toHaveBeenLastCalledWith("second");
    expect(wrapper.text()).toContain("Second Person");
  });
});
