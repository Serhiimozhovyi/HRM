const ZONE = 'Europe/Kyiv';

/** Дата `YYYY-MM-DD` моменту за Києвом. */
export function kyivDay(iso: string): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso));
}

/** Час `HH:mm` моменту за Києвом. */
export function kyivTime(iso: string): string {
  return new Intl.DateTimeFormat('uk-UA', { timeZone: ZONE, hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date(iso));
}

/** Київський локальний час → ISO (UTC) з урахуванням літнього часу. */
export function kyivIso(day: string, time: string): string {
  const [y, m, d] = day.split('-').map(Number);
  const [hh, mm] = time.split(':').map(Number);
  const guess = Date.UTC(y, m - 1, d, hh, mm);
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: ZONE, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric' })
    .formatToParts(new Date(guess)).reduce<Record<string, number>>((a, p) => (p.type === 'literal' ? a : { ...a, [p.type]: Number(p.value) }), {});
  const shown = Date.UTC(parts['year'], parts['month'] - 1, parts['day'], parts['hour'], parts['minute']);
  return new Date(guess - (shown - guess)).toISOString();
}

/** Дата `ДД.ММ.РРРР` моменту за Києвом. */
export function kyivDate(iso: string): string {
  const d = kyivDay(iso);
  return `${d.slice(8)}.${d.slice(5, 7)}.${d.slice(0, 4)}`;
}
