import { HttpErrorResponse, HttpHeaders, HttpResponse } from '@angular/common/http';
import { LearningExchangeDto, LearningImportReportDto, LearningLmsStatusDto } from 'api';
import { NEVER, of, throwError } from 'rxjs';
import { PERM, mountAdmin, page, switchedOff } from '../../../../testing/dev-admin';
import { Lms } from './lms';

const status = (over: Partial<LearningLmsStatusDto> = {}): LearningLmsStatusDto => ({
  adapter: 'manual', enrol: false, failed: 0, noLearner: 0, pending: 1, unenrolPending: 0, pullCourses: false, pullCompletions: false, syncOn: false, recent: [], ...over });
const report = (over: Partial<LearningImportReportDto> = {}): LearningImportReportDto => ({
  adapter: 'manual', source: 'moodle', dryRun: true, confirmationRequired: false, created: 3, updated: 0, unchanged: 1, archived: 0, restored: 0, rejected: 1, exchangeId: 'x1',
  errors: [{ sheet: 'courses', row: 4, code: 'bad_url' }] as never, ...over });
const exchange = (id: string, over: Partial<LearningExchangeDto> = {}): LearningExchangeDto => ({
  id, adapter: 'manual', source: 'moodle', kind: 'import', status: 'done', dryRun: false, startedAt: '2026-12-10T08:00:00Z', finishedAt: null, created: 2, updated: 0, archived: 0, restored: 0, rejected: 0, ...over });
const refused = () => new HttpErrorResponse({ status: 409, error: report({ confirmationRequired: true, archived: 12, errors: [{ sheet: 'courses', row: 0, code: 'confirmation_required' }] as never }) });

