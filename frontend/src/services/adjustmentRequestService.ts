import api from "./api";

export type AdjustmentRequestStatus = "Pending" | "Approved" | "Rejected";

export interface AdjustmentRequest {
  id: number;
  userId: string;
  employeeName: string;
  date: string; // "yyyy-MM-dd"
  desiredDaySnapshot: string; // JSON string
  reason: string;
  status: AdjustmentRequestStatus;
  requestedAt: string;
  reviewedAt: string | null;
  /** True when an admin edited the day directly; kept as an approved request for the history. */
  isAdminEdit: boolean;
}

export interface SnapshotBreak {
  breakRecordId?: number;
  breakStart: string; // ISO 8601 with offset
  breakEnd: string;
}

export interface SnapshotSession {
  workSessionId?: number;
  clockIn: string;
  clockOut: string;
  breaks: SnapshotBreak[];
}

export interface DesiredDaySnapshot {
  sessions: SnapshotSession[];
}

export interface AdminEditDayPayload {
  userId: string;
  date: string;
  /** The day's full intended state; an empty session list removes the day's hours. */
  desiredDaySnapshot: DesiredDaySnapshot;
  reason?: string;
  /** Sets the day's WFH; omitted leaves it as it is. */
  workedFromHome?: boolean;
}

export interface CreateAdjustmentRequestPayload {
  date: string;
  desiredDaySnapshot: DesiredDaySnapshot;
  reason: string;
}

/** A session as it is logged now; still running when it has no clock-out. */
export interface LoggedSession {
  clockIn: string;
  clockOut: string | null;
  breaks: { breakStart: string; breakEnd: string | null }[];
}

/** A pending request as shown on the page behind the emailed link. */
export interface AdjustmentApprovalPreview {
  employeeName: string;
  date: string; // "yyyy-MM-dd"
  /** The day as it is logged now, which approving replaces. */
  loggedSessions: LoggedSession[];
  desiredDaySnapshot: DesiredDaySnapshot;
  reason: string;
  requestedAt: string;
}

export const adjustmentRequestService = {
  create(payload: CreateAdjustmentRequestPayload): Promise<AdjustmentRequest> {
    return api.post("/timeadjustmentrequests", payload).then((r) => r.data);
  },

  getMine(): Promise<AdjustmentRequest[]> {
    return api.get("/timeadjustmentrequests/mine").then((r) => r.data);
  },

  getAll(): Promise<AdjustmentRequest[]> {
    return api.get("/timeadjustmentrequests").then((r) => r.data);
  },

  approve(id: number): Promise<void> {
    return api.post(`/timeadjustmentrequests/${id}/approve`).then(() => undefined);
  },

  reject(id: number): Promise<void> {
    return api.post(`/timeadjustmentrequests/${id}/reject`).then(() => undefined);
  },

  /** The request behind an emailed link. The token goes in the body, never in a URL. */
  previewByToken(token: string): Promise<AdjustmentApprovalPreview> {
    return api.post("/timeadjustmentrequests/email-approval/preview", { token }).then((r) => r.data);
  },

  approveByToken(token: string): Promise<void> {
    return api.post("/timeadjustmentrequests/email-approval", { token }).then(() => undefined);
  },

  /** Admin: replace an employee's sessions for one day directly, without a request. */
  adminEditDay(payload: AdminEditDayPayload): Promise<void> {
    return api.post("/timeadjustmentrequests/admin-edit", payload).then(() => undefined);
  },
};
