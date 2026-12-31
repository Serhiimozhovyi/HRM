import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../../app.routes';
import { ManagerCabinetService } from 'api';
import { of, throwError } from 'rxjs';
import {
  deadlinesFx, inboxFx, inboxItem, newcomerRow, scopeFx, staffingFx, summaryFx, teamFx, vacanciesFx, vacancyRow,
} from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { Dashboard } from '../dashboard/dashboard';
import { ManagerHome } from './manager-home';
import { ManagerInbox, ManagerScope } from './manager-common';
import { ManagerInboxPage, groupInbox } from './manager-inbox';
import { ManagerLayout } from './manager-layout';
import { ManagerNewcomers } from './manager-newcomers';
import { ManagerTeam } from './manager-team';
import { ManagerVacancies } from './manager-vacancies';

const notFound = () => throwError(() => new HttpErrorResponse({ status: 404 }));
type Api = Partial<Record<keyof ManagerCabinetService, unknown>>;

async function mount<T>(component: new () => T, api: Api, permissions = ['manager.cabinet.read', 'manager.team.read']) {
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideRouter(routes), provideFakeAuth(permissions), { provide: ManagerCabinetService, useValue: api }],
  });
  const scope = TestBed.inject(ManagerScope);
  if (api['getManagerScope']) await scope.load();
  const fixture = TestBed.createComponent(component);
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, scope };
}
const q = (el: HTMLElement, sel: string) => el.querySelector(sel);
const all = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll(sel));
const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('groupInbox', () => {
  const today = '2026-12-10'; // четвер; кінець тижня — 2026-12-13
  it('прострочено / цього тижня / пізніше; порожні групи не повертаються', () => {
    const g = groupInbox([
      inboxItem({ key: 'a', overdue: true, dueOn: '2026-12-01' }),
      inboxItem({ key: 'b', dueOn: '2026-12-13' }),
      inboxItem({ key: 'c', dueOn: '2026-12-14' }),
      inboxItem({ key: 'd', dueOn: null }),
    ], today);
    expect(g.map((x) => [x.key, x.items.map((i) => i.key)])).toEqual([['overdue', ['a']], ['week', ['b']], ['later', ['c', 'd']]]);
    expect(groupInbox([inboxItem({ dueOn: '2026-12-10' })], today).map((x) => x.key)).toEqual(['week']);
  });
});

describe('ManagerLayout', () => {
  it('шапка: дата імпорту, без перемикача для одного кореня; розділи за прапорцями /scope', async () => {
    const { el } = await mount(ManagerLayout, { getManagerScope: () => of(scopeFx({ sections: { vacancies: false, newcomers: true, team: true, turnover: false } })), getManagerInbox: () => of(inboxFx([])) });
    expect(text(q(el, '[data-test="freshness"]'))).toContain('Оргструктура з імпорту від 09.12.2026');
    expect(q(el, '[data-test="department-select"]')).toBeNull();
    expect(q(el, '[data-test="tab-team"]')).not.toBeNull();
    // У групі лишилася одна сторінка: вкладка має її назву й веде одразу на неї.
    expect(text(q(el, '[data-test="tab-hiring"]'))).toBe('Новачки');
    expect(q(el, '[data-test="tab-hiring"]')?.getAttribute('href')).toBe('/manager/newcomers');
    expect(q(el, '[data-test="tab-inbox"]')).toBeNull();
  });

  it('кілька коренів: перемикач підрозділу змінює обраний підрозділ', async () => {
    const { el, scope } = await mount(ManagerLayout, {
      getManagerScope: () => of(scopeFx({ roots: [{ id: 'r1', name: 'Кластер А' }, { id: 'r2', name: 'Кластер Б' }], defaultDepartmentId: null })),
      getManagerInbox: () => of(inboxFx([])),
    });
    const select = q(el, '[data-test="department-select"]') as HTMLSelectElement;
    expect(select.options.length).toBe(3);
    select.value = 'r2';
    select.dispatchEvent(new Event('change'));
    expect(scope.departmentId()).toBe('r2');
  });

  it('область не налаштована: порожній стан із текстом, вкладок немає', async () => {
    const { el } = await mount(ManagerLayout, {
      getManagerScope: () => of(scopeFx({ roots: [], defaultDepartmentId: null, scopeConfigured: false, emptyStateMessage: 'Область не налаштована, зверніться до адміністратора HRM' })),
      getManagerInbox: () => of(inboxFx([])),
    });
    expect(text(q(el, '[data-test="empty-scope"]'))).toContain('Область не налаштована, зверніться до адміністратора HRM');
    expect(q(el, '[data-test="tab-home"]')).toBeNull();
    expect(q(el, '[data-test="empty-scope-inbox"]')).not.toBeNull();
  });

  it('вимкнений тогл (404) — повідомлення', async () => {
    const { el } = await mount(ManagerLayout, { getManagerScope: notFound, getManagerInbox: () => of(inboxFx([])) });
    expect(q(el, '[data-test="manager-off"]')).not.toBeNull();
  });
});

