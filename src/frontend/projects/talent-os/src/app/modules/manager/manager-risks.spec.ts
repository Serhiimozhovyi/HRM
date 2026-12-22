import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ManagerCabinetService, RiskSignalDto, RisksDto } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ManagerScope } from './manager-common';
import { ManagerRisks } from './manager-risks';

const sig = (code: string, state: string, over: Partial<RiskSignalDto> = {}): RiskSignalDto => ({ code, state, value: null, threshold: 20, count: null, of: null, ...over });
const fx = (over: Partial<RisksDto> = {}): RisksDto => ({
  asOf: '2026-12-10', metricsMonth: '2026-12-01', scopeConfigured: true, emptyStateMessage: null, oldVacancyDays: 60, departmentsTotal: 2, truncated: false,
  thresholds: { turnoverPercent: 25, turnoverRecentPercent: 10, turnoverRecentMonths: 3, turnoverMinExits: 3, understaffedMonths: 3, staffingMinPercent: 85, balanceDays: 28, balancePercent: 30, sickLeaves: 3, sickPercent: 20, vacantPercent: 20, burnoutMinSignals: 2, minGroup: 5, overtimeHours: 20, overtimePercent: 20 },
  notes: [{ code: 'overtime_missing', value: null }, { code: 'history_short', value: 4 }],
  departments: [
    { departmentId: 'd1', name: 'Елеватор', parentName: 'Кластер', plannedRate: 20, filledFte: 10, fillPercent: 50, openVacancies: 4, oldVacancies: 1, risks: [
      { kind: 'burnout', state: 'fired', signals: [sig('vacation_balance', 'fired', { value: 60, threshold: 30, count: 6, of: 10 }), sig('sick_leaves', 'hidden'), sig('overtime', 'no_data')] }] },
    { departmentId: 'd2', name: 'Склад', parentName: null, plannedRate: 3, filledFte: 3, fillPercent: 100, openVacancies: null, oldVacancies: null, risks: [
      { kind: 'turnover', state: 'hidden', signals: [sig('turnover_year', 'hidden')] }] },
  ], ...over,
});

async function mount(getManagerRisks: unknown) {
  TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['manager.cabinet.read']), { provide: ManagerCabinetService, useValue: { getManagerRisks } }] });
  TestBed.inject(ManagerScope).select('root-1');
  const fixture = TestBed.createComponent(ManagerRisks);
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement };
}
const text = (e: Element | null) => (e?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('ManagerRisks', () => {
  it('ризик пояснено словами й числами, мала група — «приховано», понаднормові — не враховано', async () => {
    const api = vi.fn(() => of(fx()));
    const { el } = await mount(api);
    expect(api).toHaveBeenCalledWith({ departmentId: 'root-1' }, expect.anything());
    const rows = el.querySelectorAll('[data-test="risk-row"]');
    expect(text(rows[0])).toContain('Невикористана відпустка від 28 днів: 6 з 10 працівників, це 60%');
    expect(text(rows[0])).toContain('Часті лікарняні: приховано, бо людей менше 5');
    expect(text(rows[0])).toContain('Відкритих вакансій: 4');
    expect((rows[0] as HTMLDetailsElement).open).toBe(true);
    expect((rows[1] as HTMLDetailsElement).open).toBe(false);
    expect(text(rows[1])).not.toContain('Відкритих вакансій');
    const notes = text(el.querySelector('[data-test="risk-notes"]'));
    expect(notes).toContain('Понаднормові години');
    expect(notes).toContain('лише за 4 міс.');
  });

  it('понаднормові з табеля — часткою людей і місяцем, без імен', async () => {
    const base = fx();
    const d = { ...base, notes: [{ code: 'overtime_month', value: 202611 }], departments: base.departments.map((x) => ({ ...x, risks: [{ kind: 'burnout', state: 'ok', signals: [sig('overtime', 'fired', { value: 50, threshold: 20, count: 5, of: 10 })] }] })) };
    const { el } = await mount(vi.fn(() => of(d)));
    expect(text(el.querySelector('[data-signal="overtime"]'))).toContain('Понад 20 год понаднормових на місяць: 5 з 10 працівників');
    expect(text(el.querySelector('[data-test="risk-notes"]'))).toContain('за 11.2026');
  });

  it('фільтр лишає тільки підрозділи з ризиком', async () => {
    const { el, fixture } = await mount(() => of(fx()));
    (el.querySelector('[data-test="risks-only"] button') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelectorAll('[data-test="risk-row"]').length).toBe(1);
    expect(text(el.querySelector('[data-test="risks-count"]'))).toBe('Підрозділів з ризиком: 1 з 2');
  });

  it('вимкнено й помилка — різні стани', async () => {
    const off = await mount(() => throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } })));
    expect(off.el.querySelector('[data-test="risks-off"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const failed = await mount(() => throwError(() => new HttpErrorResponse({ status: 500 })));
    expect(failed.el.querySelector('[data-test="risks-failed"]')).not.toBeNull();
  });
});
