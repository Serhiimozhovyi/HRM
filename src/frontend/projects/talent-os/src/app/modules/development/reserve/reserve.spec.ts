import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { problem, render } from '../team/testing';
import { KeyPositionCreate } from './key-position-create';
import { KeyPositionPage } from './key-position-page';
import { NominateDrawer } from './nominate-drawer';
import { NominationPanel } from './nomination-panel';
import { ReservePage } from './reserve-page';

const READ = ['development.reserve.read'];
const MANAGE = ['development.reserve.manage', 'development.team.read', 'org.department.read'];
const person = { personId: 'p1', fullName: 'Тест Наступник', positionName: 'Агроном', departmentName: 'Поле' };
const successor = {
  nominationId: 'n1', person, readiness: 'one_year', mentor: null, learning: { completedYear: 2, overdue: 0 }, idp: null, assessment: null, lastReviewOn: '2026-01-10', nextReviewOn: '2027-01-10', reviewOverdue: false,
};
const key = (over = {}) => ({
  id: 'k1', positionId: 'pos1', positionName: 'Головний агроном', departmentId: 'd1', departmentName: 'Поле', status: 'active', note: null, successors: 1, readyNow: 0, bestReadiness: 'one_year',
  coverage: 'not_ready', nextReviewOn: '2027-01-10', canManage: true, createdAt: '', version: 3, holders: [], successorList: [successor], ...over,
});
const nomination = (over = {}) => ({
  id: 'n1', keyPositionId: 'k1', positionName: 'Головний агроном', keyPositionDepartmentId: 'd1', keyPositionDepartmentName: 'Поле', person, readiness: 'one_year', mentor: null, source: 'manual', status: 'active',
  closedReason: null, nominatedAt: '', lastReviewOn: '2026-01-10', nextReviewOn: '2027-01-10', reviewOverdue: false, closedAt: null, learning: { completedYear: 2, overdue: 0 }, idp: null, canManage: true,
  justification: 'Вигадане обґрунтування', closeComment: null, reviews: [], version: 5, ...over,
});
const summary = { keyPositions: 1, covered: 1, readyNow: 0, withoutSuccessors: 0, nominees: 1, mentors: 0, reviewOverdue: 0 };
const arg = (f: { mock: { lastCall?: unknown[] } }) => f.mock.lastCall![0];

describe('Кадровий резерв: список', () => {
  const api = () => ({
    getReserveSummary: () => of(summary), listReserveKeyPositions: vi.fn(() => of({ items: [key()], nextCursor: null })), listReserveNominations: vi.fn(() => of({ items: [nomination()], nextCursor: null })),
    getReserveNomination: vi.fn(() => of(nomination())),
  });

  it('наступників читає лише на їхній вкладці; прізвища немає в адресі', async () => {
    const a = api();
    const t = await render(ReservePage, a, MANAGE);
    expect(a.listReserveNominations).not.toHaveBeenCalled();
    await t.click('tab-people');
    expect(a.listReserveNominations).toHaveBeenCalledTimes(1);
    t.el.querySelector<HTMLElement>('[data-row="n1"]')!.click();
    await t.fixture.whenStable();
    expect(arg(a.getReserveNomination)).toEqual({ id: 'n1' });
    expect(decodeURIComponent(TestBed.inject(Router).url)).not.toContain('Тест');
  });

  it('керівник бачить без створення й без наставників', async () => {
    const t = await render(ReservePage, api(), READ);
    expect(t.q('key-create')).toBeNull();
    expect(t.q('reserve-summary')!.textContent).not.toContain('Наставників');
  });

  it('вимкнений розділ', async () => {
    const t = await render(ReservePage, { ...api(), listReserveKeyPositions: () => problem(404, 'feature_disabled') }, MANAGE);
    expect(t.q('reserve-off')).not.toBeNull();
    expect(t.q('key-create')).toBeNull();
  });
});

