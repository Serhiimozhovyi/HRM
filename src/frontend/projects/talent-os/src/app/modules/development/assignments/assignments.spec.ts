import { HttpErrorResponse } from '@angular/common/http';
import { NEVER, of, throwError } from 'rxjs';
import { PERM, assignment, conflict, directoryApi, mountAdmin, page } from '../../../../testing/dev-admin';
import { kyivToday } from '../admin/admin-common';
import { Assignments } from './assignments';

const ALL = [PERM.read, PERM.assign, PERM.record, PERM.events];

describe('Керування навчанням: призначення', () => {
  const make = () => ({
    ...directoryApi(), listLearningAssignments: vi.fn(() => page([assignment('a1')], { withoutAccount: 0 })), createLearningAssignment: vi.fn(() => of({}) as never),
    recordLearningCompletion: vi.fn(() => of({})), previewLearningBulk: vi.fn(() => of({ alreadyHave: 1, inactive: 0, names: ['Тест Перший', 'Тест Другий'], willReceive: 2 })),
    createLearningBulk: vi.fn(() => of({ created: 2, skippedExisting: 1 })), setLearningAssignmentDue: vi.fn(() => of({}) as never), completeLearningAssignment: vi.fn(() => of({})),
    cancelLearningAssignment: vi.fn(() => of({})), exportLearningAssignments$Response: vi.fn(() => NEVER),
  });
  let api: ReturnType<typeof make>;
  beforeEach(() => { api = make(); });

  it('фільтри з адреси йдуть у список і у вивантаження; повторне натискання не вивантажує двічі', async () => {
    const p = await mountAdmin(Assignments, api, ALL, '?course=c1&status=overdue');
    const filters = { courseId: 'c1', status: 'overdue', departmentId: undefined, kind: undefined, source: undefined };
    expect(api.listLearningAssignments).toHaveBeenLastCalledWith({ ...filters, cursor: undefined }, expect.anything());
    expect(p.text('filter-course')).toContain('Вигаданий курс c1');
    await p.click('export');
    await p.click('export');
    expect(api.exportLearningAssignments$Response).toHaveBeenCalledTimes(1);
    expect(api.exportLearningAssignments$Response).toHaveBeenCalledWith(filters, expect.anything());
  });

  it('без права на запис проходження немає кнопки «Записати пройдене навчання»', async () => {
    const p = await mountAdmin(Assignments, api, [PERM.assign]);
    expect(p.$('open-record')).toBeNull();
    expect(p.$('open-assign')).not.toBeNull();
  });

  it('призначення одному: тіло запиту; ім\'я людини не потрапляє в адресу', async () => {
    const p = await mountAdmin(Assignments, api, ALL);
    await p.click('open-assign');
    await p.submit('assign-form');
    expect(api.createLearningAssignment).not.toHaveBeenCalled();
    await p.pick('assign-person', 'Тест');
    await p.pick('assign-course');
    await p.submit('assign-form');
    expect((api.createLearningAssignment.mock.calls as unknown[][])[0][0]).toEqual({ body: { personId: 'p1', courseId: 'c1', kind: 'mandatory', dueOn: null, dueDays: null, note: null } });
    expect(p.url()).not.toContain('Тест');
  });

  it('курс уже призначено: пояснення замість загальної помилки, форма лишається', async () => {
    api.createLearningAssignment.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'already_assigned', message: 'x', assignmentId: 'a1' } })) as never);
    const p = await mountAdmin(Assignments, api, ALL);
    await p.click('open-assign');
    await p.pick('assign-person', 'Тест');
    await p.pick('assign-course');
    await p.submit('assign-form');
    expect(p.text('assign-error')).toContain('уже призначено');
  });

  it('пройдене поза HRM: оцінка поза межами не надсилається', async () => {
    const p = await mountAdmin(Assignments, api, ALL);
    await p.click('open-record');
    await p.pick('assign-person', 'Тест');
    await p.pick('assign-course');
    await p.type('done-score', '101');
    await p.submit('assign-form');
    expect(api.recordLearningCompletion).not.toHaveBeenCalled();
    await p.type('done-score', '95');
    await p.submit('assign-form');
    expect((api.recordLearningCompletion.mock.calls as unknown[][])[0][0]).toEqual({ body: { personId: 'p1', courseId: 'c1', completedOn: kyivToday(), hours: null, score: 95, note: null } });
  });

  it('масове: спершу перевірка, зміна форми скасовує її, призначення тим самим тілом', async () => {
    const p = await mountAdmin(Assignments, api, ALL);
    await p.click('open-bulk');
    expect(p.$('bulk-assign')).toBeNull();
    await p.pick('bulk-form');
    await p.check('bulk-departments', 'd1');
    await p.submit('bulk-form');
    expect(p.text('bulk-preview')).toContain('Тест Перший');
    expect(p.$('bulk-assign')).not.toBeNull();
    await p.check('bulk-positions', 'pos1');
    expect(p.$('bulk-assign')).toBeNull();
    await p.submit('bulk-form');
    expect(api.createLearningBulk).not.toHaveBeenCalled();
    await p.click('bulk-assign');
    const body = { courseId: 'c1', departmentIds: ['d1'], positionIds: ['pos1'], kind: 'mandatory', dueOn: null, dueDays: null };
    expect(api.previewLearningBulk).toHaveBeenLastCalledWith({ body }, expect.anything());
    expect(api.createLearningBulk).toHaveBeenCalledWith({ body }, expect.anything());
  });

  it('масове: якщо призначати нікому, кнопки призначення немає', async () => {
    api.previewLearningBulk.mockReturnValue(of({ alreadyHave: 3, inactive: 0, names: [], willReceive: 0 }));
    const p = await mountAdmin(Assignments, api, ALL);
    await p.click('open-bulk');
    await p.pick('bulk-form');
    await p.check('bulk-departments', 'd1');
    await p.submit('bulk-form');
    expect(p.text('bulk-preview')).toContain('Призначати нікому');
    expect(p.$('bulk-assign')).toBeNull();
  });

  it('строк: обов\'язковому курсу дата потрібна; конфлікт версій перечитує список', async () => {
    api.listLearningAssignments.mockReturnValue(page([assignment('a1', { kind: 'mandatory', dueOn: '2099-01-10' })], { withoutAccount: 0 }));
    api.setLearningAssignmentDue.mockReturnValue(throwError(() => conflict()) as never);
    const p = await mountAdmin(Assignments, api, ALL);
    await p.openRow();
    await p.click('as-due');
    await p.type('due-date', '');
    await p.click('as-save');
    expect(api.setLearningAssignmentDue).not.toHaveBeenCalled();
    await p.type('due-date', '20.02.2099');
    await p.click('as-save');
    expect(api.setLearningAssignmentDue).toHaveBeenCalledWith({ id: 'a1', body: { dueOn: '2099-02-20', version: 7 } }, expect.anything());
    expect(p.$('assignment-card')).toBeNull();
    expect(api.listLearningAssignments).toHaveBeenCalledTimes(2);
  });

  it('скасування питає підтвердження; у завершеного призначення дій немає', async () => {
    api.listLearningAssignments.mockReturnValue(page([assignment('a1', { hasAccount: false }), assignment('a2', { status: 'completed', displayStatus: 'completed' })], { withoutAccount: 1 }));
    const p = await mountAdmin(Assignments, api, ALL);
    expect(p.text('without-account')).toContain('1');
    await p.openRow(1);
    expect(p.$('as-cancel')).toBeNull();
    await p.openRow(0);
    expect(p.$('no-account')).not.toBeNull();
    await p.click('as-cancel');
    expect(api.cancelLearningAssignment).not.toHaveBeenCalled();
    await p.click('as-cancel-yes');
    expect(api.cancelLearningAssignment).toHaveBeenCalledWith({ id: 'a1', body: { note: null, version: 7 } }, expect.anything());
  });
});
