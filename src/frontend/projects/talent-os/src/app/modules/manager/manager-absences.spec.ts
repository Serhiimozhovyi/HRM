import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ManagerCabinetService, OrgService } from 'api';
import { of, throwError } from 'rxjs';
import {
  absFresh, absenceRow, absencesFx, conflictFx, deadlineFx, deadlinesFx, inboxFx, inboxItem, presenceFx, scopeFx, staffingFx, summaryFx, teamFx,
} from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AbsenceImport } from '../org/absence-import';
import { ManagerAbsences } from './manager-absences';
import { ManagerDeadlines } from './manager-deadlines';
import { ManagerHome } from './manager-home';
import { ManagerLayout } from './manager-layout';
import { ManagerScope } from './manager-common';
import { ManagerTeam } from './manager-team';

type Api = Record<string, unknown>;
const all$ = ['manager.cabinet.read', 'manager.team.read', 'manager.absence.read'];

async function mount<T>(component: new () => T, api: Api, permissions = all$, extra: { provide: unknown; useValue: unknown }[] = []) {
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(permissions), { provide: ManagerCabinetService, useValue: api }, ...extra],
  });
  const scope = TestBed.inject(ManagerScope);
  if (api['getManagerScope']) await scope.load();
  const fixture = TestBed.createComponent(component);
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, scope };
}
const q = (el: Element, sel: string) => el.querySelector(sel);
const qa = (el: Element, sel: string) => Array.from(el.querySelectorAll(sel));
const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const base = (): Api => ({ getManagerScope: () => of(scopeFx()), getManagerInbox: () => of(inboxFx([inboxItem()])) });

describe('Головна: «Стан працівників»', () => {
  const api = (summary = summaryFx({ presence: presenceFx() }), extra: Api = {}): Api => ({
    ...base(), getManagerSummary: () => of(summary), getManagerStaffing: () => of(staffingFx()), getManagerVacancies: () => of({ ageThresholds: [], items: [] }),
    getManagerNewcomers: () => of({ items: [] }), getManagerDeadlines: () => of(deadlinesFx()), ...extra,
  });

  it('плитка: фактично працюють, відсутні за видами, давність і залишок відпусток', async () => {
    const { el } = await mount(ManagerHome, api());
    expect(text(q(el, '[data-test="presence-value"]'))).toBe('168 з 180');
    expect(text(q(el, '[data-test="tile-presence"]'))).toContain('Фактично працюють');
    expect(text(q(el, '[data-test="presence-absent"]'))).toBe('Відсутні сьогодні: 12');
    const kinds = text(q(el, '[data-test="presence-kinds"]'));
    expect(kinds).toContain('відпустка: 6');
    expect(kinds).toContain('лікарняний: 3');
    expect(kinds).toContain('декрет: 2');
    expect(kinds).not.toContain('інша');
    expect(text(q(el, '[data-test="absence-freshness"]'))).toContain('Відсутності з імпорту від 10.12.2026');
    expect(text(q(el, '[data-test="balance-value"]'))).toBe('9');
    expect(text(q(el, '[data-test="tile-balance"]'))).toContain('≥ 28 дн.: 9');
    expect(text(q(el, '[data-test="balance-asof"]'))).toBe('станом на 09.12.2026');
  });

  it('presence = null: плитка прихована, без порожнього стану, якщо імпорт був (немає дозволу чи тогл вимкнено)', async () => {
    const { el } = await mount(ManagerHome, api(summaryFx({ presence: null })));
    expect(q(el, '[data-test="tile-presence"]')).toBeNull();
    expect(q(el, '[data-test="tile-presence-empty"]')).toBeNull();
    expect(q(el, '[data-test="tile-balance"]')).toBeNull();
  });

  it('presence = null і імпорту відсутностей ще не було: порожній стан замість нулів', async () => {
    const scope = scopeFx({ dataFreshness: { structure: { importedAt: null }, absences: absFresh({ hasAnyImport: false, importedAt: null }) } });
    const { el } = await mount(ManagerHome, api(summaryFx({ presence: null }), { getManagerScope: () => of(scope) }));
    expect(text(q(el, '[data-test="tile-presence-empty"]'))).toContain('Відсутності ще не завантажено');
    expect(q(el, '[data-test="presence-value"]')).toBeNull();
  });

  it('без секції відсутностей (немає дозволу) порожній стан не показується', async () => {
    const scope = scopeFx({ sections: { vacancies: true, newcomers: true, team: true, turnover: false, absences: false }, dataFreshness: { structure: { importedAt: null }, absences: absFresh({ hasAnyImport: false, importedAt: null }) } });
    const { el } = await mount(ManagerHome, api(summaryFx({ presence: null }), { getManagerScope: () => of(scope) }));
    expect(q(el, '[data-test="tile-presence-empty"]')).toBeNull();
  });

  it('дані старші за 48 год підсвічені', async () => {
    const { el } = await mount(ManagerHome, api(summaryFx({ presence: presenceFx({ freshness: absFresh({ stale: true, importedAt: '2026-12-07T05:00:00Z' }) }) })));
    const f = q(el, '[data-test="absence-freshness"]')!;
    expect(f.classList.contains('stale')).toBe(true);
    expect(text(f)).toContain('старші за 48 год');
  });

  it('найближчі строки: перші 5 і посилання «Усі»; без секції команди не запитуються', async () => {
    const items = Array.from({ length: 8 }, (_, i) => deadlineFx({ fullName: `Тест ${i}`, personId: `p${i}` }));
    const { el } = await mount(ManagerHome, api(undefined, { getManagerDeadlines: () => of(deadlinesFx(items)) }));
    expect(qa(el, '[data-test="home-deadlines"] [data-test="deadline-row"]').length).toBe(5);
    expect(q(el, '[data-test="deadlines-all"]')?.getAttribute('href')).toBe('/manager/deadlines');
    TestBed.resetTestingModule();
    const getManagerDeadlines = vi.fn(() => of(deadlinesFx()));
    const none = await mount(ManagerHome, api(undefined, { getManagerDeadlines, getManagerScope: () => of(scopeFx({ sections: { vacancies: false, newcomers: false, team: false, turnover: false, absences: true } })) }));
    expect(getManagerDeadlines).not.toHaveBeenCalled();
    expect(q(none.el, '[data-test="home-deadlines"]')).toBeNull();
  });
});

