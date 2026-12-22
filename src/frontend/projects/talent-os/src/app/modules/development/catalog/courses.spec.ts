import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { PERM, conflict, course, mountAdmin, page, switchedOff } from '../../../../testing/dev-admin';
import { Courses } from './courses';

describe('Керування навчанням: каталог курсів', () => {
  const api = { listLearningCourses: vi.fn(), createLearningCourse: vi.fn(), updateLearningCourse: vi.fn(), archiveLearningCourse: vi.fn(), restoreLearningCourse: vi.fn() };
  beforeEach(() => { for (const f of Object.values(api)) f.mockReset().mockReturnValue(of({})); api.listLearningCourses.mockReturnValue(page([course('c1')])); });

  it('без права ведення каталогу немає жодної дії зі зміною', async () => {
    const p = await mountAdmin(Courses, api, [PERM.read]);
    expect(p.$('course-create')).toBeNull();
    await p.openRow();
    expect(p.$('course-card')).not.toBeNull();
    for (const k of ['course-edit', 'course-archive', 'courses-types']) expect(p.$(k)).toBeNull();
  });

  it('порожній каталог, вимкнена функція і збій мають різні пояснення; повтор перечитує', async () => {
    api.listLearningCourses.mockReturnValue(throwError(() => switchedOff()));
    let p = await mountAdmin(Courses, api, [PERM.read]);
    expect(p.$('problem-off')).not.toBeNull();
    expect(p.$('retry')).toBeNull();
    TestBed.resetTestingModule();
    api.listLearningCourses.mockReturnValueOnce(throwError(() => new Error('мережа'))).mockReturnValue(page([]));
    p = await mountAdmin(Courses, api, [PERM.read]);
    await p.click('retry');
    expect(p.text('courses-empty')).toContain('Курсів ще немає');
  });

  it('фільтри йдуть в адресу і в запит', async () => {
    const p = await mountAdmin(Courses, api, [PERM.read], '?source=lms');
    expect(api.listLearningCourses).toHaveBeenLastCalledWith(expect.objectContaining({ source: 'lms' }), expect.anything());
    await p.change('courses-direction', 'safety');
    expect(api.listLearningCourses).toHaveBeenLastCalledWith(expect.objectContaining({ source: 'lms', direction: 'safety' }), expect.anything());
    expect(p.url()).toContain('direction=safety');
  });

  it('створення: без назви чи з http-посиланням не надсилає, далі тіло без зайвих пробілів', async () => {
    const p = await mountAdmin(Courses, api, [PERM.read, PERM.manage]);
    await p.click('course-create');
    await p.type('course-url', 'http://example.com');
    await p.submit('course-form');
    expect(api.createLearningCourse).not.toHaveBeenCalled();
    await p.type('course-title', '  Новий курс ');
    await p.type('course-url', 'https://example.com');
    await p.type('course-due', '30');
    await p.submit('course-form');
    expect(api.createLearningCourse.mock.calls[0][0].body).toEqual({
      title: 'Новий курс', provider: null, direction: 'other', format: 'online', hours: null, defaultDueDays: 30, url: 'https://example.com', description: null, version: null });
  });

  it('курс із LMS: надсилає лише напрям і строк, архіву немає', async () => {
    api.listLearningCourses.mockReturnValue(page([course('c2', { fromLms: true, source: 'moodle' })]));
    const p = await mountAdmin(Courses, api, [PERM.read, PERM.manage]);
    await p.openRow();
    expect(p.$('course-archive')).toBeNull();
    await p.click('course-edit');
    expect((p.$('course-title') as HTMLInputElement).disabled).toBe(true);
    await p.change('course-direction', 'quality');
    await p.submit('course-form');
    expect(api.updateLearningCourse.mock.calls[0][0]).toEqual({ id: 'c2', body: {
      direction: 'quality', defaultDueDays: null, version: 5, title: null, provider: null, format: null, hours: null, url: null, description: null } });
  });

  it('конфлікт версій закриває форму й перечитує список', async () => {
    api.updateLearningCourse.mockReturnValue(throwError(() => conflict()));
    const p = await mountAdmin(Courses, api, [PERM.read, PERM.manage]);
    await p.openRow();
    await p.click('course-edit');
    await p.submit('course-form');
    expect(p.$('course-form')).toBeNull();
    expect(api.listLearningCourses).toHaveBeenCalledTimes(2);
  });

  it('архів лише після підтвердження; з архіву курс відновлюють', async () => {
    const p = await mountAdmin(Courses, api, [PERM.read, PERM.manage]);
    await p.openRow();
    await p.click('course-archive');
    expect(api.archiveLearningCourse).not.toHaveBeenCalled();
    api.listLearningCourses.mockReturnValue(page([course('c1', { status: 'archived' })]));
    await p.click('course-archive-yes');
    expect(api.archiveLearningCourse).toHaveBeenCalledWith({ id: 'c1' });
    await p.openRow();
    await p.click('course-restore');
    expect(api.restoreLearningCourse).toHaveBeenCalledWith({ id: 'c1' });
  });
});
