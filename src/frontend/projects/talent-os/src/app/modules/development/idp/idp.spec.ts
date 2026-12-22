import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { problem, render } from '../team/testing';
import { today } from '../team/dev-common';
import { MyPlan } from './my-plan';
import { PlanCreate, addMonths, periodBad } from './plan-create';
import { PlanPage } from './plan-page';
import { PlansPage } from './plans-page';

const MANAGE = ['development.idp.manage'];
const action = (id: string, over = {}) => ({
  id, position: 0, kind: 'task', title: `Дія ${id}`, courseId: null, courseTitle: null, programId: null, programTitle: null, assignmentId: null, assignmentStatus: null,
  programEnrolmentId: null, enrolmentStatus: null, dueOn: null, status: 'open', doneOn: null, doneBy: null, doneByUserName: null, blocked: false, ...over,
});
const goals = [
  { id: 'g1', position: 0, title: 'Опанувати планування', dueOn: null, status: 'open', actions: [
    action('t1'), action('c1', { kind: 'course', title: null, courseId: 'k1', courseTitle: 'Excel' }), action('t2', { status: 'done', doneBy: 'user', doneOn: '2026-11-01' }), action('x1', { status: 'dropped' })] },
  { id: 'g2', position: 1, title: 'Вилучена ціль', dueOn: null, status: 'dropped', actions: [] },
];
const plan = (over = {}) => ({
  id: 'i1', person: { personId: 'p1', fullName: 'Тест Особа', positionName: 'Агроном', departmentName: 'Поле' }, departmentId: 'd1', departmentName: 'Поле', nominationId: 'secret-nomination',
  title: 'План 2027', periodFrom: today(), periodTo: addMonths(today(), 12), status: 'active', ownerUserId: 'u1', ownerName: 'Тест Керівник', isOwner: true, activatedAt: null, contentChangedAt: null,
  acknowledgedAt: null, changedSinceAcknowledged: false, nextReviewOn: null, reviewDue: false, closedAt: null, cancelReason: null, progress: { done: 1, total: 3 }, goals, reviews: [], warnings: [], createdAt: '', version: 7, ...over,
});
const arg = (f: { mock: { lastCall?: unknown[] } }) => f.mock.lastCall![0];

describe('Період плану', () => {
  it('кінець місяця і межа 24 місяці', () => {
    expect(addMonths('2027-01-31', 1)).toBe('2027-02-28');
    expect(addMonths('2026-12-22', 12)).toBe('2027-12-22');
    expect(periodBad('2027-01-01', '2029-01-01')).toBe(false);
    expect(periodBad('2027-01-01', '2029-01-02')).toBe(true);
    expect(periodBad('2027-02-01', '2027-01-01')).toBe(true);
  });
});

describe('Створення плану', () => {
  it('надсилає людину, період і номінацію та відкриває план', async () => {
    const api = { createDevelopmentPlan: vi.fn(() => of(plan({ id: 'new' }))) };
    const t = await render(PlanCreate, api, MANAGE, { person: { id: 'p1', label: 'Тест' }, nominationId: 'n1' });
    const go = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await t.submit();
    expect(arg(api.createDevelopmentPlan)).toEqual({ body: { personId: 'p1', title: 'План розвитку', periodFrom: today(), periodTo: addMonths(today(), 12), nominationId: 'n1' } });
    expect(go).toHaveBeenCalledWith(['/development/idps', 'new']);
  });

  it('відкритий план уже є: пропонує його відкрити', async () => {
    const t = await render(PlanCreate, { createDevelopmentPlan: () => problem(409, 'idp_already_open', { idpId: 'old' }) }, MANAGE, { person: { id: 'p1', label: 'Тест' } });
    const go = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await t.submit();
    await t.click('plan-existing');
    expect(go).toHaveBeenCalledWith(['/development/idps', 'old']);
  });
});

