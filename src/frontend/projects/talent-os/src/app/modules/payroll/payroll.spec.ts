import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoService } from '@jsverse/transloco';
import { CompensationService, PayrollControlDto, PayrollImportReportDto, PayrollReportDto, PayrollRowDto } from 'api';
import { Subject, firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AiAvailability } from '../../core/ai/ai-availability.service';
import { driverLines, signedUah, uah } from './payroll-common';
import { PayrollControl } from './payroll-control';
import { PayrollImport } from './payroll-import';

// Лише вигадані дані.
const row = (key: string, over: Partial<PayrollRowDto> = {}): PayrollRowDto => ({
  key, kind: 'department', id: key, label: key, hasChildren: false, suppressed: false, budget: 100000, fact: 123000, deviation: 23000, deviationPercent: 23, plannedRate: 10, factFte: 9,
  vacantRate: 1, people: 9, raises: 0, raisesAmount: 0, rateChanges: null, longAbsent: null,
  drivers: [{ code: 'headcount', amount: -10000, suppressed: false }, { code: 'bonus', amount: 33000, suppressed: false }, { code: 'sick', amount: null, suppressed: true }], ...over,
});
const hidden = (key: string) => row(key, { suppressed: true, budget: null, fact: null, deviation: null, deviationPercent: null, people: null, drivers: [{ code: 'bonus', amount: null, suppressed: true }] });
const control = (over: Partial<PayrollControlDto> = {}): PayrollControlDto => ({
  month: '2026-11', cut: 'structure', path: [{ kind: 'company', id: null, label: 'Уся компанія' }], total: row('company', { kind: 'company', id: null }), minGroup: 5, hasBudget: true,
  hasAccruals: true, hasStaffing: true, hasPrevious: true, testData: true,
  rows: [row('Поле', { hasChildren: true }), row('Ферма', { drivers: [{ code: 'bonus', amount: 5000, suppressed: false }] }), hidden('Лабораторія')], ...over,
});
const months = {
  wholeCompany: true, enterprises: [{ id: 'e1', name: 'Тестове підприємство', segment: null }],
  months: [{ month: '2026-12', hasBudget: true, hasAccruals: false, testData: true }, { month: '2026-11', hasBudget: true, hasAccruals: true, testData: true }],
};
const report = (over: Partial<PayrollReportDto> = {}): PayrollReportDto => ({
  id: 'r1', month: '2026-11', enterpriseId: 'e1', enterpriseName: 'Тестове підприємство', status: 'draft', builtAt: '2026-12-02T08:00:00Z', stale: false, analysisStatus: 'completed',
  analysis: { summary: 'Чернетка AI', findings: [{ ref: 'd01', driver: 'bonus', severity: 'high', explanation: 'Премії понад план', recommendation: null }], questions: ['Чи погоджено премію?'] },
  figures: { month: '2026-11', enterpriseName: 'Тестове підприємство', minGroup: 5, hasStaffing: true, hasPrevious: true, testData: true, hiddenDepartments: 0, hiddenPositions: 0,
    total: { ref: 't', row: row('Тестове підприємство') }, departments: [{ ref: 'd01', row: row('Поле') }], positions: [] },
  summary: 'Чернетка AI', summaryEdited: false, publishedAt: null, canEdit: true, version: 7, ...over,
});
const problem = (status: number, code: string, extra = {}) => throwError(() => new HttpErrorResponse({ status, error: { code, title: 'Заголовок', ...extra } }));

const api = {
  listPayrollMonths: vi.fn(), getPayrollControl: vi.fn(), listPayrollReports: vi.fn(), getPayrollReport: vi.fn(), buildPayrollReport: vi.fn(), analyzePayrollReport: vi.fn(),
  updatePayrollReportSummary: vi.fn(), publishPayrollReport: vi.fn(), importPayroll: vi.fn(), listPayrollImports: vi.fn(), getPayrollImportTemplate: vi.fn(),
};
const READ = 'comp.payroll.read', REVIEW = 'comp.payroll.review', IMPORT = 'comp.payroll.import';

