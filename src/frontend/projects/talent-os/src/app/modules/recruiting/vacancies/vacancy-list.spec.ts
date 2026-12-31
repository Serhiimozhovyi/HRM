import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService, VacancyDto } from 'api';
import { of } from 'rxjs';
import { currentQuery, listRoutes, openList } from '../../../../testing/list-harness';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { VacancyList } from './vacancy-list';

const v = (id: string, title: string, status: string, departmentId = 'd1', openings = 1) =>
  ({ id, title, status, departmentId, departmentName: `Відділ ${departmentId}`, openings, openedAt: '2026-12-01', salaryVisible: false }) as VacancyDto;
const ROWS = [v('1', 'Агроном', 'open', 'd1', 2), v('2', 'Бухгалтер', 'open', 'd2', 10), v('3', 'Водій', 'closed')];

describe('VacancyList', () => {
  async function open(url: string, rows = ROWS) {
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth([]), provideRouter(listRoutes('v', VacancyList)),
      { provide: RecruitingService, useValue: { listVacancies: () => of(rows) } }] });
    const h = await openList(url, VacancyList);
    const ids = () => [...h.el.querySelectorAll('[data-row]')].map((r) => r.getAttribute('data-row'));
    const click = async (sel: string) => { h.el.querySelector<HTMLElement>(sel)!.click(); await h.harness.fixture.whenStable(); };
    return { ...h, ids, click };
  }

  it('спершу відкриті; «Усі» показує й закриті, стан лишається в адресі', async () => {
    const h = await open('/v');
    expect(h.ids()).toEqual(['1', '2']);
    await h.click('[data-test=status-all]');
    expect(h.ids()).toEqual(['1', '2', '3']);
    expect(currentQuery(h.router).get('status')).toBe('all');
  });

  it('пошук розуміє невірну розкладку; «Скинути» повертає список', async () => {
    const h = await open('/v?q=fuhjyjv');
    expect(h.ids()).toEqual(['1']);
    await h.click('[data-test=reset]');
    expect(h.ids()).toEqual(['1', '2']);
  });

  it('кандидати за вакансією: у роботі, нові, прострочені; без права на кандидатів колонок немає', async () => {
    const pipe = (active: number, fresh: number, overdue: number, hired: number) => ({ pipeline: { active, new: fresh, overdue, hired } });
    const h = await open('/v', [{ ...ROWS[0], ...pipe(3, 1, 0, 1) }, { ...ROWS[1], ...pipe(12, 0, 2, 0) }]);
    expect(h.el.querySelectorAll('[data-sort=active], [data-sort=fresh], [data-sort=overdue]').length).toBe(3);
    expect(h.el.querySelector('[data-row="1"]')!.textContent).toContain('1 / 2');
    expect(h.el.querySelector('[data-row="1"] [data-test=fresh]')!.textContent).toBe('1');
    expect(h.el.querySelector('[data-row="2"] [data-test=overdue]')!.textContent).toContain('2');
    await h.click('[data-sort=active]');
    await h.click('[data-sort=active]');
    expect(h.ids()).toEqual(['2', '1']);
    TestBed.resetTestingModule();
    const bare = await open('/v');
    expect(bare.el.querySelector('[data-sort=active]')).toBeNull();
  });

  it('сортування за кількістю місць — числове, у двох напрямках', async () => {
    const h = await open('/v');
    await h.click('[data-sort=openings]');
    await h.click('[data-sort=openings]');
    expect(h.ids()).toEqual(['2', '1']);
    expect(h.el.querySelector('th[aria-sort=descending]')).not.toBeNull();
  });
});
