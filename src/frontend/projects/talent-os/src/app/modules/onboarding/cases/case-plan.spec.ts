import { TestBed } from '@angular/core/testing';
import { FilesService, OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { card, reference, task } from '../../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from '../onboarding-features';
import { CasePlan } from './case-plan';

describe('CasePlan', () => {
  const api = {
    approveOnboardingTask: vi.fn(() => of(task({ status: 'open' }))),
    rejectOnboardingTask: vi.fn(() => of(task({ status: 'rejected' }))),
    skipOnboardingTask: vi.fn(() => of(task({ status: 'not_needed' }))),
    listOnboardingTemplates: vi.fn(() => of([])),
  };

  function setup(perms: string[], tasks = [task()], status = 'preboarding', flags: Record<string, boolean> = {}) {
    Object.values(api).forEach((f) => f.mockClear());
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(perms), { provide: OnboardingService, useValue: api }, { provide: FilesService, useValue: {} }],
    });
    TestBed.inject(OnboardingFeatures).reference.set(reference());
    const fixture = TestBed.createComponent(CasePlan);
    fixture.componentRef.setInput('card', card({ status, tasks, ...flags }));
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    return { fixture, el: fixture.nativeElement as HTMLElement, changed };
  }

  it('групує за фазами, показує виконавця, строк і статус', async () => {
    const { fixture, el } = setup([], [
      task(), task({ id: 't2', category: 'meeting', phase: 'first_day', title: 'Знайомство з командою', assigneeKind: 'mentor', assigneeName: 'Наставник Тест', status: 'done', doneByName: 'Наставник Тест', doneAt: '2026-12-22T08:00:00Z' }),
    ]);
    await fixture.whenStable();
    expect(el.querySelectorAll('section[data-test^="group-"]').length).toBe(2);
    expect(el.textContent).toContain('До виходу');
    expect(el.textContent).toContain('Перший день');
    expect(el.textContent).toContain('ІТ');
    expect(el.textContent).toContain('20.12.2026');
    expect(el.textContent).toContain('Виконано');
    expect(el.textContent).toContain('Наставник: Наставник Тест');
  });

  it('перемикає групування «за виконавцями»', async () => {
    const { fixture, el } = setup([], [task(), task({ id: 't3', assigneeRole: 'facilities', title: 'Робоче місце', category: 'workplace' })]);
    await fixture.whenStable();
    (el.querySelector('[data-test="group-executor"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="group-role-it_admin"]')).not.toBeNull();
    expect(el.querySelector('[data-test="group-role-facilities"]')).not.toBeNull();
  });

  it('керівник погоджує пункт; без дозволу кнопок погодження немає', async () => {
    const pending = task({ id: 'tp', status: 'pending_approval', category: 'access', requiresApproval: true, title: 'Доступ до 1С' });
    const none = setup([], [pending]);
    await none.fixture.whenStable();
    expect(none.el.querySelector('[data-test="task-approve"]')).toBeNull();

    // Право є, але погоджувач справи — інший (керівник справи або, без керівника, кадровик): кнопок немає.
    TestBed.resetTestingModule();
    const other = setup(['onboarding.task.approve'], [pending]);
    await other.fixture.whenStable();
    expect(other.el.querySelector('[data-test="task-approve"]')).toBeNull();

    TestBed.resetTestingModule();
    const { fixture, el, changed } = setup(['onboarding.task.approve'], [pending], 'preboarding', { canApprove: true });
    await fixture.whenStable();
    (el.querySelector('[data-test="task-approve"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.approveOnboardingTask).toHaveBeenCalledWith({ id: 'tp' });
    expect(changed).toHaveBeenCalled();
  });

  it('«не потрібно» просить підтвердження й викликає skip; зміна плану недоступна після завершення справи', async () => {
    const { fixture, el } = setup(['onboarding.plan.edit'], [task()], 'preboarding', { canEditPlan: true });
    await fixture.whenStable();
    (el.querySelector('[data-test="task-skip"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.skipOnboardingTask).not.toHaveBeenCalled();
    (document.querySelector('[data-test="reason-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.skipOnboardingTask).toHaveBeenCalledWith({ id: 't1' });

    TestBed.resetTestingModule();
    const closed = setup(['onboarding.plan.edit'], [task()], 'completed', { canEditPlan: true });
    await closed.fixture.whenStable();
    expect(closed.el.querySelector('[data-test="task-skip"]')).toBeNull();
    expect(closed.el.querySelector('[data-test="task-add"]')).toBeNull();
  });

  it('«Виконано» на картці: кадровик закриває свої задачі, керівник — свої; задачі ІТ чи наставника — ні', async () => {
    const tasks = [
      task({ id: 'hr', assigneeRole: 'hr_admin', title: 'Кадровий пункт' }),
      task({ id: 'mgr', assigneeKind: 'manager', assigneeRole: null, title: 'Пункт керівника' }),
      task({ id: 'it' }),
      task({ id: 'done', assigneeRole: 'hr_admin', status: 'done' }),
    ];
    const hr = setup(['onboarding.task.complete', 'onboarding.probation.ack', 'onboarding.task.approve'], tasks, 'preboarding', { canManage: true, canEditPlan: true, canApprove: true });
    await hr.fixture.whenStable();
    // Кадровик (теж має право погоджувати) закриває лише кадровий пункт, не пункт керівника.
    expect(hr.el.querySelectorAll('[data-test="task-complete"]').length).toBe(1);

    TestBed.resetTestingModule();
    const manager = setup(['onboarding.task.complete', 'onboarding.task.approve'], tasks, 'preboarding', { canEditPlan: true, canApprove: true });
    await manager.fixture.whenStable();
    expect(manager.el.querySelectorAll('[data-test="task-complete"]').length).toBe(1);
    (manager.el.querySelector('[data-test="task-complete"]') as HTMLButtonElement).click();
    await manager.fixture.whenStable();
    expect(document.querySelector('ui-dialog')?.textContent).toContain('Пункт керівника');
  });
});