describe('Керування навчанням: обмін з LMS', () => {
  const make = () => ({
    getLmsStatus: vi.fn(() => of(status())), listLmsExchanges: vi.fn(() => page([exchange('x1')])), importLms: vi.fn(() => of(report()) as never), pullLms: vi.fn(() => of(report({ dryRun: false })) as never),
    listLmsPendingEnrolments: vi.fn(() => page([{ assignmentId: 'a1', courseId: 'c1', courseTitle: 'Курс', courseExtRef: 'C-1', departmentName: null, dueOn: null, personId: 'p1', personName: 'Тест Працівник' }], { total: 1 })),
    exportLmsPendingEnrolments$Response: vi.fn(() => of(new HttpResponse({ body: new Blob(['x']), headers: new HttpHeaders({ 'X-Lms-Exchange-Id': 'x7' }) }))), markLmsEnrolmentsDone: vi.fn(() => of({ marked: 1 })),
  });
  let api: ReturnType<typeof make>;
  beforeEach(() => {
    api = make();
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  });
  afterEach(() => vi.restoreAllMocks());

  const file = async (p: Awaited<ReturnType<typeof mountAdmin>>, name: string) => {
    const input = p.$('lms-file') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [new File(['x'], name)], configurable: true });
    input.dispatchEvent(new Event('change'));
    await p.stable();
  };

  it('доступ лише для всієї компанії й вимкнена функція: одне пояснення замість порожніх таблиць', async () => {
    api.listLmsExchanges.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    api.getLmsStatus.mockReturnValue(throwError(() => switchedOff()));
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    expect(p.$('problem-forbidden')).not.toBeNull();
    expect(p.$('lms-status')).toBeNull();
  });

  it('обмін файлами: кнопки оновлення з LMS немає; збої запису видно', async () => {
    api.getLmsStatus.mockReturnValue(of(status({ failed: 4 })));
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    expect(p.$('lms-pull')).toBeNull();
    expect(p.text('lms-failed')).toContain('4');
    expect(p.$('lms-noLearner')).toBeNull();
  });

  it('файл: спершу перевірка без змін, помилки рядків словами, потім застосування', async () => {
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    await p.click('lms-open-import');
    await file(p, 'дані.pdf');
    expect((p.$('lms-check') as HTMLButtonElement).disabled).toBe(true);
    await file(p, 'courses.csv');
    await p.change('lms-dataset', 'completions');
    await p.submit('lms-form');
    expect((api.importLms.mock.calls as unknown[][])[0][0]).toMatchObject({ dataset: 'completions', dryRun: true, confirmArchive: false });
    expect(p.text('lms-errors')).toContain('Курси, рядок 4: посилання має починатися з https://');
    await p.click('lms-apply');
    expect((api.importLms.mock.calls as unknown[][])[1][0]).toMatchObject({ dryRun: false, confirmArchive: false });
    expect(p.$('lms-form')).toBeNull();
  });

  it('файл архівує багато курсів: без окремої згоди застосувати не можна', async () => {
    api.importLms.mockReturnValueOnce(throwError(() => refused()) as never);
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    await p.click('lms-open-import');
    await file(p, 'courses.xlsx');
    expect(p.$('lms-dataset')).toBeNull();
    await p.submit('lms-form');
    expect((p.$('lms-apply') as HTMLButtonElement).disabled).toBe(true);
    await p.click('lms-confirm');
    await p.click('lms-apply');
    expect((api.importLms.mock.calls as unknown[][])[1][0]).toMatchObject({ dataset: undefined, dryRun: false, confirmArchive: true });
  });

  it('оновлення з LMS: подвійний клік не дублює; відмова просить згоду й повторює з нею', async () => {
    api.getLmsStatus.mockReturnValue(of(status({ adapter: 'moodle', pullCourses: true, enrol: true })));
    api.pullLms.mockReturnValueOnce(throwError(() => refused()) as never).mockReturnValue(NEVER as never);
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    await p.click('lms-pull');
    expect(p.text('pull-confirm')).toContain('12');
    await p.click('pull-confirm-yes');
    p.$('pull-confirm-yes')?.click();
    expect(api.pullLms).toHaveBeenCalledTimes(2);
    expect(api.pullLms).toHaveBeenLastCalledWith({ confirmArchive: true }, expect.anything());
  });

  it('вивантаження: «Внесено в LMS» позначає рівно рядки файла', async () => {
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    await p.click('pending-export');
    await p.click('pending-mark-file');
    expect(api.markLmsEnrolmentsDone).not.toHaveBeenCalled();
    await p.click('pending-mark-yes');
    expect(api.markLmsEnrolmentsDone).toHaveBeenCalledWith({ body: { exchangeId: 'x7', ids: null, kind: 'enrol' } }, expect.anything());
    expect(p.$('pending-exported')).toBeNull();
  });

  it('позначити вибраних: лише їхні призначення, у режимі «зняти з курсу» з відповідним видом', async () => {
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    await p.click('pending-unenrol');
    expect(api.listLmsPendingEnrolments).toHaveBeenLastCalledWith({ kind: 'unenrol', cursor: undefined }, expect.anything());
    expect((p.$('pending-mark') as HTMLButtonElement).disabled).toBe(true);
    await p.click('pending-pick');
    await p.click('pending-mark');
    await p.click('pending-mark-yes');
    expect(api.markLmsEnrolmentsDone).toHaveBeenCalledWith({ body: { exchangeId: null, ids: ['a1'], kind: 'unenrol' } }, expect.anything());
  });

  it('журнал: вивантаження можна позначити внесеним і пізніше', async () => {
    api.listLmsExchanges.mockReturnValue(page([exchange('x5', { kind: 'export_pending', created: 8 }), exchange('x6', { status: 'dry_run' })]));
    const p = await mountAdmin(Lms, api, [PERM.lms]);
    expect(p.el.textContent).toContain('записів: 8');
    expect(p.el.textContent).toContain('Лише перевірка');
    await p.click('journal-mark');
    await p.click('journal-mark-yes');
    expect(api.markLmsEnrolmentsDone).toHaveBeenCalledWith({ body: { exchangeId: 'x5', ids: null, kind: null } }, expect.anything());
  });
});
