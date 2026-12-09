import { addDays, kyivHm, kyivInstant, kyivYmd, weekStart } from './psych-common';

describe('psych-common (київський час)', () => {
  it('kyivInstant враховує зимовий і літній час', () => {
    expect(kyivInstant('2026-12-15', '10:00').toISOString()).toBe('2026-12-15T08:00:00.000Z');
    expect(kyivInstant('2027-07-15', '10:00').toISOString()).toBe('2027-07-15T07:00:00.000Z');
    expect(kyivYmd(kyivInstant('2026-12-15', '00:00'))).toBe('2026-12-15');
    expect(kyivHm('2026-12-15T08:00:00Z')).toBe('10:00');
  });

  it('weekStart повертає понеділок, addDays переходить через межу місяця', () => {
    expect(weekStart('2026-12-09')).toBe('2026-12-07');
    expect(weekStart('2026-12-13')).toBe('2026-12-07');
    expect(weekStart('2026-12-07')).toBe('2026-12-07');
    expect(addDays('2026-12-30', 3)).toBe('2027-01-02');
  });
});
