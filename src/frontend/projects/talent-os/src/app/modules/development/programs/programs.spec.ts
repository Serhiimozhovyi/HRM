import { LearningProgramDto, LearningProgramEnrolmentDto } from 'api';
import { of, throwError } from 'rxjs';
import { PERM, conflict, course, directoryApi, mountAdmin, page } from '../../../../testing/dev-admin';
import { kyivToday } from '../admin/admin-common';
import { Programs } from './programs';

const program = (id: string, over: Partial<LearningProgramDto> = {}): LearningProgramDto => ({
  id, title: `Вигадана програма ${id}`, description: null, status: 'active', activeEnrolments: 2, createdAt: '2026-12-01T08:00:00Z', version: 4,
  courses: [{ courseId: 'c1', title: 'Перший', kind: 'mandatory', dueDays: 10, courseStatus: 'active', position: 1 }, { courseId: 'c2', title: 'Другий', kind: 'recommended', dueDays: null, courseStatus: 'archived', position: 2 }] as never, ...over,
});
const enrolment = (id: string, over: Partial<LearningProgramEnrolmentDto> = {}): LearningProgramEnrolmentDto => ({
  id, programId: 'g1', programTitle: 'Вигадана програма g1', personId: 'p1', personName: `Тест Учасник ${id}`, departmentId: 'd1', departmentName: 'Тестовий підрозділ', startedOn: '2026-12-01',
  status: 'active', source: 'manual', ruleId: null, mandatoryDone: 1, mandatoryTotal: 2, cancelReason: null, completedOn: null, version: 9, ...over,
});
const ALL = [PERM.read, PERM.program, PERM.assign, PERM.events];

describe('Керування навчанням: програми', () => {
  const make = () => ({
    ...directoryApi(), listLearningPrograms: vi.fn(() => page([program('g1')])), listLearningProgramEnrolments: vi.fn(() => page([enrolment('e1'), enrolment('e2', { status: 'completed' })])),
    createLearningProgram: vi.fn(() => of({})), updateLearningProgram: vi.fn(() => of({}) as never), archiveLearningProgram: vi.fn(() => of({})), restoreLearningProgram: vi.fn(() => of({})),
    enrolLearningProgram: vi.fn(() => of({ created: 1, alreadyEnrolled: 0, inactive: 0, skippedCourses: 1, existingAssignments: 0, enrolmentIds: ['e9'] })), cancelLearningProgramEnrolment: vi.fn(() => of({}) as never),
  });
  let api: ReturnType<typeof make>;
  beforeEach(() => { api = make(); });

  it('лише читання: склад програми видно, записаних людей не запитує, дій немає', async () => {
    const p = await mountAdmin(Programs, api, [PERM.read]);
    expect(p.$('program-create')).toBeNull();
    await p.openRow();
    expect(p.text('program-courses')).toContain('Перший');
    expect(api.listLearningProgramEnrolments).not.toHaveBeenCalled();
    for (const k of ['program-enrol', 'program-edit', 'program-archive']) expect(p.$(k)).toBeNull();
  });

  it('порожній список пояснює, навіщо програми', async () => {
    api.listLearningPrograms.mockReturnValue(page([]));
    const p = await mountAdmin(Programs, api, ALL);
    expect(p.text('programs-empty')).toContain('Програм ще немає');
  });

  it('створення: без курсів не зберігає; порядок, вид і строк потрапляють у тіло', async () => {
    api.listLearningCourses.mockReturnValueOnce(page([course('c1')])).mockReturnValue(page([course('c2')]));
    const p = await mountAdmin(Programs, api, ALL);
    await p.click('program-create');
    await p.type('program-title', 'Адаптація');
    await p.submit('program-form');
    expect(api.createLearningProgram).not.toHaveBeenCalled();
    await p.pick('program-add');
    await p.pick('program-add');
    await p.type('line-days', '731');
    await p.submit('program-form');
    expect(p.$('program-days-bad')).not.toBeNull();
    expect(api.createLearningProgram).not.toHaveBeenCalled();
    await p.type('line-days', '14');
    p.el.ownerDocument.querySelectorAll<HTMLElement>('[data-test="line-up"]')[1].click();
    await p.stable();
    await p.submit('program-form');
    expect((api.createLearningProgram.mock.calls as unknown[][])[0][0]).toEqual({ body: { title: 'Адаптація', description: null, version: null,
      courses: [{ courseId: 'c2', kind: 'mandatory', dueDays: null }, { courseId: 'c1', kind: 'mandatory', dueDays: 14 }] } });
  });

  it('зміна програми, яку проходять, попереджає про майбутні записи; конфлікт версій закриває форму', async () => {
    api.updateLearningProgram.mockReturnValue(throwError(() => conflict()) as never);
    const p = await mountAdmin(Programs, api, ALL);
    await p.openRow();
    await p.click('program-edit');
    expect(p.text('program-future')).toContain('2');
    await p.submit('program-form');
    expect((api.updateLearningProgram.mock.calls as unknown[][])[0][0]).toMatchObject({ id: 'g1', body: { version: 4 } });
    expect(p.$('program-form')).toBeNull();
    expect(api.listLearningPrograms).toHaveBeenCalledTimes(2);
  });

  it('запис людей: без людей не надсилає, та сама людина не додається двічі', async () => {
    const p = await mountAdmin(Programs, api, ALL);
    await p.openRow();
    await p.click('program-enrol');
    await p.submit('enrol-form');
    expect(api.enrolLearningProgram).not.toHaveBeenCalled();
    await p.pick('enrol-person', 'Тест');
    await p.pick('enrol-person', 'Тест');
    await p.submit('enrol-form');
    expect(api.enrolLearningProgram).toHaveBeenCalledWith({ id: 'g1', body: { personIds: ['p1'], startedOn: kyivToday() } }, expect.anything());
  });

  it('скасування запису: лише для чинного, після підтвердження, з версією', async () => {
    const p = await mountAdmin(Programs, api, ALL);
    await p.openRow();
    expect(p.el.ownerDocument.querySelectorAll('[data-test="enrolment-cancel"]').length).toBe(1);
    await p.click('enrolment-cancel');
    expect(api.cancelLearningProgramEnrolment).not.toHaveBeenCalled();
    await p.click('enrolment-cancel-yes');
    expect(api.cancelLearningProgramEnrolment).toHaveBeenCalledWith({ id: 'e1', body: { version: 9 } }, expect.anything());
    expect(api.listLearningProgramEnrolments).toHaveBeenCalledTimes(2);
  });

  it('архівну програму можна лише відновити', async () => {
    api.listLearningPrograms.mockReturnValue(page([program('g1', { status: 'archived' })]));
    const p = await mountAdmin(Programs, api, ALL, '?status=archived');
    await p.openRow();
    expect(p.$('program-enrol')).toBeNull();
    expect(p.$('program-edit')).toBeNull();
    await p.click('program-restore');
    expect(api.restoreLearningProgram).toHaveBeenCalledWith({ id: 'g1' });
  });
});
