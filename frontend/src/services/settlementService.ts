import api from "./api";

// "LeaveDeducted" is legacy — kept for historical rows only; the confirm flow derives Paid/Unpaid
export type SettlementOutcome = "Paid" | "LeaveDeducted" | "Unpaid";
export type SettlementStatus = "PendingReview" | "Settled";

export interface MonthlySettlementDto {
  id: number;
  userId: string;
  employeeName: string;
  /** The account is disabled, so normally there is no next month to carry hours to. */
  employeeIsDisabled: boolean;
  year: number;
  month: number;
  netBalanceHours: number;
  overtimeHours: number;
  deficitHours: number;
  paidOutHours: number | null;
  carriedForwardHours: number | null;
  outcome: SettlementOutcome | null;
  status: SettlementStatus;
  reviewedByUserId: string | null;
  reviewedByName: string | null;
  reviewedAt: string | null;
  notes: string | null;
  generatedAt: string;
}

export interface BlockerDto {
  type: string;
  description: string;
}

export interface ConfirmSettlementPayload {
  /** The balance on the screen; the server refuses (SETTLEMENT_CHANGED) when it's another one by now. */
  balanceHours: number;
  /** Overtime hours paid out via payroll. Must be 0 for a deficit month. */
  paidOutHours: number;
  /**
   * Hours carried to next month's flex balance. Positive for an overtime carry;
   * for a deficit month either the full negative balance (carry) or 0 (forgive).
   */
  carryForwardHours: number;
  notes?: string;
}

export const OUTCOME_LABELS: Record<SettlementOutcome, string> = {
  Paid: "Paid",
  LeaveDeducted: "Leave Deducted",
  Unpaid: "Unpaid",
};

export const STATUS_LABELS: Record<SettlementStatus, string> = {
  PendingReview: "Pending Review",
  Settled: "Settled",
};

export const settlementService = {
  getAll(year: number, month: number): Promise<MonthlySettlementDto[]> {
    return api.get("/settlements", { params: { year, month } }).then((r) => r.data);
  },

  getById(id: number): Promise<MonthlySettlementDto> {
    return api.get(`/settlements/${id}`).then((r) => r.data);
  },

  confirm(id: number, payload: ConfirmSettlementPayload): Promise<void> {
    return api.post(`/settlements/${id}/confirm`, payload).then(() => undefined);
  },

  /** Refreshes a pending settlement with the month's current numbers; a confirmed one comes back unchanged. */
  recalculate(id: number): Promise<MonthlySettlementDto> {
    return api.post(`/settlements/${id}/recalculate`).then((r) => r.data);
  },

  /** Undoes a confirmation (removes its carry-over) and recalculates, so it can be confirmed again. */
  reopen(id: number): Promise<MonthlySettlementDto> {
    return api.post(`/settlements/${id}/reopen`).then((r) => r.data);
  },

  getEmployeeHistory(userId: string): Promise<MonthlySettlementDto[]> {
    return api.get(`/settlements/employee/${userId}`).then((r) => r.data);
  },

  generate(year: number, month: number): Promise<MonthlySettlementDto[]> {
    return api.post("/settlements/generate", null, { params: { year, month } }).then((r) => r.data);
  },
};
