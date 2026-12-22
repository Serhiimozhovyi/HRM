import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ManagerTraining } from '../manager/manager-training';
import { ManagerScope } from '../manager/manager-common';
import { MyLearning, safeUrl } from './my-learning';

async function render<T>(component: new () => T, api: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.learning.self', 'development.team.read']), { provide: DevelopmentService, useValue: { listMyTrainingRatings: () => of([]), ...api } }],
  });
  const fixture = TestBed.createComponent(component);
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement };
}
const $ = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-test="${id}"]`);
const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const status = (s: number, error?: unknown) => throwError(() => new HttpErrorResponse({ status: s, error }));

describe('Моє навчання', () => {
  const none = { linked: true, name: 'Тест', position: 'Агроном', mandatory: [], recommended: [], completed: [], overdueCount: 0, programs: [], mandatoryTypes: [], nextEvent: null };
  const type = { courseId: 'c1', courseTitle: 'Охорона праці', state: 'expired', lastCompletedOn: '2025-11-01', validUntil: '2026-11-01', periodicityMonths: 12, nextEventAt: '2026-12-28T07:00:00Z' };
  const event = { id: 'e1', courseTitle: 'Охорона праці', startsAt: '2026-12-28T07:00:00Z', endsAt: '2026-12-28T11:00:00Z', status: 'planned', location: 'Клас 1', onlineLinkText: 'https://meet.example.com/x', responsibleName: 'Вигаданий Тест' };

  it('наступний захід за київським часом і види зі строком дії', async () => {
    const { el } = await render(MyLearning, { getMyLearning: () => of({ ...none, nextEvent: event, mandatoryTypes: [type, { ...type, courseId: 'c2', state: 'valid', validUntil: null, nextEventAt: null }] }) });
    expect(text($(el, 'mine-next'))).toContain('28.12.2026, 09:00 – 13:00');
    expect($(el, 'mine-next-link')?.getAttribute('href')).toBe('https://meet.example.com/x');
    expect(text($(el, 'mine-types'))).toContain('Строк сплив');
    expect(text($(el, 'mine-types'))).toContain('безстроково');
  });

  it('адреса не https — лише текст', () => {
    expect(safeUrl('javascript:alert(1)')).toBeNull();
    expect(safeUrl('Teams, кімната 5')).toBeNull();
    expect(safeUrl('https://zoom.example.com/j/1 код 456')).toBeNull();
    expect(safeUrl(' https://lms.example.com ')).toBe('https://lms.example.com');
  });

  it('рекомендований курс можна почати, список перечитується', async () => {
    const a = { id: 'a1', courseTitle: 'Excel', status: 'assigned', displayStatus: 'assigned', dueOn: null, courseUrl: null };
    const get = vi.fn(() => of({ ...none, recommended: [a] }));
    const startMyLearning = vi.fn(() => of(a));
    const { el } = await render(MyLearning, { getMyLearning: get, startMyLearning });
    $(el, 'mine-start')?.click();
    expect(startMyLearning).toHaveBeenCalledWith({ id: 'a1' });
    expect(get).toHaveBeenCalledTimes(2);
  });

  it.each([['mine-empty', () => of(none)], ['mine-unlinked', () => of({ ...none, linked: false })], ['mine-off', () => status(404)], ['mine-failed', () => status(500)]])('стан %s', async (id, get) => {
    const { el } = await render(MyLearning, { getMyLearning: get });
    expect($(el, id)).not.toBeNull();
  });
});

describe('Навчання в кабінеті керівника', () => {
  const data = {
    year: 2026, calculatedAt: '2026-12-01T08:00:00Z', people: 4, need: 5, done: 2, percent: 40, enrolled: 1, expired: 1, never: 2, eventsTotal: 1,
    rows: [{ courseId: 'c1', courseTitle: 'Охорона праці', need: 5, done: 2, enrolled: 1, expired: 1, never: 2 }],
    events: [{ id: 'e1', courseTitle: 'Охорона праці', startsAt: '2026-12-28T07:00:00Z', endsAt: '2026-12-28T11:00:00Z', status: 'planned', location: null, participants: 3 }],
  };

  it('плитки, види, заходи; зміна підрозділу перечитує дані', async () => {
    const get = vi.fn<(p: unknown) => unknown>(() => of(data));
    const { fixture, el } = await render(ManagerTraining, { getTeamMandatoryTraining: get });
    expect(text($(el, 'tr-need'))).toContain('40 %');
    expect(text($(el, 'tr-events'))).toContain('28.12.2026, 09:00');
    TestBed.inject(ManagerScope).select('d2');
    await fixture.whenStable();
    expect(get.mock.lastCall?.[0]).toEqual({ departmentId: 'd2' });
  });

  it('без розрахунку — пояснення; вимкнений розділ і чужий підрозділ різні', async () => {
    const { el } = await render(ManagerTraining, { getTeamMandatoryTraining: () => of({ ...data, calculatedAt: null, rows: [] }) });
    expect($(el, 'tr-no-calc')).not.toBeNull();
    expect($(el, 'tr-need')).toBeNull();
  });
  it('404', async () => {
    expect($((await render(ManagerTraining, { getTeamMandatoryTraining: () => status(404) })).el, 'training-off')).not.toBeNull();
    TestBed.resetTestingModule();
    expect($((await render(ManagerTraining, { getTeamMandatoryTraining: () => status(404, { code: 'department_not_found' }) })).el, 'training-failed')).not.toBeNull();
  });
});
