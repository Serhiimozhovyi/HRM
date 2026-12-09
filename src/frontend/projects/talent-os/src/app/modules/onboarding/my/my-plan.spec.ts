import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { checkpoint, queueTask } from '../../../../testing/onboarding-fixtures';
import { OnboardingFeatures } from '../onboarding-features';
import { MyPlan } from './my-plan';

const plan = (over: Record<string, unknown> = {}) => ({
  hasPlan: true, caseId: 'c1', status: 'probation', positionName: 'Агроном', departmentName: 'Відділ', startDate: '2026-12-22', firstDayTime: '09:00:00',
  workAddress: 'вул. Вигадана, 1', meetBy: 'Наставник', probationEndDate: '2027-03-21', dayNumber: 7, paperMode: false, decisionResult: null, newEndDate: null,
  tasks: [queueTask({ taskId: 'n1', title: 'Прочитати правила', category: 'learning' })], checkpoints: [checkpoint()],
  forms: [{ checkpointId: 'cp7', day: 7, dueDate: '2026-12-29', formCode: 'employee-7', submitted: false, title: 'Анкета' }],
  contacts: [{ role: 'manager', name: 'Керівник Тест', email: 'm@example.test' }, { role: 'hr', name: 'Кадровик Тест', email: null }], ...over,
});

describe('MyPlan', () => {
  async function setup(get: () => unknown) {
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['onboarding.my-plan']),
        { provide: OnboardingService, useValue: { getMyOnboardingPlan: get, listMyMentees: () => of([]), completeOnboardingTask: vi.fn(() => of({})), uploadOnboardingTaskFile: vi.fn(), getOnboardingForm: vi.fn() } }],
    });
    await TestBed.inject(OnboardingFeatures).load();
    const fixture = TestBed.createComponent(MyPlan);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('вітає, показує день, задачі, анкети, точки й контакти', async () => {
    const { el } = await setup(() => of(plan()));
    expect(el.querySelector('[data-test="hero"]')?.textContent).toContain('Ласкаво просимо до команди');
    expect(el.querySelector('[data-test="hero"]')?.textContent).toContain('22.12.2026');
    expect(el.querySelector('[data-test="my-day"]')?.textContent).toContain('7');
    expect(el.querySelector('[data-test="my-tasks"]')?.textContent).toContain('Прочитати правила');
    expect(el.querySelector('[data-test="my-forms"]')?.textContent).toContain('Анкета працівника, 7 днів');
    expect(el.querySelector('[data-test="my-fill-employee-7"]')).not.toBeNull();
    expect(el.querySelector('[data-test="my-checkpoints"]')?.textContent).toContain('День 7');
    expect(el.querySelector('[data-test="my-contacts"]')?.textContent).toContain('Керівник Тест');
  });

  it('паперовий режим: анкету не заповнюємо, пояснення замість кнопки', async () => {
    const { el } = await setup(() => of(plan({ paperMode: true })));
    expect(el.querySelector('[data-test="my-fill-employee-7"]')).toBeNull();
    expect(el.querySelector('[data-test="my-forms"]')?.textContent).toContain('на папері');
  });

  it('без справи — порожній стан зі зверненням до кадровика; після рішення — результат', async () => {
    const empty = await setup(() => of({ hasPlan: false, tasks: [], checkpoints: [], forms: [], contacts: [] }));
    expect(empty.el.textContent).toContain('Плану адаптації немає');
    expect(empty.el.textContent).toContain('Зверніться до кадровика');

    TestBed.resetTestingModule();
    const done = await setup(() => of(plan({ status: 'extended', decisionResult: 'extended', newEndDate: '2027-04-20' })));
    expect(done.el.querySelector('[data-test="my-decision"]')?.textContent).toContain('20.04.2027');
  });

  it('вимкнений кабінет (404): повідомлення, а не помилка', async () => {
    const { el } = await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(el.textContent).toContain('Розділ вимкнено');
  });
});