async function mount(perms: string[], url = '/payroll', ai = true) {
  TestBed.configureTestingModule({ providers: [
    provideRouter([{ path: 'payroll', component: PayrollControl }, { path: 'payroll/import', component: PayrollImport }]), provideTestI18n(), provideFakeAuth(perms),
    { provide: CompensationService, useValue: api }, { provide: AiAvailability, useValue: { load: () => Promise.resolve(), isAvailable: () => ai } },
  ] });
  await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
  const harness = await RouterTestingHarness.create();
  await harness.navigateByUrl(url);
  const stable = async () => { await harness.fixture.whenStable(); await new Promise((r) => setTimeout(r)); await harness.fixture.whenStable(); };
  await stable();
  const el = harness.fixture.nativeElement as HTMLElement;
  const $ = (test: string) => el.querySelector<HTMLElement>(`[data-test="${test}"]`);
  return { el, $, stable, click: async (test: string) => { $(test)!.click(); await stable(); } };
}

beforeEach(() => {
  for (const f of Object.values(api)) f.mockReset();
  api.listPayrollMonths.mockReturnValue(of(months));
  api.getPayrollControl.mockReturnValue(of(control()));
  api.listPayrollReports.mockReturnValue(of({ items: [] }));
  api.listPayrollImports.mockReturnValue(of({ items: [], nextCursor: null }));
});

describe('чинники відхилення', () => {
  it('від найбільшого за модулем, без прихованих і нульових, з рядками того самого напряму', () => {
    const lines = driverLines(control().total, control().rows);
    expect(lines.map((l) => [l.code, l.width])).toEqual([['bonus', 100], ['headcount', 30]]);
    expect(lines[0].top.map((t) => t.label)).toEqual(['Поле', 'Ферма']);
    expect(driverLines(control().total, [row('Єдиний')])[0].top).toEqual([]);
    expect(driverLines(null, [])).toEqual([]);
  });

  it('знак видно без кольору, приховане — риска, а не нуль', () => {
    expect(signedUah(5)).toBe('+5 ₴');
    expect(signedUah(-5)).toBe('−5 ₴');
    expect(uah(null)).toBe('—');
    expect(uah(0)).toBe('0 ₴');
  });
});

