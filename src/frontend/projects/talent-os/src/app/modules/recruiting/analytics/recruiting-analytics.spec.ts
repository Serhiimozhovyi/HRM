import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OffersReportDto, RecruitingAnalyticsDto, RecruitingService } from 'api';
import { Observable, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { toCsv } from '../../../core/csv';
import { RecruitingAnalyticsPage } from './recruiting-analytics-page';

const data: RecruitingAnalyticsDto = {
  from: '2026-10-01', to: '2026-12-22',
  summary: { candidates: 4, applications: 4, relevant: 2, hired: 1, rejected: 1, activeNow: 2, overdueNow: 1, vacanciesOpen: 1, vacanciesClosed: 0, avgDaysToHire: 12.5, avgDaysToClose: null },
  stages: [
    { code: 'received', name: 'Отримано', reached: 4, fromPrevious: null, fromFirst: null, avgDays: 1.5, finished: 4, overdueShare: 25, now: 0, slaDays: 2 },
    { code: 'hired', name: 'Найнято', reached: 1, fromPrevious: 25, fromFirst: 25, avgDays: null, finished: 0, overdueShare: null, now: 0, slaDays: null },
  ],
  sources: [{ code: 'site', name: 'Work.ua', applications: 4, relevant: 2, hired: 1, relevantShare: 50, hiredShare: 25 }],
  recruiters: [{ userId: 'u1', name: 'Олена Рекрутер', applications: 4, moves: 5, interviews: 2, hired: 1, activeNow: 2, overdueNow: 1 }],
  vacancies: [{ id: 'v1', title: 'Агроном', departmentName: 'Полтава', status: 'open', openedAt: '2026-11-01T08:00:00Z', closedAt: null, ageDays: 51, openings: 2, hired: 1,
    applications: 4, activeNow: 2, overdueNow: 1, approved: 1, declined: 0, awaitingDecision: 1 }],
  departments: [{ id: 'd1', name: 'Полтава' }, { id: 'd2', name: 'Харків' }], vacancyOptions: [{ id: 'v1', name: 'Агроном' }], recruiterOptions: [{ id: 'u1', name: 'Олена Рекрутер' }],
};

const row = { submitted: 6, inProgress: 0, waiting: 1, accepted: 3, declined: 2, expired: 0, stopped: 0, acceptedShare: 60, avgDaysToAnswer: 4.5, tooFew: false };
const offers: OffersReportDto = {
  from: '2026-10-01', to: '2026-12-22', minGroup: 5, total: row, reasons: [], reasonsHidden: true, departments: [{ id: 'd1', name: 'Полтава' }],
  byDepartment: [{ id: 'd1', name: 'Полтава', row: { ...row, submitted: 2, acceptedShare: null, avgDaysToAnswer: null, tooFew: true } }],
};

function render(get: () => Observable<RecruitingAnalyticsDto>, perms = ['recruiting.candidate.read'], getOffersReport = vi.fn((): Observable<OffersReportDto> => of(offers))) {
  const getRecruitingAnalytics = vi.fn(get);
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
    { provide: RecruitingService, useValue: { getRecruitingAnalytics, getOffersReport } }] });
  const f = TestBed.createComponent(RecruitingAnalyticsPage);
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, getRecruitingAnalytics };
}

describe('RecruitingAnalyticsPage', () => {
  it('показує воронку, джерела, рекрутерів і вакансії; фільтр лише там, де є вибір', () => {
    const { el } = render(() => of(data));
    expect(el.querySelectorAll('[data-test="funnel"] tbody tr').length).toBe(2);
    expect(el.querySelector('[data-test="sources"]')!.textContent).toContain('50 %');
    expect(el.querySelector('[data-test="recruiters"]')!.textContent).toContain('Олена Рекрутер');
    expect(el.querySelector('[data-test="vacancies"]')!.textContent).toContain('1 / 2');
    expect(el.querySelector('[data-test="filter-departmentId"]')).not.toBeNull();
    expect(el.querySelector('[data-test="filter-vacancyId"]')).toBeNull();
  });

  it('фільтр і період перечитують звіт', () => {
    const { f, el, getRecruitingAnalytics } = render(() => of(data));
    const select = el.querySelector<HTMLSelectElement>('[data-test="filter-departmentId"]')!;
    select.value = 'd2';
    select.dispatchEvent(new Event('change'));
    f.detectChanges();
    expect(getRecruitingAnalytics).toHaveBeenLastCalledWith(expect.objectContaining({ departmentId: 'd2' }), expect.anything());
    el.querySelector<HTMLButtonElement>('[data-test="preset-30"]')!.click();
    f.detectChanges();
    expect(getRecruitingAnalytics).toHaveBeenCalledTimes(3);
    expect(el.querySelector('[data-test="preset-30"]')!.getAttribute('aria-pressed')).toBe('true');
  });

  it('вкладка «Офери»: лише з правом на офер; малі групи без часток (Q-342)', () => {
    const perms = ['recruiting.candidate.read', 'recruiting.offer.read'];
    expect(render(() => of(data)).el.querySelector('[data-test="tab-offers"]')).toBeNull();
    TestBed.resetTestingModule();
    const a = render(() => of(data), perms);
    a.el.querySelector<HTMLElement>('[data-test="tab-offers"]')!.click();
    a.f.detectChanges();
    expect(a.el.querySelector('[data-test="offers-tiles"]')!.textContent).toContain('60 %');
    expect(a.el.querySelector('[data-test="offers-reasons-hidden"]')!.textContent).toContain('5');
    expect(a.el.querySelector('[data-test="offers-departments"] tbody')!.textContent).toContain('мало даних');
    expect(a.el.querySelector('[data-test="funnel"]')).toBeNull();
    TestBed.resetTestingModule();
    const b = render(() => of(data), perms, vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))));
    b.el.querySelector<HTMLElement>('[data-test="tab-offers"]')!.click();
    b.f.detectChanges();
    expect(b.el.querySelector('[data-test="offers-off"]')).not.toBeNull();
  });

  it('помилка не лишає старих чисел', () => {
    const { el } = render(() => throwError(() => new HttpErrorResponse({ status: 422, error: { title: 'Період не довший за два роки.' } })));
    expect(el.querySelector('[data-test="error"]')!.textContent).toContain('два роки');
    expect(el.querySelector('[data-test="tiles"]')).toBeNull();
  });

  it('CSV: лапки, десяткова кома, захист від формул', () => {
    expect(toCsv([['=1+1', 1.5, null], ['а;"б"']])).toBe('\uFEFF\'=1+1;1,5;\r\n"а;""б"""');
  });
});
