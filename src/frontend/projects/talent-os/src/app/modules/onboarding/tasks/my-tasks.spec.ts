import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { queueTask } from '../../../../testing/onboarding-fixtures';
import { MyTasks } from './my-tasks';

describe('MyTasks', () => {
  const list = vi.fn();
  const complete = vi.fn(() => of({}));

  async function setup() {
    list.mockReset(); complete.mockClear();
    list.mockReturnValue(of({ items: [queueTask(), queueTask({ taskId: 'q2', title: 'Ноутбук', category: 'equipment', overdue: true, workEmail: 'nc@agro.example.test' })], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['onboarding.task.execute', 'onboarding.task.complete']),
        { provide: OnboardingService, useValue: { listOnboardingTasks: list, completeOnboardingTask: complete, uploadOnboardingTaskFile: vi.fn() } }],
    });
    const fixture = TestBed.createComponent(MyTasks);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('запитує scope=mine, показує лише мінімум полів і строки', async () => {
    const { el } = await setup();
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ scope: 'mine', status: 'open' }));
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('Тестова Новачка');
    expect(el.textContent).toContain('Агроном');
    expect(el.textContent).toContain('22.12.2026');
    expect(el.textContent).toContain('nc@agro.example.test');
    expect(el.textContent).toContain('прострочено');
    expect(el.textContent).not.toContain('personalEmail');
  });

  it('IT закриває задачу «обліковий запис» з робочим email', async () => {
    const { fixture, el } = await setup();
    (el.querySelector('[data-test="queue-complete"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const email = document.querySelector('[data-test="work-email"]') as HTMLInputElement;
    expect(email).not.toBeNull();
    email.value = 'nc@agro.example.test'; email.dispatchEvent(new Event('input'));
    (document.querySelector('[data-test="complete-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(complete).toHaveBeenCalledWith({ id: 'q1', body: { comment: null, fileId: null, workEmail: 'nc@agro.example.test' } });
    expect(list.mock.calls.length).toBeGreaterThan(2); // перезавантаження черги після виконання
  });

  it('виконавець додає документ до виконаного пункту, де його бракує', async () => {
    const { fixture, el } = await setup();
    expect(el.querySelector('[data-test="queue-document-add"]')).toBeNull();
    list.mockReturnValue(of({ items: [queueTask({ status: 'done', documentRequired: true, documentMissing: true })], nextCursor: null }));
    const s = el.querySelector('[data-test="tasks-status"]') as HTMLSelectElement;
    s.value = 'done'; s.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    (el.querySelector('[data-test="queue-document-add"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(document.querySelector('[data-test="document-paper"]')).not.toBeNull();
  });

  it('фільтр «Виконані» перезавантажує чергу зі статусом done', async () => {
    const { fixture, el } = await setup();
    const s = el.querySelector('[data-test="tasks-status"]') as HTMLSelectElement;
    s.value = 'done'; s.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ scope: 'mine', status: 'done', cursor: undefined }));
  });

  it('задачі звільнення в тій самій черзі: позначка процесу й останній день замість дати виходу', async () => {
    list.mockReset();
    list.mockReturnValue(of({ items: [
      queueTask(),
      queueTask({ taskId: 'q3', title: 'Вимкнути обліковий запис і пошту', category: 'access_revoke', process: 'offboarding', startDate: null, lastDay: '2026-12-30', workEmail: null, newcomerName: 'Тестова Звільнена' }),
    ], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['onboarding.task.execute', 'onboarding.task.complete']),
        { provide: OnboardingService, useValue: { listOnboardingTasks: list, completeOnboardingTask: complete, uploadOnboardingTaskFile: vi.fn() } }],
    });
    const fixture = TestBed.createComponent(MyTasks);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-test="queue-process-onboarding"]')?.textContent).toContain('Адаптація');
    const exit = el.querySelector('[data-test="queue-process-offboarding"]');
    expect(exit?.textContent).toContain('Звільнення');
    const row = exit?.closest('tr');
    expect(row?.textContent).toContain('Тестова Звільнена');
    expect(row?.textContent).toContain('30.12.2026');
  });
});