describe('Контроль ФОП', () => {
  it('типовий місяць — останній з бюджетом і нарахуваннями; тестові дані позначено, малі групи без чисел', async () => {
    const { el, $ } = await mount([READ]);
    expect(api.getPayrollControl).toHaveBeenCalledTimes(1);
    expect(api.getPayrollControl.mock.calls[0][0]).toEqual({ month: '2026-11', cut: 'structure' });
    expect($('payroll-test-data')).not.toBeNull();
    expect($('payroll-deviation')!.textContent).toContain('+23');
    const rows = [...el.querySelectorAll('[data-test="payroll-row"]')].map((r) => r.textContent!);
    expect(rows[2]).toContain('Лабораторія');
    expect(rows[2]).toContain('приховано');
    expect(rows[2]).not.toMatch(/\d/);
    expect($('payroll-hidden-note')!.textContent).toContain('5');
    expect($('payroll-signals')!.textContent).toContain('—');
    expect($('payroll-import-link')).toBeNull();
    expect($('payroll-report')).toBeNull();
  });

  it('перехід у підрозділ — в адресі; розріз посад — лише для підприємства', async () => {
    const { el, $, stable, click } = await mount([READ, IMPORT], '/payroll?enterprise=e1');
    expect($('payroll-import-link')).not.toBeNull();
    await click('payroll-cut-position');
    expect(api.getPayrollControl.mock.lastCall![0]).toEqual({ month: '2026-11', cut: 'position', enterpriseId: 'e1' });
    el.querySelector<HTMLElement>('.link')!.click();
    await stable();
    expect(TestBed.inject(Router).url).toBe('/payroll?department=%D0%9F%D0%BE%D0%BB%D0%B5');
    expect(api.getPayrollControl.mock.lastCall![0]).toEqual({ month: '2026-11', cut: 'structure', departmentId: 'Поле' });
    expect($('payroll-cut-position')).toBeNull();
  });

  it('відмова прибирає числа попереднього вузла; запізніла відповідь не перемальовує екран', async () => {
    const { $, stable } = await mount([READ]);
    const slow = new Subject<PayrollControlDto>();
    api.getPayrollControl.mockReturnValueOnce(slow).mockReturnValue(problem(404, 'comp_payroll_node_not_found'));
    await TestBed.inject(Router).navigateByUrl('/payroll?enterprise=e1');
    await stable();
    await TestBed.inject(Router).navigateByUrl('/payroll?enterprise=e2');
    await stable();
    slow.next(control());
    await stable();
    expect($('payroll-not-found')).not.toBeNull();
    expect($('payroll-tiles')).toBeNull();
  });

  it('вимкнено, немає області, немає даних, збій — різні стани', async () => {
    api.listPayrollMonths.mockReturnValue(problem(404, ''));
    expect((await mount([READ])).$('payroll-off')).not.toBeNull();
    TestBed.resetTestingModule();
    api.listPayrollMonths.mockReturnValue(problem(403, ''));
    expect((await mount([READ])).$('payroll-forbidden')).not.toBeNull();
    TestBed.resetTestingModule();
    api.listPayrollMonths.mockReturnValue(of({ ...months, months: [] }));
    expect((await mount([READ])).$('payroll-empty')).not.toBeNull();
    TestBed.resetTestingModule();
    api.listPayrollMonths.mockReturnValue(of(months));
    api.getPayrollControl.mockReturnValueOnce(problem(503, 'access_log_unavailable'));
    const page = await mount([READ]);
    expect(page.$('payroll-error')).not.toBeNull();
    await page.click('payroll-retry');
    expect(page.$('payroll-tiles')).not.toBeNull();
  });
});

describe('Звіт ФОП', () => {
  const listed = (status = 'draft') => of({ items: [{ id: 'r1', month: '2026-11', enterpriseId: 'e1', enterpriseName: 'Т', status, builtAt: '2026-12-02T08:00:00Z', stale: false, analysisStatus: 'completed', publishedAt: null }] });
  const URL = '/payroll?enterprise=e1';

  it('C&B: знахідка AI — з назвою й сумою рядка; публікація лише збереженого висновку й після підтвердження', async () => {
    api.listPayrollReports.mockReturnValue(listed());
    api.getPayrollReport.mockReturnValue(of(report()));
    api.updatePayrollReportSummary.mockReturnValue(of(report({ summary: 'Мій висновок', version: 8 })));
    api.publishPayrollReport.mockReturnValue(of(report({ status: 'published', canEdit: false, summary: 'Мій висновок' })));
    const { $, stable, click } = await mount([READ, REVIEW], URL);
    expect($('report-finding')!.textContent).toMatch(/Поле.*Премії.*\+33/s);
    const text = $('report-summary') as HTMLTextAreaElement;
    text.value = 'Мій висновок';
    text.dispatchEvent(new Event('input'));
    await stable();
    expect(($('report-publish') as HTMLButtonElement).disabled).toBe(true);
    await click('report-save');
    expect(api.updatePayrollReportSummary.mock.lastCall![0]).toEqual({ id: 'r1', body: { summary: 'Мій висновок', version: 7 } });
    await click('report-publish');
    expect(api.publishPayrollReport).not.toHaveBeenCalled();
    await click('report-publish-confirm');
    expect(api.publishPayrollReport.mock.lastCall![0]).toEqual({ id: 'r1', body: { version: 8 } });
  });

  it('конфлікт версії: набраний текст лишається, версія оновлюється', async () => {
    api.listPayrollReports.mockReturnValue(listed());
    api.getPayrollReport.mockReturnValueOnce(of(report())).mockReturnValue(of(report({ version: 9, summary: 'Чужий' })));
    api.updatePayrollReportSummary.mockReturnValue(problem(409, 'comp_payroll_report_conflict'));
    const { $, stable, click } = await mount([READ, REVIEW], URL);
    const text = $('report-summary') as HTMLTextAreaElement;
    text.value = 'Мій текст';
    text.dispatchEvent(new Event('input'));
    await stable();
    await click('report-save');
    expect($('report-error')!.textContent).toContain('Ваш текст лишився');
    expect(($('report-summary') as HTMLTextAreaElement).value).toBe('Мій текст');
    await click('report-save');
    expect(api.updatePayrollReportSummary.mock.lastCall![0].body.version).toBe(9);
  });

  it('фінанси бачать опублікований висновок без дій; AI вимкнено — кнопки аналізу немає', async () => {
    api.listPayrollReports.mockReturnValue(listed('published'));
    api.getPayrollReport.mockReturnValue(of(report({ status: 'published', canEdit: false, analysis: null, analysisStatus: 'none' })));
    const finance = await mount([READ], URL);
    expect(finance.$('report-text')!.textContent).toContain('Чернетка AI');
    for (const x of ['report-build', 'report-summary', 'report-publish', 'report-analyze', 'report-analysis']) expect(finance.$(x)).toBeNull();
    TestBed.resetTestingModule();
    api.listPayrollReports.mockReturnValue(listed());
    api.getPayrollReport.mockReturnValue(of(report({ analysis: null, analysisStatus: 'none' })));
    const cnb = await mount([READ, REVIEW], URL, false);
    expect(cnb.$('report-ai-off')).not.toBeNull();
    expect(cnb.$('report-analyze')).toBeNull();
  });
});

