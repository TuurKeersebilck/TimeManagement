/** Must match EmployeeColorSlots.Count in the backend and the palette in style.css. */
const SLOT_COUNT = 12;

/** Solid identity color for an employee's stored color slot (theme-aware via CSS variables). */
export function employeeColor(colorSlot: number): string {
  const slot = ((colorSlot % SLOT_COUNT) + SLOT_COUNT) % SLOT_COUNT;
  return `var(--employee-color-${slot + 1})`;
}

/** Translucent wash of the employee's color, for chip backgrounds. */
export function employeeColorWash(colorSlot: number): string {
  return `color-mix(in srgb, ${employeeColor(colorSlot)} 16%, transparent)`;
}
