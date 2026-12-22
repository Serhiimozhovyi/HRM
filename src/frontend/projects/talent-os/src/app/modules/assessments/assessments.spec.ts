import { HttpErrorResponse } from '@angular/common/http';
import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, CanActivateFn, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { AssessmentCardDto, AssessmentPersonDto, AssessmentResultDto, AssessmentSessionDto, CompetencyModelDto, DevelopmentService, MyAssessmentFormDto, MyAssessmentsDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssessmentFeatures } from './assessments-common';
import { ASSESSMENT_ROUTES } from './assessments.routes';
import { CompetencyModels } from './models';
import { MyAssessments } from './my-assessments';
import { SessionForm } from './session-form';
import { AssessmentSessionPage } from './session-page';
import { AssessmentSessionsPage } from './sessions';
import { AssessmentTeamPage } from './team';

const person = (id: string, name = `Вигаданенко ${id}`): AssessmentPersonDto => ({ personId: id, fullName: name, positionName: 'Агроном', departmentName: 'Демо' });
const progress = { submitted: 1, total: 4, declined: 0 };
const session = (over: Partial<AssessmentSessionDto> = {}): AssessmentSessionDto => ({
  id: 's1', title: 'Вигадана сесія', modelId: 'm1', modelTitle: 'Вигадана модель', modelIsSample: true, roles: ['self', 'manager', 'peer', 'report'], endsOn: '2027-01-15', status: 'draft',
  ownerName: 'HR', canManage: true, minGroup: 3, activatedAt: null, closedAt: null, version: 7,
  subjects: [{ id: 'x1', person: person('p1'), progress, hasConclusion: false, releasedAt: null }], ...over,
});
const result = (over: Partial<AssessmentResultDto> = {}): AssessmentResultDto => ({
  scale: ['Ні', 'Інколи', 'Так'], average: 2.5, withheld: false, groups: [{ group: 'self', score: 3 }, { group: 'colleagues', score: 2.5 }],
  competencies: [{ id: 'c1', category: 'Загальні', title: 'Вигадана компетенція', description: null, scores: [{ group: 'self', score: 3 }, { group: 'colleagues', score: 2.5 }], overall: 2.5 }], ...over,
});
const card = (over: Partial<AssessmentCardDto> = {}): AssessmentCardDto => ({
  id: 'x1', sessionId: 's1', sessionTitle: 'Вигадана сесія', sessionStatus: 'draft', endsOn: '2027-01-15', roles: ['self', 'manager', 'peer', 'report'], minGroup: 3, person: person('p1'),
  raters: [{ person: person('p1'), role: 'self', status: 'invited', hasAccount: true }, { person: person('p2'), role: 'peer', status: 'submitted', hasAccount: false }],
  progress, result: null, comments: null, conclusion: null, releasedAt: null, version: 3, ...over,
});

