import { beforeEach, describe, expect, it, vi } from "vitest";
import { defineComponent, h } from "vue";
import { flushPromises, mount, type VueWrapper } from "@vue/test-utils";

// ─── Mocks ─────────────────────────────────────────────────────────────────────

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock("@/composables/useAppToast", () => ({ useAppToast: () => toast }));

const settlements = vi.hoisted(() => ({
  getAll: vi.fn(),
  recalculate: vi.fn(),
  confirm: vi.fn(),
  reopen: vi.fn(),
}));
vi.mock("@/services/settlementService", async (original) => ({
  ...(await original<object>()),
  settlementService: settlements,
}));
vi.mock("@/services/adminService", () => ({
  adminService: { getTimeBankAdjustments: vi.fn(async () => []) },
}));
vi.mock("@/services/api", () => ({
  default: { get: vi.fn(async () => ({ data: { perDay: [], complianceFlags: [] } })) },
}));

import SettlementsView from "../SettlementsView.vue";

// ─── Helpers ───────────────────────────────────────────────────────────────────
// The real dialog renders in a portal; this keeps the same contract (open or not).

const DialogStub = defineComponent({
  props: { open: Boolean },
  setup: (props, { slots }) => () => (props.open ? h("div", { class: "dialog" }, slots.default?.()) : null),
});
const Passthrough = defineComponent({
  setup: (_, { slots }) => () => h("div", slots.default?.()),
});

const settlement = (id: number, employeeName: string, netBalanceHours: number) => ({
  id,
  userId: `user${id}`,
  employeeName,
  employeeIsDisabled: false,
  year: 2026,
  month: 11,
  netBalanceHours,
  overtimeHours: Math.max(0, netBalanceHours),
  deficitHours: Math.max(0, -netBalanceHours),
  paidOutHours: null,
  carriedForwardHours: null,
  outcome: null,
  status: "PendingReview",
  notes: null,
});
const DIRK = settlement(1, "Dirk", 4.5);
const EMMA = settlement(2, "Emma", -20);

/** A promise that is answered by hand, like a slow connection. */
function slow<T>() {
  let answer!: (value: T) => void;
  const promise = new Promise<T>((resolve) => (answer = resolve));
  return { promise, answer };
}

async function render() {
  const wrapper = mount(SettlementsView, {
    global: {
      stubs: {
        Dialog: DialogStub,
        DialogContent: Passthrough,
        DialogHeader: Passthrough,
        DialogTitle: Passthrough,
        DialogFooter: Passthrough,
        TooltipProvider: Passthrough,
        Tooltip: Passthrough,
        TooltipTrigger: Passthrough,
        TooltipContent: true,
      },
    },
  });
  await flushPromises();
  return wrapper;
}

const review = async (wrapper: VueWrapper, name: string) => {
  await wrapper.findAll("tr").find((r) => r.text().includes(name))!.get("button").trigger("click");
  await flushPromises();
};
const button = (wrapper: VueWrapper, label: string) =>
  wrapper.get(".dialog").findAll("button").find((b) => b.text() === label)!;
const hours = (wrapper: VueWrapper) =>
  wrapper.findAll<HTMLInputElement>(".dialog input[type=number]").map((i) => i.element.value);

beforeEach(() => {
  vi.clearAllMocks();
  settlements.getAll.mockResolvedValue([DIRK, EMMA]);
  settlements.recalculate.mockImplementation(async (id: number) => (id === 1 ? DIRK : EMMA));
  settlements.confirm.mockResolvedValue(undefined);
});

// ─── Tests ─────────────────────────────────────────────────────────────────────