describe('Ключова посада', () => {
  it('404 — однакове пояснення без причини', async () => {
    const t = await render(KeyPositionPage, { getReserveKeyPosition: () => problem(404, 'key_position_not_found') }, MANAGE, { id: 'k1' });
    expect(t.q('key-missing')!.textContent).toContain('не знайдено, або у вас немає до нього доступу');
    expect(t.el.textContent).not.toMatch(/номін|наступник|обіймаєте/i);
  });

  it('архів попереджає про закриття номінацій і надсилає версію', async () => {
    const api = { getReserveKeyPosition: () => of(key()), archiveReserveKeyPosition: vi.fn(() => of(key({ status: 'archived', successorList: [] }))) };
    const t = await render(KeyPositionPage, api, MANAGE, { id: 'k1' });
    await t.click('archive');
    expect(t.el.querySelector('ui-dialog')!.textContent).toContain('Усі номінації');
    await t.click('archive-confirm');
    expect(arg(api.archiveReserveKeyPosition)).toEqual({ id: 'k1', body: { version: 3 } });
    expect(t.q('nominate')).toBeNull();
  });

  it('керівник лише читає', async () => {
    const t = await render(KeyPositionPage, { getReserveKeyPosition: () => of(key({ canManage: false })) }, READ, { id: 'k1' });
    expect(t.q('successor')).not.toBeNull();
    expect(t.q('nominate')).toBeNull();
    expect(t.q('archive')).toBeNull();
  });

  it('створення: посади підрозділу зі штатного розкладу або з довідника навчання', async () => {
    const staffing = vi.fn(() => of([{ positionId: 'pos1', positionName: 'Агроном' }, { positionId: 'pos1', positionName: 'Агроном' }, { positionId: null, positionName: 'Без посади' }]));
    const api = { createReserveKeyPosition: vi.fn(() => of(key())), listLearningPositions: vi.fn(() => of([{ id: 'pos2', name: 'Технік', people: 1 }])) };
    const org = { listDepartments: () => of([{ id: 'd1', name: 'Поле' }]), listStaffingUnits: staffing };
    const t = await render(KeyPositionCreate, api, [...MANAGE, 'org.staffing-unit.read'], {}, org);
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await t.fill('key-department', 'd1', 'change');
    expect(t.q('key-position')!.querySelectorAll('option').length).toBe(2);
    await t.fill('key-position', 'pos1', 'change');
    await t.submit();
    expect(arg(api.createReserveKeyPosition)).toEqual({ body: { departmentId: 'd1', positionId: 'pos1', note: null } });
    TestBed.resetTestingModule();
    const l = await render(KeyPositionCreate, api, MANAGE, {}, org);
    await l.fill('key-department', 'd1', 'change');
    expect(arg(api.listLearningPositions)).toEqual({ departmentId: ['d1'] });
    expect(l.q('key-position')!.textContent).toContain('Технік');
  });
});

describe('Номінація', () => {
  it('без обов\'язкових полів не надсилає; людину шукає на сервері', async () => {
    const api = { listLearningTeam: vi.fn(() => of({ items: [{ personId: 'p1', fullName: 'Тест Наступник', positionName: 'Агроном' }], nextCursor: null })), createReserveNomination: vi.fn(() => of(nomination())) };
    const t = await render(NominateDrawer, api, MANAGE, { keyPositionId: 'k1' });
    expect(t.q('secret-hint')).not.toBeNull();
    await t.submit();
    expect(api.createReserveNomination).not.toHaveBeenCalled();
    await t.fill('pick-q', 'Тест');
    await new Promise((r) => setTimeout(r, 300));
    await t.fixture.whenStable();
    await t.click('pick-option');
    await t.fill('readiness', 'one_year', 'change');
    await t.fill('justification', ' Вигадане ');
    await t.submit();
    expect(arg(api.createReserveNomination)).toEqual({ body: { keyPositionId: 'k1', personId: 'p1', readiness: 'one_year', justification: 'Вигадане', mentorPersonId: null } });
  });

  it('перегляд: чужа зміна лишає введене, повтор іде зі свіжою версією', async () => {
    const review = vi.fn().mockReturnValueOnce(problem(409, 'concurrency')).mockReturnValue(of(nomination({ readiness: 'ready_now', version: 7 })));
    const get = vi.fn().mockReturnValueOnce(of(nomination())).mockReturnValue(of(nomination({ version: 6 })));
    const t = await render(NominationPanel, { getReserveNomination: get, reviewReserveNomination: review }, MANAGE, { nominationId: 'n1' });
    await t.click('do-review');
    await t.fill('review-readiness', 'ready_now', 'change');
    await t.fill('review-comment', 'Готовий');
    await t.submit();
    expect(t.q('nomination-error')!.textContent).toContain('змінив хтось інший');
    await t.submit();
    expect(arg(review)).toEqual({ id: 'n1', body: { readiness: 'ready_now', comment: 'Готовий', nextReviewOn: null, version: 6 } });
    expect(t.q('nomination-error')).toBeNull();
    expect(t.q('do-review')!.closest('footer')).not.toBeNull();
  });

  it('керівник не бачить дій і рядка наставника; закриту номінацію не змінити', async () => {
    const r = await render(NominationPanel, { getReserveNomination: () => of(nomination({ canManage: false, justification: null, reviews: null })) }, READ, { nominationId: 'n1' });
    for (const id of ['do-review', 'do-close', 'mentor', 'nomination-why']) expect(r.q(id)).toBeNull();
    TestBed.resetTestingModule();
    const c = await render(NominationPanel, { getReserveNomination: () => of(nomination({ status: 'removed', closedReason: 'by_hr', closedAt: '2026-12-01T08:00:00Z' })) }, MANAGE, { nominationId: 'n1' });
    expect(c.q('do-review')).toBeNull();
    expect(c.q('nomination-facts')!.textContent).toContain('рішення HR');
  });

  it('закриття — після підтвердження, з версією', async () => {
    const close = vi.fn(() => of(nomination({ status: 'removed' })));
    const t = await render(NominationPanel, { getReserveNomination: () => of(nomination()), closeReserveNomination: close }, MANAGE, { nominationId: 'n1' });
    await t.click('do-close');
    expect(close).not.toHaveBeenCalled();
    await t.click('close-save');
    expect(arg(close)).toEqual({ id: 'n1', body: { comment: null, version: 5 } });
  });
});