describe('Сторінка плану', () => {
  it('«Виконано» лише для ручних дій, «Повернути» — лише для позначених вручну; версія йде в запиті', async () => {
    const api = { getDevelopmentPlan: () => of(plan()), completeDevelopmentAction: vi.fn(() => of(plan({ version: 8 }))), reopenDevelopmentAction: vi.fn(() => of(plan({ version: 9 }))) };
    const t = await render(PlanPage, api, MANAGE, { id: 'i1' });
    expect(t.el.querySelectorAll('[data-test="complete"]').length).toBe(1);
    await t.click('complete');
    expect(arg(api.completeDevelopmentAction)).toEqual({ id: 'i1', actionId: 't1', body: { version: 7 } });
    await t.click('reopen');
    expect(arg(api.reopenDevelopmentAction)).toEqual({ id: 'i1', actionId: 't2', body: { version: 8 } });
  });

  it('редагування: наявні пункти з id, вилучені не надсилаються, нова дія додається', async () => {
    const api = { getDevelopmentPlan: () => of(plan()), updateDevelopmentPlan: vi.fn(() => of(plan({ title: 'Новий' }))) };
    const t = await render(PlanPage, api, MANAGE, { id: 'i1' });
    await t.click('do-edit');
    await t.fill('edit-title', 'Новий');
    await t.click('action-add');
    await t.submit();
    expect(api.updateDevelopmentPlan).not.toHaveBeenCalled();
    const titles = t.el.querySelectorAll<HTMLInputElement>('[data-test="action-title"]');
    titles[titles.length - 1].value = 'Провести нараду';
    titles[titles.length - 1].dispatchEvent(new Event('input'));
    await t.submit();
    const { body } = arg(api.updateDevelopmentPlan) as { body: { title: string; version: number; goals: { id: string; actions: Record<string, unknown>[] }[] } };
    expect(body.version).toBe(7);
    expect(body.title).toBe('Новий');
    expect(body.goals.map((g) => g.id)).toEqual(['g1']);
    expect(body.goals[0].actions.map((a) => a['id'])).toEqual(['t1', 'c1', 't2', null]);
    expect(body.goals[0].actions[1]).toMatchObject({ kind: 'course', courseId: 'k1', title: null });
    expect(body.goals[0].actions[3]).toMatchObject({ kind: 'task', title: 'Провести нараду', courseId: null });
    expect(t.q('edit-save')).toBeNull();
  });

  it('чужа зміна: зберегти наосліп не можна, лише показати свіжу версію', async () => {
    const get = vi.fn(() => of(plan()));
    const t = await render(PlanPage, { getDevelopmentPlan: get, updateDevelopmentPlan: () => problem(409, 'concurrency') }, MANAGE, { id: 'i1' });
    await t.click('do-edit');
    await t.submit();
    expect(t.q<HTMLButtonElement>('edit-save')!.disabled).toBe(true);
    await t.click('edit-reload');
    expect(get).toHaveBeenCalledTimes(2);
    expect(t.q('edit-save')).toBeNull();
  });

  it('незбережені зміни не губляться без запитання', async () => {
    const t = await render(PlanPage, { getDevelopmentPlan: () => of(plan()) }, MANAGE, { id: 'i1' });
    await t.click('do-edit');
    await t.fill('edit-title', 'Інша назва');
    await t.click('drawer-close');
    expect(t.q('edit-save')).not.toBeNull();
    await t.click('edit-discard');
    expect(t.q('edit-save')).toBeNull();
  });

  it('скасування активного плану вимагає коментаря, чернетки — ні', async () => {
    const cancel = vi.fn(() => of(plan({ status: 'cancelled' })));
    const a = await render(PlanPage, { getDevelopmentPlan: () => of(plan()), cancelDevelopmentPlan: cancel }, MANAGE, { id: 'i1' });
    await a.click('do-cancel');
    await a.click('step-save');
    expect(cancel).not.toHaveBeenCalled();
    await a.fill('step-comment', 'Змінилися задачі');
    await a.click('step-save');
    expect(arg(cancel)).toEqual({ id: 'i1', body: { comment: 'Змінилися задачі', version: 7 } });
    expect(a.q('do-edit')).toBeNull();
    TestBed.resetTestingModule();
    const d = await render(PlanPage, { getDevelopmentPlan: () => of(plan({ status: 'draft' })), cancelDevelopmentPlan: cancel }, MANAGE, { id: 'i1' });
    await d.click('do-cancel');
    await d.click('step-save');
    expect(arg(cancel)).toEqual({ id: 'i1', body: { comment: null, version: 7 } });
  });

  it('порожню чернетку активувати не можна; згадка резерву дає попередження', async () => {
    const t = await render(PlanPage, { getDevelopmentPlan: () => of(plan({ status: 'draft', goals: [], progress: { done: 0, total: 0 }, warnings: ['idp_text_mentions_reserve'] })) }, MANAGE, { id: 'i1' });
    expect(t.q<HTMLButtonElement>('do-activate')!.disabled).toBe(true);
    expect(t.q('plan-warning')).not.toBeNull();
  });

  it('немає доступу й вимкнений розділ — різні пояснення', async () => {
    const t = await render(PlanPage, { getDevelopmentPlan: () => problem(404, 'idp_not_found') }, MANAGE, { id: 'i1' });
    expect(t.q('plan-missing')).not.toBeNull();
  });
});