describe("confirming a settlement", () => {
  it("sends the hours of the employee on the screen", async () => {
    const wrapper = await render();
    await review(wrapper, "Dirk");
    expect(hours(wrapper)).toEqual(["4.5", "", ""]);

    await button(wrapper, "Confirm settlement").trigger("click");

    expect(settlements.confirm).toHaveBeenCalledWith(1, { balanceHours: 4.5, paidOutHours: 4.5, carryForwardHours: 0, notes: undefined });
  });

  it("waits until the employee has loaded, so nobody gets the hours of the one before", async () => {
    const wrapper = await render();
    await review(wrapper, "Dirk");
    await button(wrapper, "Close").trigger("click");

    const emma = slow<typeof EMMA>();
    settlements.recalculate.mockReturnValue(emma.promise);
    await review(wrapper, "Emma");
    expect(button(wrapper, "Confirm settlement").attributes("disabled")).toBeDefined();
    await button(wrapper, "Confirm settlement").trigger("click");
    expect(settlements.confirm).not.toHaveBeenCalled();

    emma.answer({ ...EMMA, netBalanceHours: -19.5 });
    await flushPromises();
    expect(hours(wrapper)).toEqual(["", "", "19.5"]);
    await button(wrapper, "Confirm settlement").trigger("click");
    expect(settlements.confirm).toHaveBeenCalledWith(2, { balanceHours: -19.5, paidOutHours: 0, carryForwardHours: -19.5, notes: undefined });
  });

  it("doesn't suggest a deduction next month for somebody who left", async () => {
    const left = { ...EMMA, employeeIsDisabled: true };
    settlements.getAll.mockResolvedValue([DIRK, left]);
    settlements.recalculate.mockResolvedValue(left);
    const wrapper = await render();
    expect(wrapper.findAll("tr").filter((r) => r.text().includes("Disabled"))).toHaveLength(1);

    await review(wrapper, "Emma");

    expect(wrapper.get(".dialog").text()).toContain("This account is disabled");
    expect(hours(wrapper)).toEqual(["", "", ""]);
    settlements.recalculate.mockResolvedValue({ ...left, netBalanceHours: 2 });
    await review(wrapper, "Emma");
    expect(hours(wrapper)).toEqual(["2", "", ""]); // overtime is still paid out
  });

  it("loads the new hours when the balance changed during the review", async () => {
    const wrapper = await render();
    await review(wrapper, "Dirk");
    settlements.confirm.mockRejectedValueOnce({
      response: { data: { code: "SETTLEMENT_CHANGED", message: "The balance changed from 4.5h to 3h" } },
    });
    settlements.recalculate.mockResolvedValue({ ...DIRK, netBalanceHours: 3 });

    await button(wrapper, "Confirm settlement").trigger("click");
    await flushPromises();

    expect(toast.success).not.toHaveBeenCalled();
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining("from 4.5h to 3h"));
    expect(hours(wrapper)).toEqual(["3", "", ""]);
    await button(wrapper, "Confirm settlement").trigger("click");
    expect(settlements.confirm).toHaveBeenLastCalledWith(1, { balanceHours: 3, paidOutHours: 3, carryForwardHours: 0, notes: undefined });
  });

  it("ignores a late answer for an employee that was opened before", async () => {
    const wrapper = await render();
    const dirk = slow<typeof DIRK>();
    settlements.recalculate.mockReturnValueOnce(dirk.promise);
    await review(wrapper, "Dirk");
    await button(wrapper, "Close").trigger("click");
    await review(wrapper, "Emma");

    dirk.answer({ ...DIRK, netBalanceHours: 6 });
    await flushPromises();

    expect(hours(wrapper)).toEqual(["", "", "20"]);
    await button(wrapper, "Confirm settlement").trigger("click");
    expect(settlements.confirm).toHaveBeenCalledWith(2, { balanceHours: -20, paidOutHours: 0, carryForwardHours: -20, notes: undefined });
  });

  it("keeps the employee on the screen when reopening another one finishes later", async () => {
    settlements.getAll.mockResolvedValue([{ ...DIRK, status: "Settled", paidOutHours: 4.5, carriedForwardHours: 0 }, EMMA]);
    const reopened = slow<typeof DIRK>();
    settlements.reopen.mockReturnValue(reopened.promise);
    const wrapper = await render();
    await review(wrapper, "Dirk");
    await button(wrapper, "Reopen").trigger("click");
    await button(wrapper, "Reopen settlement").trigger("click");
    await button(wrapper, "Close").trigger("click");
    await review(wrapper, "Emma");

    settlements.recalculate.mockClear();
    reopened.answer(DIRK);
    await flushPromises();

    expect(settlements.recalculate).not.toHaveBeenCalled();
    expect(hours(wrapper)).toEqual(["", "", "20"]);
    await button(wrapper, "Confirm settlement").trigger("click");
    expect(settlements.confirm).toHaveBeenCalledWith(2, { balanceHours: -20, paidOutHours: 0, carryForwardHours: -20, notes: undefined });
  });

  it("says so when it can only show the saved numbers", async () => {
    settlements.recalculate.mockRejectedValue(new Error("offline"));
    const wrapper = await render();
    await review(wrapper, "Dirk");

    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining("saved numbers"));
    expect(hours(wrapper)).toEqual(["4.5", "", ""]);
  });
});

describe("switching months", () => {
  it("doesn't show the settlements of a month that was already left", async () => {
    const wrapper = await render();
    const previous = slow<unknown[]>();
    settlements.getAll.mockReturnValueOnce(previous.promise).mockResolvedValueOnce([EMMA]);
    const arrow = () => wrapper.findAll("button").find((b) => b.text() === "←")!;
    await arrow().trigger("click");
    expect(wrapper.text()).not.toContain("Dirk");
    await arrow().trigger("click");
    await flushPromises();

    previous.answer([DIRK]);
    await flushPromises();

    expect(wrapper.text()).toContain("Emma");
    expect(wrapper.text()).not.toContain("Dirk");
  });
});