describe('ManagerLayout: вкладки відсутностей', () => {
  it('«Відсутності» лише за прапорцем sections.absences; давність оргструктури береться з structure', async () => {
    const on = await mount(ManagerLayout, base());
    expect(q(on.el, '[data-test="tab-absences"]')).not.toBeNull();
    expect(q(on.el, '[data-test="tab-deadlines"]')).not.toBeNull();
    expect(text(q(on.el, '[data-test="freshness"]'))).toContain('Оргструктура з імпорту від 09.12.2026');
    TestBed.resetTestingModule();
    const off = await mount(ManagerLayout, { ...base(), getManagerScope: () => of(scopeFx({ sections: { vacancies: true, newcomers: true, team: false, turnover: false, absences: false } })) });
    expect(q(off.el, '[data-test="tab-absences"]')).toBeNull();
    expect(q(off.el, '[data-test="tab-deadlines"]')).toBeNull();
  });
});

describe('ManagerAbsences', () => {
  const api = (data = absencesFx(), extra: Api = {}): Api => ({ ...base(), getManagerAbsences: vi.fn(() => of(data)), getManagerTeam: () => of(teamFx(0)), ...extra });

  it('календар: людина в рядку, смуги за видом, планові окремо, легенда', async () => {
    const { el } = await mount(ManagerAbsences, api());
    expect(qa(el, '[data-test="absence-row"]').length).toBe(3);
    expect(qa(el, '[data-test="day-head"]').length).toBe(31);
    const bars = qa(el, '[data-test="absence-bar"]');
    expect(bars.length).toBe(4);
    expect(bars.filter((b) => b.getAttribute('data-planned') === 'true').length).toBe(1);
    expect(bars.map((b) => b.getAttribute('data-kind'))).toEqual(['annual_leave', 'sick_leave', 'annual_leave', 'maternity_leave']);
    // лікарняний з 28.11: смуга обрізана початком періоду
    expect((bars[1] as HTMLElement).style.gridColumn).toBe('3 / 6');
    const legend = text(q(el, '[data-test="legend"]'));
    for (const k of ['Відпустка', 'Без збереження', 'Лікарняний', 'Декрет', 'Інша відсутність', 'Планова', 'Конфлікт графіка']) expect(legend).toContain(k);
  });

  it('конфлікти: список, підсвічені дні лише в групі «підрозділ + посада», пояснення в підказці', async () => {
    const { el } = await mount(ManagerAbsences, api());
    expect(text(q(el, '[data-test="conflicts"]'))).toContain('Агроном, Ферма-1: 15.12.2026 – 17.12.2026, у відпустці до 3 з 5');
    const heads = qa(el, '[data-test="day-head"][data-conflict="true"]');
    expect(heads.map((h) => text(h))).toEqual(['15', '16', '17']);
    expect(heads[0].getAttribute('title')).toContain('Конфлікт: Агроном, Ферма-1');
    const rows = qa(el, '[data-test="absence-row"]');
    expect(rows[0].querySelectorAll('.cell[data-conflict="true"]').length).toBe(3);
    expect(rows[2].querySelectorAll('.cell[data-conflict="true"]').length).toBe(0); // тракторист — інша група
  });

  it('залишок: значення, сигнал «невикористана», кількість і дата, «—» без залишку', async () => {
    const { el } = await mount(ManagerAbsences, api());
    const bal = qa(el, '[data-test="absence-balance"]');
    expect(text(bal[0])).toContain('30');
    expect(bal[0].getAttribute('data-warn')).toBe('true');
    expect(bal[0].querySelector('[data-test="balance-flag"]')).not.toBeNull();
    expect(bal[1].getAttribute('data-warn')).toBe('false');
    expect(text(bal[2])).toBe('—');
    expect(text(q(el, '[data-test="balance-note"]'))).toContain('Невикористана відпустка ≥ 28 дн.: 1');
    expect(text(q(el, '[data-test="balance-note"]'))).toContain('станом на 09.12.2026');
  });

  it('давність: підсвічена, коли старша за 48 год', async () => {
    const { el } = await mount(ManagerAbsences, api(absencesFx({ freshness: absFresh({ stale: true, importedAt: '2026-12-07T05:00:00Z' }) })));
    expect(q(el, '[data-test="absence-freshness"]')?.classList.contains('stale')).toBe(true);
    TestBed.resetTestingModule();
    const fresh = await mount(ManagerAbsences, api());
    expect(q(fresh.el, '[data-test="absence-freshness"]')?.classList.contains('stale')).toBe(false);
    TestBed.resetTestingModule();
    // імпорт є не для всіх джерел області: дата невідома, але це не «ще не завантажено»
    const partial = await mount(ManagerAbsences, api(absencesFx({ freshness: absFresh({ importedAt: null, stale: true }) })));
    expect(text(q(partial.el, '[data-test="absence-freshness-partial"]'))).toContain('не для всіх підрозділів');
    expect(q(partial.el, '[data-test="absence-freshness-none"]')).toBeNull();
  });

  it('порожній стан без імпорту; період без відсутностей; обрізаний список', async () => {
    const none = await mount(ManagerAbsences, api(absencesFx({ hasData: false, rows: [], conflicts: [], emptyStateMessage: 'Відсутності ще не завантажено. Їх завантажує кадровик в «Оргструктура → Імпорт»', freshness: absFresh({ hasAnyImport: false, importedAt: null }) })));
    expect(text(q(none.el, '[data-test="absences-empty"]'))).toContain('Відсутності ще не завантажено');
    expect(q(none.el, '[data-test="absence-grid"]')).toBeNull();
    TestBed.resetTestingModule();
    const empty = await mount(ManagerAbsences, api(absencesFx({ rows: [], conflicts: [] })));
    expect(q(empty.el, '[data-test="absences-none"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const cut = await mount(ManagerAbsences, api(absencesFx({ truncated: true, peopleTotal: 900 })));
    expect(text(q(cut.el, '[data-test="absences-truncated"]'))).toContain('Показано 3 з 900');
  });

  it('місяць і тривалість задають from/to (не більше 93 днів); підрозділ іде в departmentId', async () => {
    const getManagerAbsences = vi.fn(() => of(absencesFx()));
    const { fixture, el } = await mount(ManagerAbsences, api(absencesFx(), { getManagerAbsences }));
    const last = () => (getManagerAbsences.mock.calls.at(-1) as unknown as [{ departmentId?: string; from: string; to: string }])[0];
    (q(el, '[data-test="month-next"]') as HTMLButtonElement).click();
    expect(last().from.endsWith('-01')).toBe(true);
    const sel = q(el, '[data-test="absence-span"]') as HTMLSelectElement;
    sel.value = '3';
    sel.dispatchEvent(new Event('change'));
    const { from, to } = last();
    const span = (Date.parse(to) - Date.parse(from)) / 86_400_000 + 1;
    expect(span).toBeLessThanOrEqual(93);
    expect(span).toBeGreaterThan(88);
    const dep = q(el, '[data-test="absence-department"]') as HTMLSelectElement;
    expect(Array.from(dep.options).map((o) => o.textContent?.trim())).toEqual(['Уся область', 'Полтавський кластер', 'Ферма-1']);
    dep.value = 'd2';
    dep.dispatchEvent(new Event('change'));
    expect(last().departmentId).toBe('d2');
    await fixture.whenStable();
  });

  it('помилка запиту: стан помилки, а не порожній календар', async () => {
    const { el } = await mount(ManagerAbsences, api(absencesFx(), { getManagerAbsences: () => throwError(() => new HttpErrorResponse({ status: 400 })) }));
    expect(q(el, '[data-test="absences-failed"]')).not.toBeNull();
  });

  it('інтервали поза періодом не малюються', async () => {
    const data = absencesFx({ rows: [absenceRow({ intervals: [{ kind: 'annual_leave', start: '2027-02-01', end: '2027-02-10', planned: false }] })], conflicts: [conflictFx({ from: '2027-02-01', to: '2027-02-03' })] });
    const { el } = await mount(ManagerAbsences, api(data));
    expect(qa(el, '[data-test="absence-bar"]').length).toBe(0);
    expect(qa(el, '[data-test="day-head"][data-conflict="true"]').length).toBe(0);
  });
});

describe('ManagerDeadlines', () => {
  it('види строків без причини відсутності, горизонт у запиті, порожній стан', async () => {
    const getManagerDeadlines = vi.fn(() => of(deadlinesFx()));
    const { el } = await mount(ManagerDeadlines, { ...base(), getManagerDeadlines });
    const rows = qa(el, '[data-test="deadline-row"]');
    expect(rows.map((r) => r.getAttribute('data-kind'))).toEqual(['probation_end', 'contract_end', 'absence_return']);
    expect(text(rows[0])).toContain('Кінець випробувального терміну');
    expect(text(rows[0])).toContain('20.12.2026');
    expect(text(rows[2])).toContain('Вихід з довгої відсутності');
    const sel = q(el, '[data-test="deadline-days"]') as HTMLSelectElement;
    sel.value = '60';
    sel.dispatchEvent(new Event('change'));
    expect((getManagerDeadlines.mock.calls.at(-1) as unknown as [{ days: number }])[0].days).toBe(60);
    TestBed.resetTestingModule();
    const empty = await mount(ManagerDeadlines, { ...base(), getManagerDeadlines: () => of(deadlinesFx([])) });
    expect(q(empty.el, '[data-test="deadlines-empty"]')).not.toBeNull();
  });
});

describe('ManagerTeam: «відсутній до …»', () => {
  it('позначка виду й дати біля людини; без absence — без позначки', async () => {
    const team = teamFx(2);
    team.people[1] = { ...team.people[1], absence: { kind: 'annual_leave', until: '2026-12-20' } };
    const { el } = await mount(ManagerTeam, { ...base(), getManagerTeam: () => of(team) });
    const marks = qa(el, '[data-test="absent-until"]');
    expect(marks.length).toBe(1);
    expect(text(marks[0])).toBe('Відпустка до 20.12.2026');
  });
});

describe('AbsenceImport (org.import)', () => {
  const report = (over: Record<string, unknown> = {}) => ({
    importId: 'i1', source: 'local', from: '2026-11-09', to: '2027-12-11', created: 12, updated: 3, deleted: 1, unchanged: 40, balancesLoaded: 8, balancesAsOf: '2026-12-10',
    errors: [{ sheet: 'absences', row: 5, message: 'Невідомий код виду «xyz»' }, { sheet: 'absences', row: 9, message: 'Кінець раніше за початок' }], ...over,
  });
  const org = (r: unknown) => ({ provide: OrgService, useValue: { importAbsences: vi.fn(() => of(r)) } });

  it('без файлу — помилка поля, запит не йде; зі звітом — кількості й помилки рядків', async () => {
    const o = org(report());
    const { fixture, el } = await mount(AbsenceImport, {}, ['org.import'], [o]);
    (q(el, '[data-test="absence-upload"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect((o.useValue as { importAbsences: ReturnType<typeof vi.fn> }).importAbsences).not.toHaveBeenCalled();
    expect(text(el)).toContain('Оберіть файл .xlsx');

    const input = q(el, '[data-test="absence-file"]') as HTMLInputElement;
    const file = new File(['x'], 'a.xlsx');
    Object.defineProperty(input, 'files', { value: { item: () => file, length: 1 } });
    input.dispatchEvent(new Event('change'));
    (q(el, '[data-test="absence-upload"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect((o.useValue as { importAbsences: ReturnType<typeof vi.fn> }).importAbsences).toHaveBeenCalledWith({ body: { file } });
    expect(text(q(el, '[data-test="cnt-created"]'))).toBe('12');
    expect(text(q(el, '[data-test="cnt-deleted"]'))).toBe('1');
    expect(text(q(el, '[data-test="cnt-errors"]'))).toBe('2');
    const rows = qa(el, '[data-test="absence-error"]');
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('Невідомий код виду');
    expect(text(rows[0])).toContain('5');
  });

  it('звіт без помилок', async () => {
    const o = org(report({ errors: [] }));
    const { fixture, el } = await mount(AbsenceImport, {}, ['org.import'], [o]);
    const input = q(el, '[data-test="absence-file"]') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: { item: () => new File(['x'], 'a.xlsx'), length: 1 } });
    input.dispatchEvent(new Event('change'));
    (q(el, '[data-test="absence-upload"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(q(el, '[data-test="absence-errors"]')).toBeNull();
    expect(text(el)).toContain('Помилок немає');
  });
});