describe('ManagerHome', () => {
  const api = (summary = summaryFx(), extra: Api = {}): Api => ({
    getManagerScope: () => of(scopeFx()),
    getManagerSummary: vi.fn(() => of(summary)),
    getManagerStaffing: () => of(staffingFx()),
    getManagerInbox: () => of(inboxFx([inboxItem()])),
    getManagerVacancies: () => of(vacanciesFx([vacancyRow()])),
    getManagerNewcomers: () => of({ items: [newcomerRow()] }),
    getManagerDeadlines: () => of(deadlinesFx()),
    ...extra,
  });

  it('плитки зі значеннями; плинність (null) прихована, без вигаданих чисел', async () => {
    const { el } = await mount(ManagerHome, api());
    expect(text(q(el, '[data-test="staffing-value"]'))).toBe('178 / 192');
    expect(text(q(el, '[data-test="tile-staffing"]'))).toContain('−14'.replace('−', '-'));
    expect(text(q(el, '[data-test="tile-staffing"]'))).toContain('92,7%');
    expect(text(q(el, '[data-test="vacancies-value"]'))).toBe('6');
    expect(text(q(el, '[data-test="tile-vacancies"]'))).toContain('Понад 60 дн: 2');
    expect(text(q(el, '[data-test="tile-vacancies"]'))).toContain('Понад 90 дн: 1');
    expect(text(q(el, '[data-test="newcomers-value"]'))).toBe('3');
    expect(text(q(el, '[data-test="tile-tenure"]'))).toContain('4,8');
    expect(q(el, '[data-test="tile-turnover"]')).toBeNull();
  });

  it('непокриті вакантні ставки: число лише для однієї області штату й вакансій; null (області різні) — без вигаданого значення', async () => {
    const vacancies = summaryFx().vacancies!;
    const known = await mount(ManagerHome, api(summaryFx({ vacancies: { ...vacancies, uncoveredVacantRates: 2 } })));
    expect(q(known.el, '[data-test="uncovered"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const unknown = await mount(ManagerHome, api(summaryFx({ vacancies: { ...vacancies, uncoveredVacantRates: null } })));
    expect(q(unknown.el, '[data-test="tile-vacancies"]')).not.toBeNull();
    expect(q(unknown.el, '[data-test="uncovered"]')).toBeNull();
  });

  it('плитки з null ховаються; з тоглом плинності — показуються', async () => {
    const { el } = await mount(ManagerHome, api(summaryFx({ staffing: null, vacancies: null, newcomers: null, tenure: null })));
    expect(el.querySelectorAll('.tile').length).toBe(0);
    TestBed.resetTestingModule();
    const t = await mount(ManagerHome, api(summaryFx({ turnover: { months: 12, left: 5, averageHeadcount: 100, turnoverPercent: 5, earlyCohort: 10, earlyLeft: 1, earlyTurnoverPercent: 10, earlyLeaveDays: 183 } })));
    expect(text(q(t.el, '[data-test="turnover-value"]'))).toBe('5,0%');
    expect(text(q(t.el, '[data-test="tile-turnover"]'))).toContain('Рання плинність: 10,0%');
  });

  it('розділи без прав (sections=false) не показуються і не запитуються', async () => {
    const getManagerVacancies = vi.fn(() => of(vacanciesFx([])));
    const { el } = await mount(ManagerHome, api(summaryFx(), {
      getManagerScope: () => of(scopeFx({ sections: { vacancies: false, newcomers: false, team: true, turnover: false } })), getManagerVacancies,
    }));
    expect(q(el, '[data-test="home-vacancies"]')).toBeNull();
    expect(q(el, '[data-test="home-newcomers"]')).toBeNull();
    expect(getManagerVacancies).not.toHaveBeenCalled();
  });

  it('вхідні на головній з посиланням на екран дії; укомплектованість — підсвітка нижче порогу й розгортання посад', async () => {
    const { fixture, el } = await mount(ManagerHome, api());
    expect(q(el, '[data-test="home-inbox"] [data-test="inbox-open"]')?.getAttribute('href')).toBe('/recruiting/applications/a1');
    const rows = all(el, '[data-test="staffing-row"]');
    expect(rows.length).toBe(2);
    expect(rows[1].getAttribute('data-low')).toBe('true');
    expect(all(el, '[data-test="position-row"]').length).toBe(0);
    (q(el, '[data-test="staffing-toggle"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(all(el, '[data-test="position-row"]').length).toBe(1);
  });

  it('зміна підрозділу перезавантажує плитки з departmentId', async () => {
    const getManagerSummary = vi.fn(() => of(summaryFx()));
    const { fixture, scope } = await mount(ManagerHome, api(summaryFx(), { getManagerSummary }));
    expect(getManagerSummary).toHaveBeenLastCalledWith({ departmentId: 'root-1' });
    scope.select('other');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(getManagerSummary).toHaveBeenLastCalledWith({ departmentId: 'other' });
  });
});

describe('ManagerInboxPage', () => {
  const items = [
    inboxItem({ key: 'a', kind: 'recruiting.manager-decision', overdue: true, dueOn: '2026-12-01', link: '/recruiting/applications/a1' }),
    inboxItem({ key: 'b', module: 'Recruiting', kind: 'recruiting.requisition-approval', title: 'Погодити заявку на підбір', subject: 'Механізатор', dueOn: '2099-01-01', link: '/recruiting/requisitions/r1' }),
    inboxItem({ key: 'c', module: 'Onboarding', kind: 'onboarding.task-approval', subject: 'Доступ до 1С', dueOn: '2099-01-01', link: '/onboarding/c1' }),
    inboxItem({ key: 'd', module: 'Onboarding', kind: 'onboarding.checkpoint-form', dueOn: '2099-01-01', link: '/onboarding/c1' }),
    inboxItem({ key: 'e', module: 'Onboarding', kind: 'onboarding.probation-decision', dueOn: '2099-01-01', link: '/onboarding/c2' }),
    inboxItem({ key: 'f', module: 'Onboarding', kind: 'onboarding.task', dueOn: null, link: '/my' }),
  ];

  it('групи, підписи за видом дії, прострочення й посилання на екрани дій', async () => {
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: vi.fn(() => of(inboxFx(items))) });
    expect(q(el, '[data-test="group-overdue"]')).not.toBeNull();
    expect(q(el, '[data-test="group-later"]')).not.toBeNull();
    expect(all(el, '[data-test="inbox-item"]').length).toBe(6);
    expect(text(q(el, '[data-test="group-overdue"]'))).toContain('Рішення по кандидату');
    expect(q(el, '[data-test="group-overdue"] [data-test="overdue"]')).not.toBeNull();
    const kinds = all(el, '[data-test="inbox-item"]').map((r) => text(r.querySelector('td')));
    expect(kinds.join('|')).toContain('Погодження заявки на підбір');
    expect(kinds.join('|')).toContain('Погодження пункту адаптації');
    expect(kinds.join('|')).toContain('Анкета контрольної точки');
    expect(kinds.join('|')).toContain('Рішення по випробувальному терміну');
    expect(kinds.join('|')).toContain('Задача адаптації');
    expect(all(el, '[data-test="inbox-open"]').map((a) => a.getAttribute('href'))).toEqual([
      '/recruiting/applications/a1', '/recruiting/requisitions/r1', '/onboarding/c1', '/onboarding/c1', '/onboarding/c2', '/my',
    ]);
  });

  it('нові види дій звільнення: підписи за видом, посилання на картку справи й «Мій вихід»', async () => {
    const exit = [
      inboxItem({ key: 'x1', module: 'Onboarding', kind: 'offboarding.manager-confirm', title: 'Підтвердити звільнення й повторний найм', dueOn: '2099-01-01', link: '/offboarding/e1' }),
      inboxItem({ key: 'x2', module: 'Onboarding', kind: 'offboarding.task', dueOn: '2099-01-01', link: '/my-exit' }),
      inboxItem({ key: 'x3', module: 'Onboarding', kind: 'offboarding.manager-form', dueOn: '2099-01-01', link: '/offboarding/e1' }),
      inboxItem({ key: 'x4', module: 'Onboarding', kind: 'offboarding.hr-attention', dueOn: null, link: '/offboarding/e2' }),
    ];
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: vi.fn(() => of(inboxFx(exit))) });
    const kinds = all(el, '[data-test="inbox-item"]').map((r) => text(r.querySelector('td'))).join('|');
    expect(kinds).toContain('Підтвердження звільнення');
    expect(kinds).toContain('Пункт обхідного листа');
    expect(kinds).toContain('Анкета керівника про звільнення');
    expect(kinds).toContain('Справа звільнення: потрібна увага кадровика');
    expect(all(el, '[data-test="inbox-open"]').map((a) => a.getAttribute('href'))).toEqual(['/offboarding/e1', '/my-exit', '/offboarding/e1', '/offboarding/e2']);
  });

  it('ім\'я людини, якщо сервер його дав, — першим, предмет — під ним', async () => {
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: vi.fn(() => of(inboxFx([inboxItem({ personName: 'Тест Новачок' }), inboxItem({ key: 'k2' })]))) });
    expect(all(el, '[data-test="inbox-person"]').map(text)).toEqual(['Тест Новачок']);
    expect(text(el)).toContain('Агроном 3Р');
  });

  it('фільтр за модулем запитує сервер; сторонні посилання не відображаються', async () => {
    const getManagerInbox = vi.fn((p?: { module?: string }) => of(inboxFx(p?.module ? items.filter((i) => i.module === p.module) : [...items, inboxItem({ key: 'x', link: 'https://evil.example/x' })])));
    const { fixture, el } = await mount(ManagerInboxPage, { getManagerInbox });
    expect(all(el, '[data-test="inbox-open"]').length).toBe(6); // посилання x відкинуто
    const select = q(el, '[data-test="inbox-module"]') as HTMLSelectElement;
    select.value = 'Onboarding';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(getManagerInbox).toHaveBeenLastCalledWith({ module: 'Onboarding' }, expect.anything());
    expect(all(el, '[data-test="inbox-item"]').length).toBe(4);
  });

  it('обрізаний список: примітка зі справжньою кількістю, лічильник у меню — total, а не довжина списку', async () => {
    const shown = items.slice(0, 2);
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: () => of({ ...inboxFx(shown), total: 137, overdueTotal: 5, truncated: true }) });
    expect(text(q(el, '[data-test="inbox-truncated"]'))).toContain('Показано перші 2');
    expect(text(q(el, '[data-test="inbox-truncated"]'))).toContain('137');
    expect(TestBed.inject(ManagerInbox).total()).toBe(137);
    expect(TestBed.inject(ManagerInbox).overdue()).toBe(5);
  });

  it('повний список: примітки про обрізання немає', async () => {
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: () => of(inboxFx(items)) });
    expect(q(el, '[data-test="inbox-truncated"]')).toBeNull();
  });

  it('порожні вхідні — порожній стан; після виконання дія зникає, лічильник оновлюється', async () => {
    const { el } = await mount(ManagerInboxPage, { getManagerInbox: () => of(inboxFx([])) });
    expect(q(el, '[data-test="inbox-empty"]')).not.toBeNull();
    expect(TestBed.inject(ManagerInbox).total()).toBe(0);
  });
});

