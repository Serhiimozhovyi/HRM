import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService } from 'api';
import { of } from 'rxjs';
import { currentQuery, listRoutes, openList } from '../../../../testing/list-harness';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { CandidateList } from './candidate-list';

const row = (id: string, days: number | null) => ({ id, fullName: `Кандидат ${id}`, email: null, phones: [], city: null, source: 'site', number: 1, activeApplications: 0, nextDueAt: null,
  primaryApplication: null, reserveSince: days === null ? null : '2026-12-10T10:00:00Z', reserveDays: days, createdAt: '2026-12-01T08:00:00Z' });
const view = (id: string, name: string, count: number, isDefault = false) => ({ id, name, count, isDefault, isSystem: true, countTimedOut: false, columns: [], filter: {}, sort: {}, sortOrder: 0, version: null });

describe('CandidateList: види й резерв (Q-120)', () => {
  const api = {
    searchCandidates: vi.fn(() => of({ items: [row('k1', 12), row('k2', null)], nextCursor: null })),
    listCandidateViews: vi.fn(() => of([view('v-all', 'Усі', 9, true), view('v-res', 'Резерв', 3)])),
    runCandidateBulkAction: vi.fn(),
    listStages: vi.fn(() => of([{ code: 'screening', name: 'Скринінг', sortOrder: 2 }, { code: 'received', name: 'Резюме отримано', sortOrder: 1 }])),
    listVacancies: vi.fn(() => of([{ id: 'v1', title: 'Агроном', departmentName: 'Поле', status: 'open' }, { id: 'v2', title: 'Водій', departmentName: 'Гараж', status: 'closed' }])),
  };
  async function setup(perms: string[], url = '/candidates') {
    Object.values(api).forEach((m) => m.mockClear());
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter(listRoutes('candidates', CandidateList)), provideFakeAuth(perms), { provide: RecruitingService, useValue: api }] });
    const h = await openList(url, CandidateList);
    const $ = (t: string) => h.el.querySelector<HTMLElement>(`[data-test="${t}"]`)!;
    return { ...h, $, stable: () => h.harness.fixture.whenStable() };
  }
  const read = ['recruiting.candidate.read'];

  it('вид «Резерв» з лічильником, дні в резерві; фільтр і вид не змішуються', async () => {
    const { el, $, router, stable } = await setup(read);
    expect(el.querySelectorAll('[role=tab]')[1].textContent).toContain('3');
    expect(el.querySelectorAll('[data-test="reserve-days"]').length).toBe(1);
    expect($('reserve-days').textContent).toContain('12 дн.');
    $('tab-v-res').click();
    await stable();
    expect(api.searchCandidates).toHaveBeenLastCalledWith({ body: expect.objectContaining({ viewId: 'v-res', filter: null }) });
    expect(currentQuery(router).get('view')).toBe('v-res');
    const select = $('filter-reserve') as HTMLSelectElement;
    select.value = '1';
    select.dispatchEvent(new Event('change'));
    await stable();
    expect(api.searchCandidates).toHaveBeenLastCalledWith({ body: expect.objectContaining({ viewId: null, filter: { inReserve: true } }) });
    expect(currentQuery(router).get('view')).toBeNull();
  });

  it('фільтри вакансії й етапу діють разом; рядок показує вакансію, етап і бал AI', async () => {
    const { el, $, router, stable } = await setup([...read, 'recruiting.vacancy.read']);
    api.searchCandidates.mockReturnValue(of({ items: [{ ...row('k3', null), activeApplications: 2, primaryApplication: { id: 'a', number: 1, stage: 'screening', stageName: 'Скринінг', stageEnteredAt: '', slaDueAt: null, isOverdue: true, vacancyId: 'v1', vacancyTitle: 'Агроном', version: 1, aiScore: 82 } }], nextCursor: null }) as never);
    const pick = async (t: string, v: string) => { const s = $(t) as HTMLSelectElement; s.value = v; s.dispatchEvent(new Event('change')); await stable(); };
    expect([...($('filter-vacancy') as HTMLSelectElement).options].map((o) => o.value)).toEqual(['', 'v1']);
    await pick('filter-vacancy', 'v1');
    await pick('filter-stage', 'screening');
    expect(api.searchCandidates).toHaveBeenLastCalledWith({ body: expect.objectContaining({ filter: { vacancyIds: ['v1'], stages: ['screening'], applicationStatuses: ['active'] } }) });
    expect(currentQuery(router).get('stage')).toBe('screening');
    expect($('row-vacancy').textContent).toBe('Агроном');
    expect($('row-more').textContent).toBe('+1');
    expect($('row-stage').textContent).toBe('Скринінг');
    expect($('row-overdue')).not.toBeNull();
    expect($('row-score').textContent).toContain('82');
    $('reset').click();
    await stable();
    expect(api.searchCandidates).toHaveBeenLastCalledWith({ body: expect.objectContaining({ filter: null }) });
    expect(el.querySelector('[data-test=reset]')).toBeNull();
    api.searchCandidates.mockReturnValue(of({ items: [row('k1', 12), row('k2', null)], nextCursor: null }));
  });

  it('пошук до 3 символів не надсилається: підказка', async () => {
    const { $, stable } = await setup(read);
    const input = $('search') as HTMLInputElement;
    input.value = 'Ів';
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await stable();
    expect($('search-short')).not.toBeNull();
    expect(api.searchCandidates).toHaveBeenCalledTimes(1);
  });

  it('без права змінювати кандидатів вибору немає', async () => {
    const { $ } = await setup(read);
    expect($('pick')).toBeNull();
  });

  it('масовий вихід із резерву: прапорець не відкриває картку, підсумок показує пропущених', async () => {
    api.runCandidateBulkAction.mockReturnValue(of({ operationId: 'o', total: 2, succeeded: 1, failed: 1, messages: { not_in_reserve: 'Кандидат не в резерві' },
      items: [{ id: 'k1', ok: true, code: 'ok' }, { id: 'k2', ok: false, code: 'not_in_reserve' }] }));
    const { el, $, router, stable } = await setup([...read, 'recruiting.candidate.write']);
    el.querySelectorAll<HTMLElement>('[data-test="pick"]').forEach((c) => c.click());
    await stable();
    expect(currentQuery(router).get('peek')).toBeNull();
    $('bulk-reserve-leave').click();
    await stable();
    const reason = $('reserve-reason') as HTMLTextAreaElement;
    reason.value = ' Знайшов роботу ';
    reason.dispatchEvent(new Event('input'));
    $('reserve-confirm').click();
    await stable();
    expect(api.runCandidateBulkAction).toHaveBeenCalledWith({ 'Idempotency-Key': expect.any(String), body: expect.objectContaining({
      action: 'leave_reserve', selection: expect.objectContaining({ ids: ['k1', 'k2'] }), params: expect.objectContaining({ comment: 'Знайшов роботу', reserveMode: null }) }) });
    expect(el.textContent).toContain('Виконано: 1 із 2');
    expect(el.textContent).toContain('Кандидат не в резерві: 1');
    expect($('bulk-bar')).toBeNull();
  });
});
