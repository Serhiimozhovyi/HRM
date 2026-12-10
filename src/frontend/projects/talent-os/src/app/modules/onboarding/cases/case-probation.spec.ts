import { TestBed } from '@angular/core/testing';
import { OffboardingService, OnboardingService } from 'api';
import { Router } from '@angular/router';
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
    resetOnboardingDecision: vi.fn(() => of(card())),
    getOnboardingFeedback: vi.fn(() => of({
      decisions: [{ readiness: 4, decision: 'passed', revokedAt: null }, { readiness: 2, decision: 'extended', revokedAt: '2027-03-02T10:00:00Z' }],
      responses: [{ day: 30, formCode: 'manager-30', respondent: 'manager', answers: { q: 4 }, onPaper: false }],
    })),
    getOnboardingForm: vi.fn(() => of({ code: 'manager-30', version: 1, title: 'a', respondent: 'manager', questions: [{ key: 'q', text: 'Якість', type: 'scale5', required: true }] })),
  };

  const exitApi = { createExitCaseFromOnboarding: vi.fn(() => of({ id: 'e-new' })) };

  function setup(perms: string[], over: Parameters<typeof card>[0]) {
    Object.values(api).forEach((f) => f.mockClear());
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: OnboardingService, useValue: api }, { provide: OffboardingService, useValue: exitApi }] });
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
    const base = { status: 'completed', decision, canManage: true, checkpoints: [checkpoint({ forms: ['employee-7'] })] };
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

  it('кадровик скидає непідтверджене рішення з підтвердженням; без права керувати справою — ні скидання, ні «наказ оформлено»', async () => {
    const decision = { id: 'd1', decision: 'extended', decidedAt: '2027-03-01T10:00:00Z', acknowledged: false, newEndDate: '2027-05-01', orderTaskId: null };
    const recruiter = setup(['onboarding.probation.ack', 'onboarding.case.write'], { status: 'extended', decision, paperMode: true, checkpoints: [checkpoint({ forms: ['employee-7'] })] });
    await recruiter.fixture.whenStable();
    expect(recruiter.el.querySelector('[data-test="decision-reset"]')).toBeNull();
    expect(recruiter.el.querySelector('[data-test="ack"]')).toBeNull();
    expect(recruiter.el.querySelector('[data-test="fill-employee-7"]')).toBeNull();

    TestBed.resetTestingModule();
    const { fixture, el } = setup(['onboarding.probation.ack', 'onboarding.case.manage'], { status: 'extended', decision, canManage: true });
    await fixture.whenStable();
    (el.querySelector('[data-test="decision-reset"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.resetOnboardingDecision).not.toHaveBeenCalled();
    (document.querySelector('[data-test="reason-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.resetOnboardingDecision).toHaveBeenCalledWith({ id: 'c1' });
  });

  it('після «наказ оформлено» рішення змінити не можна', async () => {
    const decision = { id: 'd1', decision: 'passed', decidedAt: '2027-03-01T10:00:00Z', acknowledged: true, newEndDate: null, orderTaskId: null };
    const { fixture, el } = setup(['onboarding.probation.decide', 'onboarding.probation.ack'], { status: 'completed', decision, canManage: true });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="decide-passed"]')).toBeNull();
    expect(el.querySelector('[data-test="ack-done"]')).not.toBeNull();
    expect(el.querySelector('[data-test="ack"]')).toBeNull();
    expect(el.querySelector('[data-test="decision-reset"]')).toBeNull();
  });

  it('feedback: відповіді завантажуються за кнопкою (журнал доступу), готовність — з чинного (не скинутого) рішення', async () => {
    const { fixture, el } = setup(['onboarding.probation.decide'], { status: 'probation', canSeeFeedback: true });
    await fixture.whenStable();
    expect(api.getOnboardingFeedback).not.toHaveBeenCalled();
    (el.querySelector('[data-test="feedback-load"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.getOnboardingFeedback).toHaveBeenCalledWith({ id: 'c1' });
    expect(el.querySelector('[data-test="feedback"]')?.textContent).toContain('Якість');
    expect(el.querySelector('[data-test="readiness"]')?.textContent).toContain('4 / 5');
  });

  it('дострокове завершення після «наказ оформлено»: кадровик створює справу звільнення й переходить до неї; без права — кнопки немає', async () => {
    exitApi.createExitCaseFromOnboarding.mockClear();
    const decision = { id: 'd1', decision: 'terminated_early', decidedAt: '2027-03-01T10:00:00Z', acknowledged: true, newEndDate: null, orderTaskId: null };
    const none = setup(['onboarding.probation.ack'], { status: 'terminated', decision, canManage: true });
    await none.fixture.whenStable();
    expect(none.el.querySelector('[data-test="create-exit"]')).toBeNull();
    TestBed.resetTestingModule();

    const { fixture, el } = setup(['onboarding.probation.ack', 'offboarding.case.manage'], { status: 'terminated', decision, canManage: true });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await fixture.whenStable();
    (el.querySelector('[data-test="create-exit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(exitApi.createExitCaseFromOnboarding).toHaveBeenCalledWith({ onboardingCaseId: 'c1' });
    expect(nav).toHaveBeenCalledWith(['/offboarding', 'e-new']);
  });

  it('справа звільнення не пропонується, якщо рішення не «достроково» або наказ ще не оформлено', async () => {
    const mk = (d: string, acknowledged: boolean) => ({ id: 'd1', decision: d, decidedAt: '2027-03-01T10:00:00Z', acknowledged, newEndDate: null, orderTaskId: null });
    const a = setup(['onboarding.probation.ack', 'offboarding.case.manage'], { status: 'completed', decision: mk('passed', true), canManage: true });
    await a.fixture.whenStable();
    expect(a.el.querySelector('[data-test="create-exit"]')).toBeNull();
    TestBed.resetTestingModule();
    const b = setup(['onboarding.probation.ack', 'offboarding.case.manage'], { status: 'terminated', decision: mk('terminated_early', false), canManage: true });
    await b.fixture.whenStable();
    expect(b.el.querySelector('[data-test="create-exit"]')).toBeNull();
  });
});