describe('Завантаження ФОП', () => {
  const result = (over: Partial<PayrollImportReportDto> = {}): PayrollImportReportDto => ({
    importId: 'i1', source: 'file:org', adapter: 'file', dryRun: true, applied: false, months: ['2026-11'], budgetRows: 3, accrualRows: 4, existing: 10, lost: 5, rejected: 0, errors: [], ...over,
  });
  async function open() {
    const page = await mount([READ, IMPORT], '/payroll/import');
    const input = page.$('payroll-file') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: { item: () => new File(['x'], 'fop.xlsx') }, configurable: true });
    input.dispatchEvent(new Event('change'));
    await page.stable();
    return page;
  }

  it('файл з помилками не застосувати; помилка — текстом', async () => {
    api.importPayroll.mockReturnValue(of(result({ rejected: 1, errors: [{ sheet: 'accruals', row: 4, extRef: 'D1', code: 'bad_people' }] })));
    const { $, click } = await open();
    expect(($('payroll-apply') as HTMLButtonElement).disabled).toBe(true);
    await click('payroll-check');
    expect(api.importPayroll.mock.lastCall![0].dryRun).toBe(true);
    expect($('payroll-import-row-error')!.textContent).toContain('кількість отримувачів');
    expect(($('payroll-apply') as HTMLButtonElement).disabled).toBe(true);
  });

  it('масове зникнення рядків: 409 → підтвердження → confirmDeletes', async () => {
    api.importPayroll.mockReturnValueOnce(of(result())).mockReturnValueOnce(problem(409, 'confirmation_required', { lost: 5, existing: 10, maxPercent: 20 }))
      .mockReturnValueOnce(of(result({ dryRun: false, applied: true })));
    const { $, stable, click } = await open();
    await click('payroll-check');
    await click('payroll-apply');
    expect($('payroll-confirm')!.textContent).toContain('5 з 10');
    expect(($('payroll-apply') as HTMLButtonElement).disabled).toBe(true);
    const box = $('payroll-confirm-check') as HTMLInputElement;
    box.checked = true;
    box.dispatchEvent(new Event('change'));
    await stable();
    await click('payroll-apply');
    expect(api.importPayroll.mock.lastCall![0].confirmDeletes).toBe(true);
    expect($('payroll-import-report')!.textContent).toContain('Застосовано');
  });
});