describe('Кадровий резерв: пропозиції навчання', () => {
  const proposal = { ruleId: 'r1', nominationId: 'n1', trigger: 'reserve', person, ruleTitle: 'Наступникам', target: 'course', targetTitle: 'Вигаданий курс', kind: 'mandatory', dueDays: 30,
    keyPositionName: 'Головний агроном', keyPositionDepartmentName: 'Поле', since: '2026-12-10T08:00:00Z' };
  const BOTH = [...MANAGE, 'development.assignment.manage'];
  const ids = { body: { ruleId: 'r1', nominationId: 'n1', personId: 'p1' } };
  const api = () => ({
    getReserveSummary: () => of(summary), listReserveKeyPositions: vi.fn(() => of({ items: [key()], nextCursor: null })),
    listReserveProposals: vi.fn(() => of({ items: [proposal], total: 1 })), acceptReserveProposal: vi.fn(() => of({ decision: 'accepted' }) as never), dismissReserveProposal: vi.fn(() => of({ decision: 'dismissed' })),
  });

  it('вкладка лише для тих, хто веде резерв і призначає навчання', async () => {
    const t = await render(ReservePage, api(), MANAGE);
    expect(t.q('tab-proposals')).toBeNull();
  });

  it('призначення лише після попередження; «не потрібно» нічого не призначає', async () => {
    const a = api();
    const t = await render(ReservePage, a, BOTH);
    await t.click('tab-proposals');
    expect(t.q('proposals')!.textContent).toContain('У резерві на посаду «Головний агроном», Поле');
    await t.click('proposal-accept');
    expect(a.acceptReserveProposal).not.toHaveBeenCalled();
    expect(t.el.textContent).toContain('сама назва його не видає');
    await t.click('proposal-yes');
    expect(arg(a.acceptReserveProposal)).toEqual(ids);
    expect(a.listReserveProposals).toHaveBeenCalledTimes(2);
    await t.click('proposal-dismiss');
    expect(arg(a.dismissReserveProposal)).toEqual(ids);
    expect(a.acceptReserveProposal).toHaveBeenCalledTimes(1);
  });

  it('уже вирішено іншим: список оновлюється', async () => {
    const a = api();
    a.acceptReserveProposal.mockReturnValue(problem(409, 'proposal_decided') as never);
    const t = await render(ReservePage, a, BOTH);
    await t.click('tab-proposals');
    await t.click('proposal-accept');
    await t.click('proposal-yes');
    expect(t.q('proposal-yes')).toBeNull();
    expect(a.listReserveProposals).toHaveBeenCalledTimes(2);
  });
});
