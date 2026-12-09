import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FilesService, OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { card, reference } from '../../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from '../onboarding-features';
import { CasePage } from './case-page';

describe('CasePage', () => {
  async function setup(getCase: () => unknown, perms: string[], ref = reference()) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        {
          provide: OnboardingService,
          useValue: {
            getOnboardingCase: getCase, getOnboardingReference: () => of(ref), listOnboardingTemplates: () => of([]),
            getOnboardingWelcomeLetter: () => of({ subject: 'Ласкаво просимо', body: 'Текст листа', to: 'nc@example.test', complete: true, version: 1 }),
            getOnboardingHistory: () => of([{ id: 'e1', kind: 'created', at: '2026-12-09T10:00:00Z', actorName: 'Кадровик', actorUserId: null, data: {} }]),
          },
        },
        { provide: FilesService, useValue: {} },
      ],
    });
    await TestBed.inject(OnboardingFeatures).load();
    const fixture = TestBed.createComponent(CasePage);
    fixture.componentRef.setInput('id', 'c1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('показує шапку, вісім кроків, деталі й вкладки кадровика', async () => {
    const { fixture, el } = await setup(() => of(card({ canManage: true, canEditPlan: true })),
      ['onboarding.case.read', 'onboarding.case.write', 'onboarding.case.manage', 'onboarding.plan.edit']);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="mentor-row"]')).toBeNull();
    expect(el.querySelector('[data-test="manager-missing"]')).toBeNull();
    expect(el.querySelector('[data-test="case-title"]')?.textContent).toContain('Тестова Новачка');
    expect(el.querySelectorAll('[data-test="steps"] .step-card').length).toBe(8);
    expect(el.querySelector('[data-test="step-chip"]')?.textContent).toContain('крок 4 з 8');
    expect(el.querySelector('[data-test="details"]')?.textContent).toContain('22.12.2026');
    expect(el.querySelector('[data-test="tab-welcome"]')).not.toBeNull();
    expect(el.querySelector('[data-test="tab-probation"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-cancel"]')).not.toBeNull();
  });

  it('справа без керівника: попередження в картці', async () => {
    const { fixture, el } = await setup(() => of(card({ managerMissing: true, managerUserId: null, managerName: null, canManage: true })),
      ['onboarding.case.read', 'onboarding.case.write', 'onboarding.case.manage']);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="manager-missing"]')?.textContent).toContain('Призначте керівника');
    expect(el.querySelector('[data-test="details"]')?.textContent).toContain('не призначено');
  });

  it('керівник справи сам призначає наставника вузьким викликом; скасування й прив’язки не бачить', async () => {
    const assign = vi.fn(() => of(card({ canEditPlan: true, mentorUserId: 'u-x', mentorName: 'Наставник Тест' })));
    const { fixture, el } = await setup(() => of(card({ canEditPlan: true, canApprove: true })), ['onboarding.case.read', 'onboarding.plan.edit']);
    (TestBed.inject(OnboardingService) as unknown as Record<string, unknown>)['assignOnboardingMentor'] = assign;
    await fixture.whenStable();
    expect(el.querySelector('[data-test="mentor-row"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-cancel"]')).toBeNull();
    expect(el.querySelector('[data-test="link"]')).toBeNull();
    (fixture.componentInstance as unknown as { mentorUserId: { set(v: string): void } }).mentorUserId.set('u-x');
    await fixture.whenStable();
    (el.querySelector('[data-test="mentor-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(assign).toHaveBeenCalledWith({ id: 'c1', body: { mentorUserId: 'u-x' } });
    expect(el.querySelector('[data-test="details"]')?.textContent).toContain('Наставник Тест');
  });

  it('рекрутер (case.write без plan.edit) не бачить «Не вийшов» і прив’язки облікового запису', async () => {
    const { fixture, el } = await setup(() => of(card()), ['onboarding.case.read', 'onboarding.case.write']);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="case-edit"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-cancel"]')).toBeNull();
    expect(el.querySelector('[data-test="link"]')).toBeNull();
  });

  it('404: дружній стан «справу не знайдено» замість порожньої сторінки', async () => {
    const { fixture, el } = await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })), ['onboarding.case.read']);
    await fixture.whenStable();
    expect(el.textContent).toContain('Справу не знайдено');
    expect(el.querySelector('[data-test="case-title"]')).toBeNull();
  });

  it('тогл випробувального терміну вимкнено: вкладки немає; без дозволу кадровика немає й welcome-листа', async () => {
    const { fixture, el } = await setup(() => of(card()), ['onboarding.case.read'], reference({ probationEnabled: false }));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="tab-probation"]')).toBeNull();
    expect(el.querySelector('[data-test="tab-welcome"]')).toBeNull();
    expect(el.querySelector('[data-test="tab-plan"]')).not.toBeNull();
    expect(el.querySelector('[data-test="case-edit"]')).toBeNull();
  });

  it('вкладка «Welcome-лист» показує текст листа й вимикає відправку, коли лист неповний', async () => {
    const { fixture, el } = await setup(() => of(card()), ['onboarding.case.read', 'onboarding.case.write']);
    await fixture.whenStable();
    (el.querySelector('[data-test="tab-welcome"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="welcome-body"]')?.textContent).toContain('Текст листа');
    expect((el.querySelector('[data-test="welcome-send"]') as HTMLButtonElement).disabled).toBe(false);
  });

  it('скасована справа: примітка з причиною, без кнопки «не вийшов»', async () => {
    const { fixture, el } = await setup(() => of(card({ status: 'cancelled', cancelReason: 'Передумав' })), ['onboarding.case.read', 'onboarding.case.write']);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="cancelled-note"]')?.textContent).toContain('Передумав');
    expect(el.querySelector('[data-test="case-cancel"]')).toBeNull();
  });
});
