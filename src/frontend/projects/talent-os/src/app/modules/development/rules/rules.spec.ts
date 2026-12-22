import { LearningRuleDto } from 'api';
import { of, throwError } from 'rxjs';
import { PERM, conflict, directoryApi, mountAdmin, page } from '../../../../testing/dev-admin';
import { Rules } from './rules';

const rule = (id: string, over: Partial<LearningRuleDto> = {}): LearningRuleDto => ({
  id, title: `Вигадане правило ${id}`, trigger: 'hire', target: 'course', courseId: 'c1', programId: null, targetTitle: 'Вступний інструктаж', kind: 'mandatory', dueDays: 7,
  departmentIds: ['d1'], positionIds: [], skipIfCompleted: true, status: 'draft', activatedAt: null, firstActivatedAt: null, createdAt: '2026-12-01T08:00:00Z', version: 2, ...over,
});
const ALL = [PERM.read, PERM.rule, PERM.assign, PERM.events];

describe('Керування навчанням: правила', () => {
  const make = () => ({
    ...directoryApi(), listLearningRules: vi.fn(() => page([rule('r1')])), listLearningRuleApplications: vi.fn(() => page<unknown>([])),
    listLearningPrograms: vi.fn(() => page([{ id: 'g1', title: 'Адаптація', courses: [] }])), createLearningRule: vi.fn(() => of({})), updateLearningRule: vi.fn(() => of({})),
    activateLearningRule: vi.fn(() => of({}) as never), pauseLearningRule: vi.fn(() => of({})), archiveLearningRule: vi.fn(() => of({})),
  });
  let api: ReturnType<typeof make>;
  beforeEach(() => { api = make(); });

  it('кожне правило в списку пояснено словами', async () => {
    const p = await mountAdmin(Rules, api, ALL);
    expect(p.el.textContent).toContain('Коли людину прийнято на роботу у підрозділах: Тестовий підрозділ (разом із підпорядкованими), система призначає обов\'язковий курс «Вступний інструктаж» зі строком 7 дн.');
  });

  it('порожній список веде до створення; без курсу правило не зберігається', async () => {
    api.listLearningRules.mockReturnValue(page<LearningRuleDto>([]));
    const p = await mountAdmin(Rules, api, ALL);
    expect(p.text('rules-empty')).toContain('Правил ще немає');
    await p.click('rule-create');
    await p.type('rule-title', 'Новачкам');
    await p.submit('rule-form');
    expect(api.createLearningRule).not.toHaveBeenCalled();
  });

  it('правило для програми: виду й строку немає ні у формі, ні в поясненні', async () => {
    const p = await mountAdmin(Rules, api, ALL);
    await p.click('rule-create');
    await p.type('rule-title', 'Новим керівникам');
    await p.change('rule-trigger', 'manager');
    await p.change('rule-target', 'program');
    expect(p.$('rule-days')).toBeNull();
    await p.pick('rule-goal');
    expect(p.text('rule-say')).toContain('Коли працівник стає керівником підрозділу в будь-якому підрозділі, система записує на програму «Адаптація».');
    await p.submit('rule-form');
    expect((api.createLearningRule.mock.calls as unknown[][])[0][0]).toEqual({ body: { title: 'Новим керівникам', trigger: 'manager', target: 'program', courseId: null, programId: 'g1',
      kind: 'mandatory', dueDays: null, departmentIds: [], positionIds: [], skipIfCompleted: true, version: null } });
  });

  it('резерв і наставник: правило лише пропонує, журналу людей немає', async () => {
    api.listLearningRules.mockReturnValue(page([rule('r1', { trigger: 'reserve', status: 'active' })]));
    const p = await mountAdmin(Rules, api, ALL);
    await p.openRow();
    expect(p.text('rule-words')).toContain("Коли людину внесено до кадрового резерву у підрозділах: Тестовий підрозділ (разом із підпорядкованими), система пропонує координатору призначити обов'язковий курс");
    expect(p.text('rule-proposes')).toContain('лише пропонує');
    expect(p.$('rule-log')).toBeNull();
    expect(api.listLearningRuleApplications).not.toHaveBeenCalled();
  });

  it('форма попереджає, що для резерву HRM сам нічого не призначить', async () => {
    const p = await mountAdmin(Rules, api, ALL);
    await p.click('rule-create');
    expect(p.text('rule-form')).not.toContain('нічого не призначить сам');
    await p.change('rule-trigger', 'mentor');
    expect(p.text('rule-form')).toContain('нічого не призначить сам');
    expect(p.text('rule-say')).toContain('Коли людина стає наставником наступника з резерву');
  });

  it('правило, яке вже запускали: подія й курс закриті, решту змінити можна', async () => {
    api.listLearningRules.mockReturnValue(page([rule('r1', { status: 'paused', firstActivatedAt: '2026-12-02T08:00:00Z', positionIds: ['gone'] })]));
    const p = await mountAdmin(Rules, api, ALL);
    await p.openRow();
    await p.click('rule-edit');
    expect((p.$('rule-trigger') as HTMLSelectElement).disabled).toBe(true);
    expect((p.$('rule-target') as HTMLSelectElement).disabled).toBe(true);
    expect(p.$('rule-goal')!.querySelector('[data-test="pick-clear"]')).toBeNull();
    expect(p.text('rule-positions')).toContain('Посада, якої зараз немає');
    await p.type('rule-days', '14');
    await p.submit('rule-form');
    expect((api.updateLearningRule.mock.calls as unknown[][])[0][0]).toMatchObject({ id: 'r1', body: { trigger: 'hire', courseId: 'c1', dueDays: 14, positionIds: ['gone'], version: 2 } });
  });

  it('запуск: пояснення й підтвердження, з версією; конфлікт перечитує список', async () => {
    api.activateLearningRule.mockReturnValue(throwError(() => conflict()) as never);
    const p = await mountAdmin(Rules, api, ALL);
    await p.openRow();
    expect(p.$('rule-pause')).toBeNull();
    await p.click('rule-activate');
    expect(api.activateLearningRule).not.toHaveBeenCalled();
    await p.click('rule-move-yes');
    expect(api.activateLearningRule).toHaveBeenCalledWith({ id: 'r1', body: { version: 2 } }, expect.anything());
    expect(p.$('rule-words')).toBeNull();
    expect(api.listLearningRules).toHaveBeenCalledTimes(2);
  });

  it('спрацювання: причина для кожної людини, фільтр за результатом; архівне правило без дій', async () => {
    api.listLearningRules.mockReturnValue(page([rule('r1', { status: 'archived' })]));
    api.listLearningRuleApplications.mockReturnValue(page<unknown>([{ triggerEventId: 't1', trigger: 'hire', person: { id: 'p1', name: 'Тест Новачок' }, occurredOn: '2026-12-03', at: '2026-12-04T05:00:00Z', outcome: 'skipped_completed', assignmentId: null, programEnrolmentId: null }]));
    const p = await mountAdmin(Rules, api, ALL);
    await p.openRow();
    expect(p.text('rule-log')).toContain('Пропущено: уже пройдено');
    for (const k of ['rule-activate', 'rule-edit', 'rule-archive']) expect(p.$(k)).toBeNull();
    await p.change('rule-outcome', 'assigned');
    expect(api.listLearningRuleApplications).toHaveBeenLastCalledWith({ id: 'r1', outcome: 'assigned', cursor: undefined }, expect.anything());
  });
});
