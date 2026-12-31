import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { PersonPanel } from './person-panel';
import { TeamPage } from './team-page';
import { problem, render } from './testing';

const READ = ['development.team.read'];
const MANAGER = [...READ, 'development.assign.team', 'development.idp.manage'];
const row = (id: string, over = {}) => ({ personId: id, fullName: `Тест Особа ${id}`, positionName: 'Агроном', assigned: 1, inProgress: 0, completedYear: 2, overdue: 1, ...over });
const summary = { employees: 4, assigned: 1, inProgress: 1, completed: 2, overdue: 1, inLearningPercent: 50, mandatoryCompletionPercent: 40 };
const course = { id: 'c1', title: 'Excel', provider: null };
const assignment = (id: string, over = {}) => ({ id, courseTitle: `Курс ${id}`, kind: 'recommended', assignmentSource: 'team', status: 'assigned', displayStatus: 'assigned', dueOn: null, ...over });
const person = { personId: 'p1', fullName: 'Тест Особа p1', positionName: 'Агроном', departmentName: 'Поле', completions: [], assignments: [
  assignment('a1'), assignment('a2', { kind: 'mandatory', assignmentSource: 'manual' }), assignment('a3', { status: 'cancelled', displayStatus: 'cancelled' })] };

const teamApi = (over: Record<string, unknown> = {}) => ({
  getLearningTeamSummary: vi.fn(() => of(summary)),
  getLearningTeamEffectiveness: vi.fn(() => of({ people: 2, completions: 3, hours: 12.5, hoursPerPerson: 6.3, averageRating: null, topCourses: [{ courseId: 'c1', courseTitle: 'Вигаданий курс', completions: 3 }] })), listLearningTeam: vi.fn(() => of({ items: [row('p1'), row('p2')], nextCursor: null })),
  listLearningCourses: vi.fn(() => of({ items: [course], nextCursor: null })), recommendLearning: vi.fn(() => of({ created: 2, skipped: 0, assignmentIds: [] })), ...over,
});

describe('Навчання команди', () => {
  it('рекомендує курс кільком людям одним запитом', async () => {
    const api = teamApi();
    const t = await render(TeamPage, api, MANAGER);
    t.el.querySelectorAll<HTMLInputElement>('[data-test="team-pick"]').forEach((c) => c.click());
    await t.fixture.whenStable();
    await t.click('team-recommend');
    await t.submit();
    expect(api.recommendLearning).not.toHaveBeenCalled();
    await t.click('pick-option');
    await t.submit();
    expect((api.recommendLearning.mock.lastCall as unknown[])[0]).toEqual({ body: { courseId: 'c1', personIds: ['p1', 'p2'], dueOn: null } });
    expect(t.q('team-recommend')).toBeNull();
    expect(api.listLearningTeam).toHaveBeenCalledTimes(2);
  });

  it('без права рекомендувати вибору людей немає', async () => {
    const t = await render(TeamPage, teamApi(), READ);
    expect(t.q('team-pick')).toBeNull();
    expect(t.q('to-reserve')).toBeNull();
  });

  it('ефективність навчання: години, популярні курси, замало оцінок — пояснення', async () => {
    const { el } = await render(TeamPage, teamApi(), READ);
    const text = el.querySelector('[data-test="team-effect"]')!.textContent!;
    for (const t of ['12.5', '6.3', 'Вигаданий курс (3)', 'Оцінок ще замало']) expect(text).toContain(t);
  });

  it('прізвище йде на сервер, але не в адресу', async () => {
    const api = teamApi();
    const t = await render(TeamPage, api, READ);
    await t.fill('team-q', 'Вигаданий', 'change');
    expect((api.listLearningTeam.mock.lastCall as unknown[])[0]).toMatchObject({ q: 'Вигаданий' });
    expect(decodeURIComponent(TestBed.inject(Router).url)).not.toContain('Вигаданий');
  });

  it('порожня сторінка фільтра з продовженням дає шукати далі', async () => {
    const list = vi.fn().mockReturnValueOnce(of({ items: [], nextCursor: 'n1' })).mockReturnValue(of({ items: [row('p9')], nextCursor: null }));
    const t = await render(TeamPage, teamApi({ listLearningTeam: list }), READ);
    await t.click('team-more');
    expect(list.mock.lastCall![0]).toMatchObject({ cursor: 'n1' });
    expect(t.el.textContent).toContain('Тест Особа p9');
  });

  it.each([['team-off', 404, 'feature_disabled'], ['team-failed', 500, undefined]])('стан %s', async (id, status, code) => {
    const t = await render(TeamPage, teamApi({ listLearningTeam: () => problem(status, code) }), READ);
    expect(t.q(id)).not.toBeNull();
  });
});

describe('Картка навчання працівника', () => {
  it('скасувати можна лише рекомендацію команди, після підтвердження', async () => {
    const api = { getLearningPerson: vi.fn(() => of(person)), cancelLearningRecommendation: vi.fn(() => of(null)) };
    const t = await render(PersonPanel, api, MANAGER, { personId: 'p1' });
    expect(t.q('person-active')!.querySelectorAll('li').length).toBe(2);
    expect(t.el.querySelectorAll('[data-test="rec-cancel"]').length).toBe(1);
    await t.click('rec-cancel');
    expect(api.cancelLearningRecommendation).not.toHaveBeenCalled();
    await t.click('rec-cancel-confirm');
    expect((api.cancelLearningRecommendation.mock.lastCall as unknown[])[0]).toEqual({ assignmentId: 'a1' });
    expect(api.getLearningPerson).toHaveBeenCalledTimes(2);
  });

  it('лише читання: без дій', async () => {
    const t = await render(PersonPanel, { getLearningPerson: () => of(person) }, READ, { personId: 'p1' });
    for (const id of ['rec-cancel', 'person-recommend', 'person-plan']) expect(t.q(id)).toBeNull();
  });
});
