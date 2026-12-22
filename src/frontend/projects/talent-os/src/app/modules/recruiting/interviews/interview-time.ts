const TZ = 'Europe/Kyiv';
const timeFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: TZ, hour: '2-digit', minute: '2-digit', hour12: false });
const dayFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: TZ, weekday: 'short', day: '2-digit', month: '2-digit' });
const isoFmt = new Intl.DateTimeFormat('en-CA', { timeZone: TZ, year: 'numeric', month: '2-digit', day: '2-digit' });

/** Київський день моменту часу, `YYYY-MM-DD`. */
export const kyivDay = (at: string | Date): string => isoFmt.format(new Date(at));
export const kyivTime = (at: string | Date): string => timeFmt.format(new Date(at));
export const kyivRange = (from: string, to: string): string => `${kyivTime(from)}–${kyivTime(to)}`;
export const dayLabel = (day: string): string => dayFmt.format(new Date(`${day}T12:00:00Z`));

export function addDays(day: string, days: number): string {
  const d = new Date(`${day}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/** Понеділок тижня, до якого належить день. */
export const weekStart = (day: string): string => addDays(day, -((new Date(`${day}T12:00:00Z`).getUTCDay() + 6) % 7));

/** Записи за київськими днями в порядку часу. */
export function byDay<T extends { startsAt: string }>(items: readonly T[]): { day: string; items: T[] }[] {
  const days = new Map<string, T[]>();
  for (const it of [...items].sort((a, b) => a.startsAt.localeCompare(b.startsAt))) {
    const day = kyivDay(it.startsAt);
    days.set(day, [...(days.get(day) ?? []), it]);
  }
  return [...days].map(([day, list]) => ({ day, items: list }));
}