describe('Оцінка 360', () => {
  const names = ['listAssessmentSessions', 'getAssessmentSession', 'createAssessmentSession', 'updateAssessmentSession', 'activateAssessmentSession', 'closeAssessmentSession', 'cancelAssessmentSession',
    'addAssessmentSubjects', 'listAssessmentDepartments', 'listAssessmentPeople', 'getAssessmentSubject', 'listAssessmentRaterOptions', 'setAssessmentRaters', 'setAssessmentConclusion',
    'releaseAssessmentResult', 'removeAssessmentSubject', 'listCompetencyModels', 'getCompetencyModel', 'createCompetencyModel', 'updateCompetencyModel', 'activateCompetencyModel',
    'archiveCompetencyModel', 'copyCompetencyModel', 'listTeamAssessments', 'getTeamAssessment', 'getMyAssessments', 'getMyAssessmentForm', 'submitMyAssessment', 'declineMyAssessment', 'getMyAssessmentResult'] as const;
  const api = Object.fromEntries(names.map((n) => [n, vi.fn()])) as Record<(typeof names)[number], ReturnType<typeof vi.fn>>;
  const fail = (status: number) => throwError(() => new HttpErrorResponse({ status }));

  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth([]), { provide: DevelopmentService, useValue: api }] });
  });

  async function mount<T>(type: Type<T>, inputs: Record<string, unknown> = {}) {
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const fixture = TestBed.createComponent(type);
    for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const $ = (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`);
    const all = (t: string) => [...el.querySelectorAll<HTMLElement>(`[data-test="${t}"]`)];
    const click = async (t: string) => { $(t)!.click(); await fixture.whenStable(); };
    const type_ = async (e: HTMLElement, value: string) => { (e as HTMLInputElement).value = value; e.dispatchEvent(new Event('input')); await fixture.whenStable(); };
    return { fixture, el, $, all, click, type: type_ };
  }

  it('маршрути: сесії й моделі — manage, результати — read', async () => {
    const run = async (path: string, perms: string[]) => {
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({ providers: [provideRouter([]), provideFakeAuth(perms)] });
      const guard = ASSESSMENT_ROUTES.find((r) => r.path === path)!.canActivate![0] as CanActivateFn;
      const r = await TestBed.runInInjectionContext(() => guard({} as ActivatedRouteSnapshot, { url: '/' } as RouterStateSnapshot));
      return r instanceof UrlTree ? r.toString() : r;
    };
    for (const path of ['', 'models', ':id']) {
      expect(await run(path, ['development.assessment.manage'])).toBe(true);
      expect(await run(path, ['development.assessment.read'])).toBe('/forbidden');
    }
    expect(await run('team', ['development.assessment.read'])).toBe(true);
    expect(await run('team', ['development.assessment.manage'])).toBe('/forbidden');
  });

  it('пункти меню: 404 — вимкнено, є анкети — свій пункт', async () => {
    api.getMyAssessments.mockReturnValue(fail(404));
    const off = TestBed.inject(AssessmentFeatures);
    await off.load();
    expect([off.moduleOn(), off.hasOwn()]).toEqual([false, false]);
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [{ provide: DevelopmentService, useValue: api }] });
    api.getMyAssessments.mockReturnValue(of({ linked: true, tasks: [], results: [{ id: 'r', sessionTitle: 'С', releasedAt: '2026-12-01T00:00:00Z' }] } satisfies MyAssessmentsDto));
    const on = TestBed.inject(AssessmentFeatures);
    await on.load();
    expect([on.moduleOn(), on.hasOwn()]).toEqual([true, true]);
  });

  it('список: порожній стан, вимкнений модуль, збій', async () => {
    api.listAssessmentSessions.mockReturnValue(of({ items: [], nextCursor: null }));
    expect((await mount(AssessmentSessionsPage)).$('as-empty')).not.toBeNull();
    api.listAssessmentSessions.mockReturnValue(fail(404));
    expect((await mount(AssessmentSessionsPage)).$('as-off')).not.toBeNull();
    api.listAssessmentSessions.mockReturnValue(fail(500));
    expect((await mount(AssessmentSessionsPage)).$('as-failed')).not.toBeNull();
  });

  it('форма сесії: єдину чинну модель обрано, тестову позначено, тіло запиту повне', async () => {
    api.listCompetencyModels.mockReturnValue(of({ canManage: true, items: [
      { id: 'm1', title: 'Тестова', status: 'active', isSample: true, competencies: 2, levels: 5 }, { id: 'm2', title: 'Чернетка', status: 'draft', isSample: false, competencies: 1, levels: 5 }] }));
    api.createAssessmentSession.mockReturnValue(of(session()));
    const m = await mount(SessionForm);
    expect(m.$('as-sample')).not.toBeNull();
    expect((m.$('as-f-save') as HTMLButtonElement).disabled).toBe(true);
    await m.type(m.$('as-f-title')!, 'Весняна');
    await m.click('as-f-role-report');
    await m.click('as-f-save');
    expect(api.createAssessmentSession).toHaveBeenCalledWith({ body: { title: 'Весняна', modelId: 'm1', roles: ['self', 'manager', 'peer'], endsOn: expect.stringMatching(/^\d{4}-\d\d-\d\d$/), version: null } });
  });

  it('сесія: запуск з підтвердженням і версією; чужу сесію лише видно', async () => {
    api.getAssessmentSession.mockReturnValue(of(session()));
    api.activateAssessmentSession.mockReturnValue(of(session({ status: 'active', version: 8 })));
    const m = await mount(AssessmentSessionPage, { id: 's1' });
    await m.click('as-activate');
    expect(api.activateAssessmentSession).not.toHaveBeenCalled();
    await m.click('as-confirm');
    expect(api.activateAssessmentSession).toHaveBeenCalledWith({ id: 's1', body: { version: 7 } });
    expect(m.$('as-close')).not.toBeNull();
    await m.click('as-close');
    expect(m.$('as-waiting')?.textContent).toContain('3');

    api.getAssessmentSession.mockReturnValue(of(session({ canManage: false })));
    const read = await mount(AssessmentSessionPage, { id: 's1' });
    expect(read.$('as-readonly')).not.toBeNull();
    for (const t of ['as-activate', 'as-edit', 'as-cancel', 'as-add']) expect(read.$(t)).toBeNull();
    api.getAssessmentSession.mockReturnValue(fail(404));
    expect((await mount(AssessmentSessionPage, { id: 's2' })).$('as-missing')).not.toBeNull();
  });

  it('додавання людей: пошук від 3 літер, уже доданих не показано', async () => {
    api.getAssessmentSession.mockReturnValue(of(session()));
    api.listAssessmentDepartments.mockReturnValue(of({ items: [{ id: 'd1', name: 'Демо', depth: 0 }] }));
    api.listAssessmentPeople.mockReturnValue(of({ items: [person('p1'), person('p5'), person('p6')], truncated: false }));
    api.addAssessmentSubjects.mockReturnValue(of(session()));
    const m = await mount(AssessmentSessionPage, { id: 's1' });
    await m.click('as-add');
    await m.type(m.$('as-add-search')!, 'Ви');
    expect(api.listAssessmentPeople).not.toHaveBeenCalled();
    await m.type(m.$('as-add-search')!, 'Виг');
    expect(m.all('as-add-person')).toHaveLength(2);
    await m.click('as-add-all');
    await m.click('as-add-submit');
    expect(api.addAssessmentSubjects).toHaveBeenCalledWith({ id: 's1', body: { personIds: ['p5', 'p6'] } });
  });

  it('оцінювачі: хто відповів, не прибирається; підказана роль; попередження про поріг', async () => {
    api.getAssessmentSession.mockReturnValue(of(session()));
    api.getAssessmentSubject.mockReturnValue(of(card()));
    api.listAssessmentRaterOptions.mockReturnValue(of({ items: [{ person: person('p2'), suggestedRole: 'peer' }, { person: person('p3'), suggestedRole: 'report' }] }));
    api.setAssessmentRaters.mockReturnValue(of(card({ version: 4 })));
    const m = await mount(AssessmentSessionPage, { id: 's1' });
    await m.click('as-subject');
    expect(m.all('su-drop')).toHaveLength(1);
    expect(m.$('su-no-account')).not.toBeNull();
    expect(m.$('su-few')?.textContent).toContain('3');
    expect(m.all('su-option')).toHaveLength(1);
    await m.click('su-option');
    await m.click('su-raters-save');
    expect(api.setAssessmentRaters).toHaveBeenCalledWith({ id: 'x1', body: { version: 3, raters: [{ personId: 'p1', role: 'self' }, { personId: 'p2', role: 'peer' }, { personId: 'p3', role: 'report' }] } });
  });

  it('після завершення: результат разом для малих груп, висновок і показ працівнику', async () => {
    const closed = card({ sessionStatus: 'closed', result: result(), comments: { named: [{ role: 'manager', strengths: 'Іменний', growth: null }], strengths: ['А', 'Б', 'В'], growth: [] } });
    api.getAssessmentSession.mockReturnValue(of(session({ status: 'closed' })));
    api.getAssessmentSubject.mockReturnValue(of(closed));
    api.setAssessmentConclusion.mockReturnValue(of({ ...closed, conclusion: 'Висновок', version: 4 }));
    api.releaseAssessmentResult.mockReturnValue(of({ ...closed, conclusion: 'Висновок', version: 5, releasedAt: '2026-12-22T10:00:00Z' }));
    const m = await mount(AssessmentSessionPage, { id: 's1' });
    await m.click('as-subject');
    expect(m.$('as-merged')).not.toBeNull();
    expect(m.$('as-result')?.textContent).toContain('2,5');
    expect(m.$('su-search')).toBeNull();
    expect((m.$('su-release') as HTMLButtonElement).disabled).toBe(true);
    await m.type(m.$('su-text')!, 'Висновок');
    await m.click('su-save');
    await m.click('su-release');
    expect(api.releaseAssessmentResult).not.toHaveBeenCalled();
    await m.click('su-release-yes');
    expect(api.releaseAssessmentResult).toHaveBeenCalledWith({ id: 'x1', body: { version: 4 } });
    expect(m.$('su-text')).toBeNull();
    expect(m.$('su-released')).not.toBeNull();
  });

  it('моделі: чернетка з рядків шкали й ознак; чинну лише копіюють', async () => {
    const model: CompetencyModelDto = { id: 'm1', title: 'Тестова', description: null, status: 'active', isSample: true, scale: ['Ні', 'Так'], competencies: [], canManage: true, version: 1 };
    api.listCompetencyModels.mockReturnValue(of({ canManage: true, items: [{ id: 'm1', title: 'Тестова', status: 'active', isSample: true, competencies: 0, levels: 2 }] }));
    api.getCompetencyModel.mockReturnValue(of(model));
    api.createCompetencyModel.mockReturnValue(of({ ...model, status: 'draft' }));
    const m = await mount(CompetencyModels);
    expect(m.$('cm-sample')).not.toBeNull();
    await m.click('cm-open');
    expect(m.$('cm-edit')).toBeNull();
    expect(m.$('cm-copy')).not.toBeNull();
    await m.click('cm-create');
    await m.type(m.$('cm-f-title')!, 'Модель HR');
    await m.type(m.$('cm-f-scale')!, 'Ні');
    await m.type(m.$('cm-c-title')!, 'Команда');
    expect((m.$('cm-save') as HTMLButtonElement).disabled).toBe(true);
    await m.type(m.$('cm-f-scale')!, 'Ні\n\n Так ');
    await m.type(m.$('cm-c-ind')!, 'Допомагає\nСлухає');
    await m.click('cm-save');
    expect(api.createCompetencyModel).toHaveBeenCalledWith({ body: { title: 'Модель HR', description: null, scale: ['Ні', 'Так'], version: null,
      competencies: [{ category: null, title: 'Команда', description: null, indicators: ['Допомагає', 'Слухає'] }] } });
  });

  it('керівник: перелік і картка без коментарів, прихований результат пояснено', async () => {
    api.listTeamAssessments.mockReturnValue(of({ items: [{ id: 'x1', person: person('p1'), sessionTitle: 'С', closedAt: '2026-12-01T10:00:00Z', average: null, levels: 5, released: false }], nextCursor: null }));
    api.getTeamAssessment.mockReturnValue(of({ id: 'x1', person: person('p1'), sessionTitle: 'С', closedAt: '2026-12-01T10:00:00Z', result: result({ withheld: true, groups: [], average: null }), conclusion: null, released: false }));
    const m = await mount(AssessmentTeamPage);
    expect(m.$('tm-list')?.textContent).toContain('—');
    await m.click('tm-open');
    expect(m.$('as-withheld')).not.toBeNull();
    expect(m.$('tm-released')?.textContent).toContain('ще не бачить');
  });

  const form: MyAssessmentFormDto = {
    minGroup: 3, scale: ['Ні', 'Так'], competencies: ['c1', 'c2'].map((id) => ({ id, category: null, title: id, description: null, indicators: [] })),
    task: { id: 't1', sessionTitle: 'С', person: person('p1'), role: 'peer', anonymous: true, endsOn: '2027-01-15', status: 'invited' },
  };
  const mine: MyAssessmentsDto = { linked: true, tasks: [form.task], results: [] };

  it('анкета: анонімність пояснено, усі питання й підтвердження обов\'язкові, taskId — у тілі', async () => {
    api.getMyAssessments.mockReturnValue(of(mine));
    api.getMyAssessmentForm.mockReturnValue(of(form));
    api.submitMyAssessment.mockReturnValueOnce(fail(503)).mockReturnValue(of(undefined));
    const m = await mount(MyAssessments);
    await m.click('my-open');
    expect(m.$('my-privacy')?.textContent).toContain('анонімна');
    const radios = () => [...m.el.querySelectorAll<HTMLInputElement>('input[type=radio]')];
    radios()[1].click();
    await m.fixture.whenStable();
    expect((m.$('my-submit') as HTMLButtonElement).disabled).toBe(true);
    radios()[5].click();
    await m.fixture.whenStable();
    await m.click('my-submit');
    expect(api.submitMyAssessment).not.toHaveBeenCalled();
    await m.click('my-submit-yes');
    // Збій 503: форма з відповідями лишається.
    expect(m.$('my-submit')).not.toBeNull();
    await m.click('my-submit');
    await m.click('my-submit-yes');
    expect(api.submitMyAssessment).toHaveBeenLastCalledWith({ body: { taskId: 't1', scores: [{ competencyId: 'c1', score: 2 }, { competencyId: 'c2', score: null }], strengths: null, growth: null } });
    expect(m.$('my-submit')).toBeNull();
    expect(api.getMyAssessments).toHaveBeenCalledTimes(2);
  });

  it('самооцінка без відмови; без зв\'язку з працівником — пояснення', async () => {
    api.getMyAssessments.mockReturnValue(of(mine));
    api.getMyAssessmentForm.mockReturnValue(of({ ...form, task: { ...form.task, role: 'self', anonymous: false } }));
    const m = await mount(MyAssessments);
    await m.click('my-open');
    expect(m.$('my-decline')).toBeNull();
    expect(m.$('my-privacy')?.textContent).toContain('Самооцінку бачать');
    api.getMyAssessments.mockReturnValue(of({ linked: false, tasks: [], results: [] }));
    expect((await mount(MyAssessments)).$('my-unlinked')).not.toBeNull();
  });
});
