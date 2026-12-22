import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MonthlyReports, lastMonths } from './monthly-reports';
import { TrainingDashboard } from './training-dashboard';

const stat = { plannedPeople: 2, plannedParticipations: 3, attendedPeople: 2, attendedParticipations: 3, hours: 12, briefedPeople: 1, briefedParticipations: 1, briefingHours: 0.5, outsideCount: 3 };

function render<T>(component: new () => T, api: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.events.report']), { provide: DevelopmentService, useValue: api }],
  });
  const fixture = TestBed.createComponent(component);
  return { fixture, el: fixture.nativeElement as HTMLElement };
}
const $ = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-test="${id}"]`);
function choose(el: HTMLElement, id: string, value: string) {
  const select = $(el, id) as HTMLSelectElement;
  select.value = value;
  select.dispatchEvent(new Event('change'));
}

describe('Дашборд навчання', () => {
  const data = {
    from: '2026-12-01', to: '2026-12-31', need: { calculatedAt: null, people: 3, need: 3, done: 2, percent: 66 }, total: stat,
    events: { planned: 1, inProgress: 0, done: 2, cancelled: 1, rescheduled: 1, briefings: 1 },
    byEnterprise: [{ name: 'Вигадане', stat, need: 3, needDone: 2, percent: 66 }], byCluster: [{ name: null, stat, need: 3, needDone: 2, percent: 66 }],
    byFunction: [], byCategory: [], byCourse: [], partial: true,
    options: { enterprises: [{ id: 'e1', name: 'Вигадане' }], functions: [{ value: 'production', label: 'Виробництво' }], categories: [], courses: [] },
  };

  it('показує людей і участі окремо, невизначений кластер і позначку неповної області', async () => {
    const { fixture, el } = render(TrainingDashboard, { getTrainingDashboard: vi.fn(() => of(data)) });
    await fixture.whenStable();
    expect($(el, 'db-need')?.textContent).toContain('66 %');
    expect($(el, 'db-planned')?.textContent).toContain('Участей: 3');
    expect($(el, 'db-cut-cluster')?.textContent).toContain('не визначено');
    expect($(el, 'db-cut-function')).toBeNull();
    expect($(el, 'db-range')?.textContent).toContain('лише підрозділи вашої області');
  });

  it('квартал, місяць і фільтри йдуть у запит', async () => {
    const get = vi.fn(() => of(data));
    const { fixture, el } = render(TrainingDashboard, { getTrainingDashboard: get });
    await fixture.whenStable();
    choose(el, 'db-period', 'q2');
    expect(get).toHaveBeenLastCalledWith(expect.objectContaining({ quarter: 2 }));
    choose(el, 'db-period', 'm12');
    expect(get).toHaveBeenLastCalledWith({ year: expect.any(Number), month: 12 });
    choose(el, 'db-function', 'production');
    expect(get).toHaveBeenLastCalledWith(expect.objectContaining({ month: 12, function: 'production' }));
  });

  it('404 — розділ вимкнено', async () => {
    const { fixture, el } = render(TrainingDashboard, { getTrainingDashboard: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect($(el, 'db-off')).not.toBeNull();
  });
});

describe('Місячні звіти', () => {
  const report = { month: '2026-11', version: 2, generatedAt: '2026-12-02T06:00:00Z', byJob: true, corrected: true, totals: { events: 3, done: 2, cancelled: 1, rescheduled: 0, briefings: 1, stat } };

  it('виправлена версія позначена; формування за обраний місяць', async () => {
    const regenerate = vi.fn(() => of(report));
    const { fixture, el } = render(MonthlyReports, {
      listMonthlyTrainingReports: vi.fn(() => of({ items: [report], canDownload: true, canGenerate: true })), regenerateMonthlyTrainingReport: regenerate,
    });
    await fixture.whenStable();
    expect($(el, 'mr-list')?.textContent).toContain('11.2026');
    expect($(el, 'mr-list')?.textContent).toContain('виправлено');
    expect($(el, 'mr-download')).not.toBeNull();
    const month = ($(el, 'mr-month') as HTMLSelectElement).options[1].value;
    choose(el, 'mr-month', month);
    $(el, 'mr-generate')!.click();
    expect(regenerate).toHaveBeenCalledWith({ month });
  });

  it('область вужча за «все» — без файлу й формування, з поясненням', async () => {
    const { fixture, el } = render(MonthlyReports, { listMonthlyTrainingReports: vi.fn(() => of({ items: [{ ...report, totals: null }], canDownload: false, canGenerate: false })) });
    await fixture.whenStable();
    expect($(el, 'mr-narrow')).not.toBeNull();
    expect($(el, 'mr-download')).toBeNull();
    expect($(el, 'mr-generate')).toBeNull();
  });

  it('попередні місяці переходять через рік', () => {
    expect(lastMonths('2027-01-15', 3)).toEqual(['2026-12', '2026-11', '2026-10']);
  });
});
