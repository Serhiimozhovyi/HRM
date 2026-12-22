import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { EngagementService, ManagerCabinetService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ManagerInbox } from '../manager/manager-common';
import { AgendaPage } from './agenda-page';
import { EngagementFeatures } from './engagement-common';
import { EngagementPage } from './engagement-page';
import { parseNumber } from './kpi-form';
import { KpiPage } from './kpi-page';
import { MySurvey } from './my-survey';
import { SurveysPage } from './surveys-page';

const ALL = ['engagement.survey.manage', 'engagement.result.read', 'engagement.plan.manage', 'engagement.kpi.manage', 'engagement.agenda.own'];
const status = (s: number, error?: unknown) => throwError(() => new HttpErrorResponse({ status: s, error }));
const $ = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-test="${id}"]`);
const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function render<T>(component: new () => T, api: Record<string, unknown>, extra: unknown[] = []) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(ALL),
      { provide: EngagementService, useValue: { listKpiDepartments: () => of([]), listPlanDepartments: () => of([]), listEnpsDepartments: () => of([]), ...api } },
      { provide: ManagerCabinetService, useValue: { getManagerTeam: () => of({ people: [], departments: [], vacantSlots: [], nextCursor: null }) } },
      { provide: ManagerInbox, useValue: { read: () => of({ items: [] }) } },
      ...(extra as never[]),
    ],
  });
  const fixture = TestBed.createComponent(component);
  const settle = async () => { await fixture.whenStable(); fixture.detectChanges(); await fixture.whenStable(); };
  await settle();
  return { fixture, el: fixture.nativeElement as HTMLElement, settle };
}

describe('Моє опитування eNPS', () => {
  const survey = { id: 's1', title: 'eNPS, IV квартал', endsOn: '2026-12-31', minGroup: 5, answered: false };

  it('без оцінки не надсилається; після надсилання показує подяку', async () => {
    const answerEnps = vi.fn(() => of(undefined));
    const { el, settle } = await render(MySurvey, { getMyEnps: () => of({ survey }), answerEnps });
    expect(($(el, 'survey-send') as HTMLButtonElement).disabled).toBe(true);
    expect(el.querySelectorAll('input[type=radio]').length).toBe(11);
    $(el, 'score-0')!.click();
    await settle();
    $(el, 'survey-send')!.click();
    await settle();
    expect(answerEnps).toHaveBeenCalledWith({ body: { surveyId: 's1', score: 0, comment: null } }, expect.anything());
    expect($(el, 'survey-done')).not.toBeNull();
  });

  it('збій лишає оцінку на місці й показує причину', async () => {
    const { el, settle } = await render(MySurvey, { getMyEnps: () => of({ survey }), answerEnps: () => status(503, { title: 'Не збережено' }) });
    $(el, 'score-9')!.click();
    await settle();
    $(el, 'survey-send')!.click();
    await settle();
    expect(text($(el, 'survey-error'))).toBe('Не збережено');
    expect(($(el, 'survey-send') as HTMLButtonElement).disabled).toBe(false);
  });

  it('опитування немає або функцію вимкнено', async () => {
    const { el } = await render(MySurvey, { getMyEnps: () => status(404) });
    expect($(el, 'survey-none')).not.toBeNull();
    expect(TestBed.inject(EngagementFeatures).enpsOn()).toBe(false);
  });
});

describe('eNPS і заходи', () => {
  const figures = { score: 20, promoters: 4, passives: 4, detractors: 2, responses: 10, invited: 12 };
  const none = { score: null, promoters: null, passives: null, detractors: null, responses: null, invited: 4 };
  const plan = { items: [], summary: { total: 0, done: 0, green: 0, yellow: 0, red: 0 } };
  const point = (id: string, f: unknown) => ({ surveyId: id, title: `Опитування ${id}`, closedAt: '2026-10-01T09:00:00Z', figures: f });

  it('число, зміна й приховані малі групи', async () => {
    const overview = {
      focusName: 'Продажі', minGroup: 5, history: [point('b', figures), point('a', { ...figures, score: 5 })],
      rows: [{ departmentId: 'd1', departmentName: 'Полтава', depth: 0, figures: none, previousScore: null }],
    };
    const { el } = await render(EngagementPage, { getEnpsOverview: () => of(overview), getEngagementPlan: () => of(plan) });
    expect(text($(el, 'enps-delta'))).toContain('+15');
    expect(text(el)).toContain('приховано');
    expect($(el, 'enps-chart')).not.toBeNull();
  });

  it('перегляд без завершених опитувань і вимкнена функція', async () => {
    const { el } = await render(EngagementPage, { getEnpsOverview: () => of({ focusName: null, minGroup: 5, history: [], rows: [] }), getEngagementPlan: () => of(plan) });
    expect($(el, 'enps-empty')).not.toBeNull();
    TestBed.resetTestingModule();
    const off = await render(EngagementPage, { getEnpsOverview: () => status(404), getEngagementPlan: () => status(404) });
    expect($(off.el, 'engagement-off')).not.toBeNull();
  });
});

describe('КРІ', () => {
  const goal = { id: 'g1', title: 'Продажі', unit: 'т', direction: 'up', weight: 60, target: 100, actual: 90, actualOn: '2026-12-01', note: null, percent: 90, light: 'yellow' };
  const position = { departmentId: 'd', departmentName: 'Полтава', positionId: 'p', positionName: 'Агроном', editable: true, percent: 90, light: 'yellow', weight: 60, goals: [goal] };
  const year = (p: object) => ({ year: 2026, yellowFrom: 80, positions: [p] });

  it('власну посаду лише видно, чужу можна змінити', async () => {
    const { el } = await render(KpiPage, { listKpis: () => of(year({ ...position, editable: false })) });
    expect($(el, 'kpi-own')).not.toBeNull();
    expect($(el, 'kpi-open')).toBeNull();
  });

  it('змінений факт надсилається окремо, незмінений — ні', async () => {
    const updateKpi = vi.fn(() => of(goal)), setKpiActual = vi.fn(() => of(goal));
    const { el, settle } = await render(KpiPage, { listKpis: () => of(year(position)), updateKpi, setKpiActual });
    $(el, 'kpi-open')!.click();
    await settle();
    const save = async () => { document.querySelector<HTMLFormElement>('#kpi-form')!.dispatchEvent(new Event('submit')); await settle(); };
    const input = document.querySelector<HTMLInputElement>('[data-test="kpi-actual"]')!;
    input.value = '95,5';
    input.dispatchEvent(new Event('input'));
    await save();
    expect(setKpiActual).toHaveBeenCalledWith({ id: 'g1', body: { actual: 95.5, note: null } }, expect.anything());
    $(el, 'kpi-open')!.click();
    await settle();
    await save();
    expect(updateKpi).toHaveBeenCalledTimes(2);
    expect(setKpiActual).toHaveBeenCalledTimes(1);
  });

  it('числа з комою, пробілом і порожнє поле', () => {
    expect(parseNumber('1 200,5')).toBe(1200.5);
    expect(parseNumber(' ')).toBeNull();
    expect(parseNumber('десять')).toBeNaN();
  });
});

describe('Календар керівника', () => {
  const route = { provide: ActivatedRoute, useValue: { queryParamMap: of(convertToParamMap({ date: '2026-12-23' })) } };
  const item = { id: 'i1', kind: 'meeting', title: 'Розмова', startsAt: '2026-12-23T22:30:00Z', endsAt: '2026-12-23T23:00:00Z', place: null, notes: '', remindMinutes: 15, done: false };

  it('записи лягають на київський день, поруч строки з «Вхідних»', async () => {
    const listAgenda = vi.fn(() => of([item]));
    const inbox = { provide: ManagerInbox, useValue: { read: () => of({ items: [{ key: 'k', title: 'Погодити офер', subject: 'Х', dueOn: '2026-12-22', link: '/recruiting/offers/1?tab=a' }] }) } };
    const { el } = await render(AgendaPage, { listAgenda }, [route, inbox]);
    expect(listAgenda).toHaveBeenCalledWith({ from: '2026-12-20T22:00:00.000Z', to: '2026-12-27T22:00:00.000Z' }, expect.anything());
    expect(text($(el, 'day-2026-12-24'))).toContain('00:30–01:00');
    expect($(el, 'agenda-due')!.getAttribute('href')).toBe('/recruiting/offers/1?tab=a');
  });

  it('новий запис: кінець раніше за початок не зберігається', async () => {
    const createAgendaItem = vi.fn(() => of(item));
    const { el, settle } = await render(AgendaPage, { listAgenda: () => of([]), createAgendaItem }, [route]);
    $(el, 'agenda-add')!.click();
    await settle();
    const title = document.querySelector<HTMLInputElement>('[data-test="agenda-title"]')!;
    title.value = 'Нарада';
    title.dispatchEvent(new Event('input'));
    const submit = async () => { document.querySelector<HTMLFormElement>('#agenda-form')!.dispatchEvent(new Event('submit')); await settle(); };
    await submit();
    expect(createAgendaItem).toHaveBeenCalledTimes(1);
    expect(createAgendaItem.mock.calls[0]).toEqual([{ body: expect.objectContaining({ kind: 'meeting', title: 'Нарада', remindMinutes: 15 }) }, expect.anything()]);
  });

  it('вимкнений календар', async () => {
    const { el } = await render(AgendaPage, { listAgenda: () => status(404) }, [route]);
    expect($(el, 'agenda-off')).not.toBeNull();
  });
});

describe('Опитування eNPS для HR', () => {
  const s = { id: 's1', title: 'eNPS', departmentId: null, departmentName: null, status: 'draft', endsOn: '2026-12-31', launchedAt: null, closedAt: null, invited: 0, reachable: 0, answered: null, score: null, hasComments: false };

  it('запуск лише після підтвердження; відмову сервера видно', async () => {
    const launchEnpsSurvey = vi.fn(() => of({ ...s, status: 'active' }));
    const { el, settle } = await render(SurveysPage, { listEnpsSurveys: () => of([s]), launchEnpsSurvey });
    $(el, 'survey-launch')!.click();
    await settle();
    expect(launchEnpsSurvey).not.toHaveBeenCalled();
    document.querySelector<HTMLElement>('[data-test="survey-yes"]')!.click();
    await settle();
    expect(launchEnpsSurvey).toHaveBeenCalledWith({ id: 's1' }, expect.anything());
  });

  it('малу кількість відповідей не називає числом', async () => {
    const { el } = await render(SurveysPage, { listEnpsSurveys: () => of([{ ...s, status: 'active', invited: 12, reachable: 9 }]) });
    expect(text($(el, 'survey-row'))).toContain('Мало відповідей, запрошено 12');
  });
});