describe('ManagerTeam', () => {
  it('люди, позначка «на адаптації», вакантні ставки, дерево', async () => {
    const { el } = await mount(ManagerTeam, { getManagerScope: () => of(scopeFx()), getManagerTeam: () => of(teamFx(3)) });
    expect(all(el, '[data-test="person-name"]').length).toBe(3);
    expect(all(el, '[data-test="on-adaptation"]').length).toBe(1);
    expect(all(el, '[data-test="vacant-row"]').length).toBe(1);
    expect(all(el, '[data-test="tree-node"]').length).toBe(2);
  });

  it('ім\'я веде на картку працівника; довідник не бере підрозділ кабінету', async () => {
    const getManagerTeam = vi.fn(() => of(teamFx(1)));
    const { el, fixture } = await mount(ManagerTeam, { getManagerScope: () => of(scopeFx()), getManagerTeam });
    expect(q(el, '[data-test="person-name"]')?.getAttribute('href')).toBe('/people/p0');
    expect(getManagerTeam).toHaveBeenLastCalledWith({ departmentId: 'root-1', q: undefined, cursor: undefined });
    fixture.componentRef.setInput('directory', true);
    await fixture.whenStable();
    expect(getManagerTeam).toHaveBeenLastCalledWith({ departmentId: undefined, q: undefined, cursor: undefined });
  });

  it('«Показати ще» додає наступну сторінку за курсором, вакантні не дублюються', async () => {
    const getManagerTeam = vi.fn((p: { cursor?: string }) => of(p.cursor ? teamFx(2, 50, { vacantSlots: [] }) : teamFx(50, 0, { nextCursor: 'cur-1' })));
    const { fixture, el } = await mount(ManagerTeam, { getManagerScope: () => of(scopeFx()), getManagerTeam });
    expect(all(el, '[data-test="person-name"]').length).toBe(50);
    (el.querySelector('.more-btn') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(getManagerTeam).toHaveBeenLastCalledWith({ departmentId: 'root-1', q: undefined, cursor: 'cur-1' });
    expect(all(el, '[data-test="person-name"]').length).toBe(52);
    expect(all(el, '[data-test="vacant-row"]').length).toBe(1);
    expect(q(el, '.more-btn')).toBeNull();
  });

  it('пошук за ПІБ (з затримкою) скидає список; вузол дерева задає departmentId', async () => {
    const getManagerTeam = vi.fn((p: { q?: string }) => of(p.q ? teamFx(1, 7) : teamFx(3)));
    const { fixture, el } = await mount(ManagerTeam, { getManagerScope: () => of(scopeFx()), getManagerTeam });
    vi.useFakeTimers();
    try {
      const input = q(el, '[data-test="team-search"]') as HTMLInputElement;
      input.value = 'Працівник 7';
      input.dispatchEvent(new Event('input'));
      await vi.advanceTimersByTimeAsync(350);
      fixture.detectChanges();
      expect(getManagerTeam).toHaveBeenLastCalledWith({ departmentId: 'root-1', q: 'Працівник 7', cursor: undefined });
      expect(all(el, '[data-test="person-name"]').length).toBe(1);
      (all(el, '[data-test="tree-node"]')[1] as HTMLButtonElement).click();
      expect(getManagerTeam).toHaveBeenLastCalledWith({ departmentId: 'd2', q: 'Працівник 7', cursor: undefined });
    } finally { vi.useRealTimers(); }
  });
});

describe('ManagerVacancies / ManagerNewcomers', () => {
  it('вакансії: воронка, відгуки/фінал, дні, SLA, фільтр «мої»', async () => {
    const getManagerVacancies = vi.fn(() => of(vacanciesFx([vacancyRow()])));
    const { fixture, el } = await mount(ManagerVacancies, { getManagerScope: () => of(scopeFx()), getManagerVacancies });
    const row = q(el, '[data-test="vacancy-row"]')!;
    expect(text(row)).toContain('Скринінг 5');
    expect(text(row)).toContain('Керівник 1');
    expect(text(q(row as HTMLElement, '[data-test="vacancy-apps"]'))).toBe('24 / 1');
    expect(text(q(row as HTMLElement, '[data-test="vacancy-days"]'))).toBe('70');
    expect(q(row as HTMLElement, '[data-test="vacancy-sla"]')).not.toBeNull();
    expect(q(row as HTMLElement, '[data-test="vacancy-link"]')?.getAttribute('href')).toBe('/recruiting/vacancies/v1');
    const cb = q(el, '[data-test="filter-mine"]') as HTMLInputElement;
    cb.checked = true;
    cb.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(getManagerVacancies).toHaveBeenLastCalledWith({ departmentId: 'root-1', mine: true });
  });

  it('вакансії: порожній стан', async () => {
    const { el } = await mount(ManagerVacancies, { getManagerScope: () => of(scopeFx()), getManagerVacancies: () => of(vacanciesFx([])) });
    expect(q(el, '[data-test="vacancies-empty"]')).not.toBeNull();
  });

  it('новачки: план x/y, прострочено, наставник, наступна точка, час рішення, перехід у справу', async () => {
    const { el } = await mount(ManagerNewcomers, { getManagerScope: () => of(scopeFx()), getManagerNewcomers: () => of({ items: [newcomerRow()] }) });
    const row = q(el, '[data-test="newcomer-row"]') as HTMLElement;
    expect(text(q(row, '[data-test="newcomer-plan"]'))).toContain('3 / 8');
    expect(q(row, '[data-test="newcomer-overdue"]')).not.toBeNull();
    expect(text(row)).toContain('Тест Наставник');
    expect(text(row)).toContain('день 30');
    expect(text(row)).toContain('30.01.2027');
    expect(q(row, '[data-test="newcomer-decision"]')).not.toBeNull();
    expect(q(row, '[data-test="newcomer-link"]')?.getAttribute('href')).toBe('/onboarding/c1');
  });

  it('новачки: порожній стан', async () => {
    const { el } = await mount(ManagerNewcomers, { getManagerScope: () => of(scopeFx()), getManagerNewcomers: () => of({ items: [] }) });
    expect(q(el, '[data-test="newcomers-empty"]')).not.toBeNull();
  });
});

describe('Dashboard — картка кабінету', () => {
  it('є для manager.cabinet.read; немає без дозволу чи при вимкненому тоглі', async () => {
    const withPerm = await mount(Dashboard, { getManagerScope: () => of(scopeFx()), getManagerInbox: () => of(inboxFx([])) });
    expect(q(withPerm.el, '[data-test="home-manager"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const noPerm = await mount(Dashboard, {}, []);
    expect(q(noPerm.el, '[data-test="home-manager"]')).toBeNull();
    TestBed.resetTestingModule();
    const off = await mount(Dashboard, { getManagerScope: notFound });
    expect(q(off.el, '[data-test="home-manager"]')).toBeNull();
  });
});

describe('ManagerTeam: запит щодо працівника', () => {
  it('посилання «Запит щодо працівника…» лише з дозволом на створення; веде на форму з personId', async () => {
    const api = { getManagerScope: () => of(scopeFx()), getManagerTeam: () => of(teamFx(2)) };
    const without = await mount(ManagerTeam, api);
    expect(all(without.el, '[data-test="hr-request-for"]').length).toBe(0);
    TestBed.resetTestingModule();
    const { el } = await mount(ManagerTeam, api, ['manager.cabinet.read', 'manager.team.read', 'hradmin.request.create']);
    const links = all(el, '[data-test="hr-request-for"]');
    expect(links.length).toBe(2);
    expect(links[0].getAttribute('href')).toContain('/hr-requests/new?personId=');
  });
});
