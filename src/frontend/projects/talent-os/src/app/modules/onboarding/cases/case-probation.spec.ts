import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { card, checkpoint, reference } from '../../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from '../onboarding-features';
import { CaseProbation, buildBlocks } from './case-probation';

const t = (k: string) => (k === 'app.yes' ? 'Так' : k === 'app.no' ? 'Ні' : k);

describe('buildBlocks', () => {
  it('складає таблицю «питання × респондент» за днем', () => {
    const forms = [
      { code: 'manager-30', version: 1, title: 'a', respondent: 'manager', questions: [{ key: 'q', text: 'Якість', type: 'scale5', required: true }] },
      { code: 'employee-30', version: 1, title: 'b', respondent: 'employee', questions: [{ key: 'q', text: 'Якість', type: 'scale5', required: true }, { key: 'tools', text: 'Інструменти', type: 'yes_no', required: false }] },
    ];
    const fb = {
      decisions: [],
      responses: [
        { day: 30, formCode: 'manager-30', respondent: 'manager', answers: { q: 4 }, onPaper: false },
        { day: 30, formCode: 'employee-30', respondent: 'employee', answers: { q: 5, tools: false }, onPaper: true },
      ],
    };
    const [block] = buildBlocks(fb as never, forms as never, t);
    expect(block.day).toBe(30);
    expect(block.columns).toEqual(['manager', 'employee']);
    expect(block.rows[0]).toEqual({ text: 'Якість', cells: { manager: '4/5', employee: '5/5' } });
    expect(block.rows[1].cells['employee']).toBe('Ні');
    expect(block.rows.at(-1)?.text).toBe('onboarding.feedback.paperMark');
  });
});

describe('CaseProbation', () => {
  const api = {
    markOnboardingMeeting: vi.fn(() => of(checkpoint())),
    acknowledgeOnboardingDecision: vi.fn(() => of(card())),
    getOnboardingFeedback: vi.fn(() => of({
      decisions: [{ readiness: 4, decision: 'passed' }],
      responses: [{ day: 30, formCode: 'manager-30', respondent: 'manager', answers: { q: 4 }, onPaper: false }],
    })),
    getOnboardingForm: vi.fn(() => of({ code: 'manager-30', version: 1, title: 'a', respondent: 'manager', questions: [{ key: 'q', text: 'Якість', type: 'scale5', required: true }] })),
  };

  function setup(perms: string[], over: Parameters<typeof card>[0]) {
    Object.values(api).forEach((f) => f.mockClear());
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: OnboardingService, useValue: api }] });
    TestBed.inject(OnboardingFeatures).reference.set(reference());
    const fixture = TestBed.createComponent(CaseProbation);
    fixture.componentRef.setInput('card', card(over));
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('керівник бачить кнопки рішення й день N з 90; точки показують анкети та зустрічі', async () => {
    const { fixture, el } = setup(['onboarding.probation.decide'], {
      status: 'probation', dayNumber: 51, checkpoints: [checkpoint({ id: 'cp30', day: 30, forms: ['manager-30', 'employee-30'], submittedForms: ['employee-30'], meetingWith: 'manager' })],
    });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="day"]')?.textContent).toContain('51 / 90');
    expect(el.querySelector('[data-test="decide-passed"]')).not.toBeNull();
    expect(el.querySelector('[data-test="decide-extended"]')).not.toBeNull();
    expect(el.querySelector('[data-test="decide-terminated"]')).not.toBeNull();
    expect(el.querySelector('[data-test="fill-manager-30"]')).not.toBeNull();
    expect(el.querySelector('[data-test="fill-employee-30"]')).toBeNull();
    expect(el.querySelector('[data-test="meeting-held"]')).not.toBeNull();
  });

  it('кадровик: паперова анкета лише в паперовому режимі; «наказ оформлено» після рішення', async () => {
    const decision = { id: 'd1', decision: 'passed', decidedAt: '2027-03-01T10:00:00Z', acknowledged: false, newEndDate: null, orderTaskId: null };
    const base = { status: 'completed', decision, checkpoints: [checkpoint({ forms: ['employee-7'] })] };
    const off = setup(['onboarding.probation.ack', 'onboarding.case.write'], { ...base, paperMode: false });
    await off.fixture.whenStable();
    expect(off.el.querySelector('[data-test="fill-employee-7"]')).toBeNull();
    expect(off.el.querySelector('[data-test="decide-passed"]')).toBeNull();

    TestBed.resetTestingModule();
    const { fixture, el } = setup(['onboarding.probation.ack', 'onboarding.case.write'], { ...base, paperMode: true });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="fill-employee-7"]')?.textContent).toContain('внести паперову');
    (el.querySelector('[data-test="ack"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.acknowledgeOnboardingDecision).toHaveBeenCalledWith({ id: 'c1', body: { fileId: null } });
  });

  it('після «наказ оформлено» рішення змінити не можна', async () => {
    const decision = { id: 'd1', decision: 'passed', decidedAt: '2027-03-01T10:00:00Z', acknowledged: true, newEndDate: null, orderTaskId: null };
    const { fixture, el } = setup(['onboarding.probation.decide', 'onboarding.probation.ack'], { status: 'completed', decision });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="decide-passed"]')).toBeNull();
    expect(el.querySelector('[data-test="ack-done"]')).not.toBeNull();
    expect(el.querySelector('[data-test="ack"]')).toBeNull();
  });

  it('feedback: відповіді завантажуються за кнопкою (журнал доступу), готовність береться з рішення', async () => {
    const { fixture, el } = setup(['onboarding.probation.decide'], { status: 'probation', canSeeFeedback: true });
    await fixture.whenStable();
    expect(api.getOnboardingFeedback).not.toHaveBeenCalled();
    (el.querySelector('[data-test="feedback-load"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.getOnboardingFeedback).toHaveBeenCalledWith({ id: 'c1' });
    expect(el.querySelector('[data-test="feedback"]')?.textContent).toContain('Якість');
    expect(el.querySelector('[data-test="readiness"]')?.textContent).toContain('4 / 5');
  });
});
