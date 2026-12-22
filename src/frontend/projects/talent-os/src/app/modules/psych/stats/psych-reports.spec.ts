import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { PsychologyService, ReportDto } from 'api';
import { Observable, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { PsychReports } from './psych-reports';

const report = (o: Partial<ReportDto> = {}): ReportDto => ({
  code: 'activity', title: 'Діяльність психологічного відділу', profile: 'service', period: 'month', from: '2026-12-01', to: '2026-12-31', minGroup: 5,
  generatedAt: '2026-12-22T08:00:00Z',
  sections: [
    { key: 'totals', title: 'Показники', rowTitle: 'Показник', note: null, columns: [{ key: 'value', title: 'Значення', kind: 'count' }],
      rows: [{ key: 'consultations', group: null, label: 'Консультації', cells: [{ value: 1234, suppressed: false }] }, { key: 'clients', group: null, label: 'Унікальні клієнти', cells: [{ value: null, suppressed: true }] }] },
    { key: 'topics', title: 'За темами', rowTitle: 'Тема', note: 'Сума часток буває більшою за 100 %.', columns: [{ key: 'share', title: 'Частка', kind: 'percent' }],
      rows: [{ key: 'a:t', group: 'Вигадане А', label: 'Тестова тема', cells: [{ value: 0.5, suppressed: false }] }] },
    { key: 'departments', title: 'За підрозділами', rowTitle: 'Підрозділ', note: null, columns: [], rows: [] },
  ], ...o,
});

describe('PsychReports', () => {
  async function setup(profile: 'hr' | 'service', perms: string[], result: unknown = of(report())) {
    const svc = { getPsychServiceReport: vi.fn(() => result), getPsychHrReport: vi.fn(() => result),
      exportPsychServiceReport: vi.fn((): Observable<unknown> => of(new Blob(['x']))), exportPsychHrReport: vi.fn(() => of(new Blob(['x']))) };
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: PsychologyService, useValue: svc }] });
    const fixture = TestBed.createComponent(PsychReports);
    fixture.componentRef.setInput('profile', profile);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const select = async (test: string, value: string) => {
      const s = el.querySelector(`[data-test="${test}"]`) as HTMLSelectElement;
      s.value = value; s.dispatchEvent(new Event('change')); await fixture.whenStable();
    };
    const periods = () => [...el.querySelectorAll('[data-test="report-period"] option')].map((o) => (o as HTMLOptionElement).value);
    return { svc, el, select, periods };
  }

  it('таблиці сервера: числа, частки, підприємство окремою колонкою, прихована клітинка — «< 5»', async () => {
    const { el } = await setup('service', ['psych.workspace', 'psych.staff.manage']);
    expect(el.querySelector('[data-row="consultations"] td')?.textContent?.replace(/\s/g, '')).toBe('1234');
    expect(el.querySelector('[data-row="clients"] td')?.textContent).toBe('< 5');
    expect([...el.querySelectorAll('[data-row="a:t"] > *')].map((x) => x.textContent)).toEqual(['Вигадане А', 'Тестова тема', '50%']);
    expect(el.querySelector('[data-test="section-departments"] table')).toBeNull();
    expect(el.querySelector('[data-test="report-note"]')).not.toBeNull();
  });

  it('HR: власний ендпоінт, лише календарні періоди, без вибору «чий звіт»', async () => {
    const { el, svc, periods, select } = await setup('hr', ['psych.stats.read', 'psych.staff.manage'], of(report({ profile: 'hr' })));
    expect(svc.getPsychServiceReport).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="report-whose"]')).toBeNull();
    expect(periods()).toEqual(['month', 'quarter', 'year']);
    await select('report-code', 'consultations');
    expect(svc.getPsychHrReport).toHaveBeenLastCalledWith(expect.objectContaining({ code: 'consultations', period: 'month' }), expect.anything());
  });

  it('психолог: тиждень і довільний період з датою «до»', async () => {
    const { el, svc, periods, select } = await setup('service', ['psych.workspace'], of(report({ profile: 'own' })));
    expect(periods()).toEqual(['week', 'month', 'quarter', 'year', 'custom']);
    expect(el.querySelector('[data-test="report-note"]')).toBeNull();
    await select('report-period', 'custom');
    expect(el.querySelector('[data-test="report-to"]')).not.toBeNull();
    expect(svc.getPsychServiceReport).toHaveBeenLastCalledWith(expect.objectContaining({ period: 'custom', to: expect.any(String) }), expect.anything());
  });

  it('головний: з власного тижня назад до служби — період стає місяцем', async () => {
    const { svc, select } = await setup('service', ['psych.workspace', 'psych.staff.manage']);
    await select('report-whose', 'own');
    await select('report-period', 'week');
    await select('report-whose', 'service');
    expect(svc.getPsychServiceReport).toHaveBeenLastCalledWith(expect.objectContaining({ period: 'month', mine: false }), expect.anything());
  });

  it('експорт: фільтри показаного звіту, ім\'я файлу; відмова за лімітом — текст сервера', async () => {
    const { el, svc, select } = await setup('service', ['psych.workspace', 'psych.staff.manage']);
    const save = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    URL.createObjectURL = vi.fn(() => 'blob:x'); URL.revokeObjectURL = vi.fn();
    await select('report-code', 'consultations');
    (el.querySelector('[data-test="export-xlsx"]') as HTMLButtonElement).click();
    expect(svc.exportPsychServiceReport).toHaveBeenLastCalledWith(
      { code: 'consultations', body: { format: 'xlsx', filters: { period: 'month', from: expect.any(String), to: null, mine: false } } }, expect.anything());
    expect(save).toHaveBeenCalledTimes(1);

    svc.exportPsychServiceReport.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429, error: new Blob([JSON.stringify({ title: 'Забагато' })]) })));
    (el.querySelector('[data-test="export-pdf"]') as HTMLButtonElement).click();
    await vi.waitFor(() => expect(el.querySelector('[data-test="export-error"]')?.textContent).toBe('Забагато'));
    save.mockRestore();
  });

  it('вимкнений тогл — повідомлення; збій журналу — без даних', async () => {
    const off = await setup('service', ['psych.workspace'], throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(off.el.querySelector('[data-test="report-off"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const failed = await setup('service', ['psych.workspace'], throwError(() => new HttpErrorResponse({ status: 503 })));
    expect(failed.el.querySelector('app-psych-unavailable')).not.toBeNull();
    expect(failed.el.querySelector('table')).toBeNull();
  });
});
