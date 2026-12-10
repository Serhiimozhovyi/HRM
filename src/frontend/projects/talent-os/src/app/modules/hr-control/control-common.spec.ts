import { daysTone, stepState, thresholdsOf } from './control-common';

describe('control-common', () => {
  const steps = [{ threshold: 30, status: 'sent', audiences: ['hr'] }, { threshold: '14', status: 'skipped', audiences: [] }];

  it('стан порога: надіслано, пропущено, ще не настав (пороги можуть прийти рядком)', () => {
    expect(stepState(steps, 30)).toBe('sent');
    expect(stepState(steps, 14)).toBe('skipped');
    expect(stepState(steps, 7)).toBe('pending');
  });

  it('пороги: типові 30·14·7 плюс уже спрацьовані, за спаданням, без повторів', () => {
    expect(thresholdsOf([])).toEqual([30, 14, 7]);
    expect(thresholdsOf([{ threshold: 60, status: 'sent', audiences: [] }, { threshold: 14, status: 'sent', audiences: [] }])).toEqual([60, 30, 14, 7]);
    expect(thresholdsOf([], [60, 30, 14, 7])).toEqual([60, 30, 14, 7]);
  });

  it('тон «за N днів»: прострочено, до 7 днів, решта', () => {
    expect(daysTone(-1)).toBe('bad');
    expect(daysTone(7)).toBe('warn');
    expect(daysTone(8)).toBe('neutral');
  });
});
