import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService, OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MyDay } from './my-day';

const task = (id: string, o: object = {}) => ({ taskId: id, title: `Задача ${id}`, status: 'open', dueDate: '2026-12-20', overdue: false, ...o });
const plan = (o: object = {}) => ({ hasPlan: true, status: 'probation', dayNumber: 12, paperMode: false, forms: [], tasks: [
  task('a', { dueDate: '2026-12-30' }), task('b', { overdue: true, dueDate: '2026-12-10' }), task('c', { status: 'done' }), task('d', { status: 'not_needed' }),
], ...o });
const learning = (o: object = {}) => ({ linked: true, nextEvent: null, mandatoryTypes: [], mandatory: [], recommended: [], programs: [], completed: [], ...o });

async function mount(p: unknown, l: unknown, perms = ['onboarding.my-plan', 'development.learning.self'], alone = false) {
  const getMyOnboardingPlan = vi.fn(() => (p instanceof Error ? throwError(() => p) : of(p)));
  const getMyLearning = vi.fn(() => (l instanceof Error ? throwError(() => l) : of(l)));
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
    { provide: OnboardingService, useValue: { getMyOnboardingPlan } }, { provide: DevelopmentService, useValue: { getMyLearning } }] });
  const f = TestBed.createComponent(MyDay);
  f.componentRef.setInput('alone', alone);
  await f.whenStable();
  return { el: f.nativeElement as HTMLElement, getMyLearning };
}
const texts = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll(sel)).map((x) => x.textContent!.trim());

describe('MyDay', () => {
  it('план: день, прогрес без «не потрібно» і найближчі задачі за строком', async () => {
    const { el } = await mount(plan(), learning());
    expect(el.querySelector('[data-test="home-my-plan"]')!.textContent).toContain('День 12');
    expect(el.textContent).toContain('виконано 1 з 3');
    expect(texts(el, '[data-test="my-plan-item"]')).toEqual(['Задача b', 'Задача a']);
    expect(el.querySelector('[data-test="home-my-learning"]')).toBeNull();
  });

  it('навчання: спершу прострочене; чинне й те, на що вже записано, не показує', async () => {
    const type = (id: string, state: string, nextEventAt: string | null = null) => ({ courseId: id, courseTitle: id, state, validUntil: null, nextEventAt });
    const { el } = await mount({ hasPlan: false }, learning({ mandatoryTypes: [type('Чинне', 'valid'), type('Бракує', 'missing'), type('Записано', 'missing', '2026-12-28T08:00:00Z'), type('Сплив', 'expired')] }));
    expect(texts(el, '[data-test="my-learning-item"]')).toEqual(['Сплив', 'Бракує']);
    expect(el.querySelector('[data-test="home-my-plan"]')).toBeNull();
  });

  it('збій чи завершена адаптація: карток немає, головна ціла; без права запиту немає', async () => {
    const a = await mount(plan({ status: 'completed' }), new Error('x'));
    expect(a.el.querySelectorAll('section').length).toBe(0);
    TestBed.resetTestingModule();
    const b = await mount(plan(), learning(), ['onboarding.my-plan']);
    expect(b.getMyLearning).not.toHaveBeenCalled();
  });

  it('головна без інших блоків і без справ — пояснення, а не порожня сторінка', async () => {
    const { el } = await mount({ hasPlan: false }, learning(), undefined, true);
    expect(el.querySelector('[data-test="my-day-empty"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect((await mount(plan(), learning(), undefined, true)).el.querySelector('[data-test="my-day-empty"]')).toBeNull();
  });
});
