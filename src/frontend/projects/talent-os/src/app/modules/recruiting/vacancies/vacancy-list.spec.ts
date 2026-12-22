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
  async function open(url: string) {
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth([]), provideRouter(listRoutes('v', VacancyList)),
      { provide: RecruitingService, useValue: { listVacancies: () => of(ROWS) } }] });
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

  it('сортування за кількістю місць — числове, у двох напрямках', async () => {
    const h = await open('/v');
    await h.click('[data-sort=openings]');
    await h.click('[data-sort=openings]');
    expect(h.ids()).toEqual(['2', '1']);
    expect(h.el.querySelector('th[aria-sort=descending]')).not.toBeNull();
  });
});
