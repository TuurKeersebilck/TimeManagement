import { toast } from "vue-sonner";

export function useAppToast() {
  return {
    success: (message: string, description?: string) => toast.success(message, { description }),

    /** A success toast with an Undo button, kept up long enough to notice a mis-tap. */
    successWithUndo: (message: string, onUndo: () => void) =>
      toast.success(message, { duration: 15_000, action: { label: "Undo", onClick: onUndo } }),

    error: (message: string, description?: string) =>
      toast.error(message, { description, duration: 5000 }),

    info: (message: string, description?: string) => toast.info(message, { description }),
  };
}
