import { cleanAnswers, missingAnswers } from './exit-form';
import { exitForm } from '../../../../testing/offboarding-fixtures';
import { EXIT_FORM_LEAVER, interviewState } from './offboarding-common';
import { interviews } from '../../../../testing/offboarding-fixtures';

describe('exit-form helpers', () => {
  it('missingAnswers: обов’язкові без відповіді (порожній рядок — теж без відповіді; false для так/ні — відповідь)', () => {
    expect(missingAnswers(exitForm, {})).toEqual(['main_reason', 'pay', 'recommend']);
    expect(missingAnswers(exitForm, { main_reason: ' ', pay: 3, recommend: false })).toEqual(['main_reason']);
    expect(missingAnswers(exitForm, { main_reason: 'salary', pay: 3, recommend: false })).toEqual([]);
  });

  it('cleanAnswers прибирає порожні тексти, лишає нулі й false', () => {
    expect(cleanAnswers({ a: ' ', b: 'x', c: false, d: 0 })).toEqual({ b: 'x', c: false, d: 0 });
  });

  it('interviewState: очікує, заповнено, відмова, бесіда, папір', () => {
    const [leaver] = interviews();
    expect(leaver.formCode).toBe(EXIT_FORM_LEAVER);
    expect(interviewState(undefined)).toBe('pending');
    expect(interviewState(leaver)).toBe('pending');
    expect(interviewState({ ...leaver, submitted: true, mode: 'self' })).toBe('filled');
    expect(interviewState({ ...leaver, submitted: true, declined: true, mode: 'conversation' })).toBe('declined');
    expect(interviewState({ ...leaver, submitted: true, mode: 'conversation' })).toBe('conversation');
    expect(interviewState({ ...leaver, submitted: true, mode: 'paper' })).toBe('paper');
  });
});