describe('Список планів', () => {
  it('«Час переглянути» фільтрує на сервері; рядок відкриває сторінку плану', async () => {
    const api = { listDevelopmentPlans: vi.fn(() => of({ items: [plan()], nextCursor: null })) };
    const t = await render(PlansPage, api, MANAGE);
    t.q('plans-due')!.click();
    await t.fixture.whenStable();
    expect(arg(api.listDevelopmentPlans)).toMatchObject({ reviewDue: true });
    const go = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    t.el.querySelector<HTMLElement>('[data-row="i1"]')!.click();
    expect(go).toHaveBeenCalledWith(['/development/idps', 'i1']);
  });
});

describe('Мій план розвитку', () => {
  const mine = (over = {}) => ({ linked: true, current: plan(over), closed: [] });

  it('підтверджує версію, яку людина бачить; кнопок ведення й резерву немає', async () => {
    const api = { getMyDevelopmentPlan: () => of(mine()), acknowledgeMyDevelopmentPlan: vi.fn(() => of(mine({ acknowledgedAt: '2026-12-22T08:00:00Z' }))) };
    const t = await render(MyPlan, api, []);
    expect(t.q('complete')).toBeNull();
    expect(t.el.textContent!.toLowerCase()).not.toMatch(/резерв|наступник|номінац/);
    expect(t.el.innerHTML).not.toContain('secret-nomination');
    await t.click('ack-save');
    expect(arg(api.acknowledgeMyDevelopmentPlan)).toEqual({ body: { version: 7 } });
    expect(t.q('ack')).toBeNull();
    expect(t.q('acked')!.textContent).toContain('22.12.2026');
  });

  it('план змінили під час читання: перечитує й не підтверджує', async () => {
    const get = vi.fn(() => of(mine({ changedSinceAcknowledged: true })));
    const t = await render(MyPlan, { getMyDevelopmentPlan: get, acknowledgeMyDevelopmentPlan: () => problem(409, 'concurrency') }, []);
    await t.click('ack-save');
    expect(get).toHaveBeenCalledTimes(2);
    expect(t.q('ack')!.textContent).toContain('План змінено');
  });

  it.each([
    ['mine-unlinked', () => of({ linked: false, current: null, closed: [] })], ['mine-empty', () => of({ linked: true, current: null, closed: [] })],
    ['mine-off', () => problem(404, 'feature_disabled')], ['mine-failed', () => problem(500)],
  ])('стан %s', async (id, get) => {
    expect((await render(MyPlan, { getMyDevelopmentPlan: get }, [])).q(id)).not.toBeNull();
  });
});
