import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { CompensationService, HrMetricAlertDto, ReportsService } from 'api';
import { Subject, firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { HomeQueue, HomeQueueConfig } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { HR_ALERTS_ROUTES } from './hr-alerts.routes';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'reports/hr-metrics/alerts', children: HR_ALERTS_ROUTES },
] }];

// Лише вигадані дані.
const alert = (id: string, over: Partial<HrMetricAlertDto> = {}): HrMetricAlertDto => ({
  id, code: 'turnover-above-avg', title: 'Плинність підрозділу вища за середню підприємства', month: '2026-12-01', firstSeenOn: '2026-12-02', lastSeenOn: '2026-12-11',
  threshold: 12.5, value: 18.2, function: null, status: 'open', canAcknowledge: true, acknowledgedAt: null, closedAt: null, closedReason: null,
  link: `/reports/hr-metrics/alerts/${id}`, version: 41,
  subject: { id: 'd1', kind: 'department', label: 'Тестовий підрозділ', enterpriseId: 'e1', enterpriseLabel: 'Тестове підприємство' }, ...over,
});
const row = (n: number) => ({ departmentId: 'd1', departmentName: 'Тестовий підрозділ', difference: 1200, employmentId: `m${n}`, fullName: `Тест Працівник ${n}`,
  personId: `p${n}`, positionId: 'x', positionName: 'Тестова посада', rangeMin: 20000, salary: 18800 });

describe('F-110 / F-303 / F-304: алерти HR-метрик і оклади', () => {
  const api = { listHrMetricAlerts: vi.fn(), getHrMetricAlert: vi.fn(), acknowledgeHrMetricAlert: vi.fn() };
  const comp = { listBelowSalaryRange: vi.fn() };
  const inbox = { refresh: vi.fn(() => Promise.resolve()), total: signal<number | null>(3) };
  beforeEach(() => { for (const f of [...Object.values(api), ...Object.values(comp)]) f.mockReset(); inbox.refresh.mockClear(); });

  async function mount(perms: string[], url = '/', cfg = true) {
    TestBed.configureTestingModule({ providers: [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(perms),
      { provide: ReportsService, useValue: api },
      { provide: CompensationService, useValue: comp },
      { provide: ManagerInbox, useValue: inbox },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: OffboardingFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    if (cfg) current = TestBed.inject(HomeSources).cnbAlerts();
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    return { el, stable: () => harness.fixture.whenStable() };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);
  const rows = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')].map((r) => r.dataset['key']);
  async function click(el: HTMLElement, sel: string, stable: () => Promise<unknown>) { $(el, sel)!.click(); await stable(); }
  const tick = () => new Promise((r) => setTimeout(r));

  it('F-110/1: панель показує показник, період, поріг, значення з getHrMetricAlert; без основи — «Основа розрахунку недоступна»', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1'), alert('a2', { function: 'Агрономи' })], nextCursor: null }));
    api.getHrMetricAlert.mockImplementation(({ id }: { id: string }) => of(alert(id, id === 'a2' ? { function: 'Агрономи' } : {})));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    expect(api.listHrMetricAlerts).toHaveBeenCalledWith({ status: 'open', limit: 20 }, expect.anything());
    await click(el, '[data-test="hq-row"][data-key="a1"]', stable);
    expect(api.getHrMetricAlert).toHaveBeenCalledWith({ id: 'a1' }, expect.anything());
    expect($(el, '[data-test="alert-metric"]')!.textContent).toContain('Плинність підрозділу');
    expect($(el, '[data-test="alert-period"]')!.textContent).toContain('12.2026');
    expect($(el, '[data-test="alert-threshold"]')!.textContent).toContain('12,5');
    expect($(el, '[data-test="alert-value"]')!.textContent).toContain('18,2');
    expect($(el, '[data-test="alert-basis-none"]')!.textContent).toContain('Основа розрахунку недоступна');
    await click(el, '[data-test="hq-row"][data-key="a2"]', stable);
    expect($(el, '[data-test="alert-basis"]')!.textContent).toContain('Агрономи');
  });

  it('S1: сторінка алертів не посилається сама на себе', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: null }));
    const { el } = await mount(['reports.alert.read'], '/reports/hr-metrics/alerts', false);
    expect(rows(el)).toEqual(['a1']);
    expect($(el, '[data-test="hq-all"]')).toBeNull();
    expect($(el, '[data-test="hq-all-closed"]')).toBeNull();
  });

  it('алерт ФОП: відсоток понад бюджет і посилання на підрозділ у контролі ФОП', async () => {
    const over = alert('a1', { code: 'payroll-over-budget', month: '2026-11', threshold: 0, value: 6.7 });
    api.listHrMetricAlerts.mockReturnValue(of({ items: [over], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(of(over));
    const { el, stable } = await mount(['reports.alert.pay']);
    await click(el, '[data-test="hq-row"]', stable);
    expect($(el, '[data-test="alert-value"]')!.textContent).toContain('понад бюджет');
    expect($(el, '[data-test="alert-payroll"]')!.getAttribute('href')).toBe('/payroll?month=2026-11&department=d1');
  });

  it('F-110/2: дозволений до читання алерт без права обробки — лише перегляд', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1', { canAcknowledge: false })], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(of(alert('a1', { canAcknowledge: false })));
    const { el, stable } = await mount(['reports.alert.read']);
    await click(el, '[data-test="hq-row"]', stable);
    expect($(el, '[data-test="alert-facts"]')).not.toBeNull();
    expect($(el, '[data-test="alert-ack"]')).toBeNull();
    expect($(el, '[data-test="alert-read-only"]')).not.toBeNull();
  });

  it('F-110/2: ID поза областю з прямої адреси — даних немає (картка 404 → «недоступний», без фактів)', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a9')], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await mount(['reports.alert.read'], '/reports/hr-metrics/alerts/a9');
    expect(decodeURIComponent(TestBed.inject(Router).url)).toBe('/reports/hr-metrics/alerts?peek=cnb:a9');
    expect($(el, '[data-test="alert-forbidden"]')).not.toBeNull();
    expect($(el, '[data-test="alert-facts"]')).toBeNull();
  });

  it('F-110/2: помилка збереження не переводить алерт в «Узято до відома»', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(of(alert('a1')));
    api.acknowledgeHrMetricAlert.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    expect($(el, '[data-test="alert-ack-error"]')).not.toBeNull();
    expect($(el, '[data-test="alert-status"]')!.textContent).toContain('Новий');
    expect(rows(el)).toEqual(['a1']);
    expect(inbox.refresh).not.toHaveBeenCalled();
  });

  it('F-304/1: «Узяти до відома» з версією → черга, «Вхідні» й лічильник меню оновлюються, фокус на наступному рядку', async () => {
    api.listHrMetricAlerts.mockReturnValueOnce(of({ items: [alert('a1'), alert('a2')], nextCursor: null }))
      .mockReturnValueOnce(of({ items: [alert('a2')], nextCursor: null }))
      .mockReturnValue(of({ items: [alert('a1', { status: 'acknowledged', acknowledgedAt: '2026-12-12T08:00:00Z' })], nextCursor: null }));
    api.getHrMetricAlert.mockImplementation(({ id }: { id: string }) => of(alert(id)));
    api.acknowledgeHrMetricAlert.mockReturnValue(of(alert('a1', { status: 'acknowledged' })));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"][data-key="a1"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    expect(api.acknowledgeHrMetricAlert).toHaveBeenCalledWith({ id: 'a1', body: { version: 41 } }, expect.anything());
    expect(inbox.refresh).toHaveBeenCalled();
    expect(rows(el)).toEqual(['a2']);
    await tick();
    expect(document.activeElement?.getAttribute('data-key')).toBe('a2');
    // Під фільтром «Узяті до відома» — чинний стан.
    await click(el, '[data-test="hq-tile-acknowledged"]', stable);
    expect(api.listHrMetricAlerts).toHaveBeenLastCalledWith({ status: 'acknowledged', limit: 20 }, expect.anything());
    expect(rows(el)).toEqual(['a1']);
  });

  it('F-304/1: останній алерт оброблено — фокус на заголовку порожньої черги', async () => {
    api.listHrMetricAlerts.mockReturnValueOnce(of({ items: [alert('a1')], nextCursor: null })).mockReturnValue(of({ items: [], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(of(alert('a1')));
    api.acknowledgeHrMetricAlert.mockReturnValue(of(alert('a1', { status: 'acknowledged' })));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    await tick();
    expect(document.activeElement?.getAttribute('data-test')).toBe('hq-title');
  });

  it('F-304/2: конфлікт — без локального успіху, повторне читання й серверний стан', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValueOnce(of(alert('a1'))).mockReturnValue(of(alert('a1', { status: 'acknowledged', version: 42 })));
    api.acknowledgeHrMetricAlert.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    expect(api.getHrMetricAlert).toHaveBeenCalledTimes(2);
    expect($(el, '[data-test="alert-status"]')!.textContent).toContain('Узято до відома');
    expect($(el, '[data-test="alert-ack-error"]')!.textContent).toContain('уже змінився');
    // Серверний стан змінився — черга й «Вхідні» теж перечитуються, панель лишається на результаті.
    expect(inbox.refresh).toHaveBeenCalled();
    expect(api.listHrMetricAlerts).toHaveBeenCalledTimes(2);
    expect($(el, '[data-test="alert-facts"]')).not.toBeNull();
  });

  it('F-304/2: перечитування після конфлікту — 404: старих фактів немає, «Алерт недоступний»', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValueOnce(of(alert('a1'))).mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    api.acknowledgeHrMetricAlert.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    expect($(el, '[data-test="alert-facts"]')).toBeNull();
    expect($(el, '[data-test="alert-forbidden"]')).not.toBeNull();
  });

  it('F-304/1: перехід на інший алерт під час збереження — кнопка нового не блокується, черга оновлюється', async () => {
    const pending = new Subject<HrMetricAlertDto>();
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1'), alert('a2')], nextCursor: null }));
    api.getHrMetricAlert.mockImplementation(({ id }: { id: string }) => of(alert(id)));
    api.acknowledgeHrMetricAlert.mockReturnValue(pending);
    const { el, stable } = await mount(['reports.alert.read', 'reports.alert.handle']);
    await click(el, '[data-test="hq-row"][data-key="a1"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    await click(el, '[data-test="alert-ack-confirm"]', stable);
    await click(el, '[data-test="hq-row"][data-key="a2"]', stable);
    await click(el, '[data-test="alert-ack"]', stable);
    expect(($(el, '[data-test="alert-ack-confirm"]') as HTMLButtonElement).disabled).toBe(false);
    pending.next(alert('a1', { status: 'acknowledged' })); pending.complete();
    await stable();
    expect(inbox.refresh).toHaveBeenCalled();
    expect(api.listHrMetricAlerts).toHaveBeenCalledTimes(2);
  });

  it('F-110/2: пряма адреса алерту поза показаною плиткою — панель відкривається й читає алерт', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: 'c' }));
    api.getHrMetricAlert.mockReturnValue(of(alert('a77', { status: 'acknowledged' })));
    const { el } = await mount(['reports.alert.read'], '/reports/hr-metrics/alerts/a77');
    expect(api.getHrMetricAlert).toHaveBeenCalledWith({ id: 'a77' }, expect.anything());
    expect($(el, '[data-test="alert-status"]')!.textContent).toContain('Узято до відома');
  });

  it('F-303/1: алерт окладів — агрегат за своїм періодом без переходу до реєстру; реєстр підписує місяць з відповіді', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('pay1', { code: 'below-salary-range', title: 'Оклади нижче мінімуму діапазону', value: 3, threshold: 0, month: '2026-10-01' })], nextCursor: null }));
    api.getHrMetricAlert.mockReturnValue(of(alert('pay1', { code: 'below-salary-range', title: 'Оклади нижче мінімуму діапазону', value: 3, threshold: 0, month: '2026-10-01' })));
    comp.listBelowSalaryRange.mockReturnValue(of({ items: [row(1), row(2)], month: '2026-11-01', nextCursor: null }));
    const { el, stable } = await mount(['reports.alert.pay', 'comp.salary.read'], '/reports/hr-metrics/alerts', false);
    expect($(el, '[data-test="below-month"]')!.textContent).toContain('11.2026');
    expect(el.querySelectorAll('[data-test="below-table"] tbody tr').length).toBe(2);
    await click(el, '[data-test="hq-row"]', stable);
    expect($(el, '[data-test="alert-period"]')!.textContent).toContain('10.2026');
    expect($(el, '[data-test="alert-value"]')!.textContent).toContain('без сум');
    expect($(el, '[data-test="alert-panel"] a')).toBeNull();
  });

  it('F-303/1: нуль рядків і відсутній знімок — різні стани', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [], nextCursor: null }));
    comp.listBelowSalaryRange.mockReturnValueOnce(of({ items: [], month: '2026-11-01', nextCursor: null }));
    const first = await mount(['comp.salary.read'], '/reports/hr-metrics/alerts', false);
    expect($(first.el, '[data-test="below-empty"]')).not.toBeNull();
    expect($(first.el, '[data-test="below-no-snapshot"]')).toBeNull();
    TestBed.resetTestingModule();
    comp.listBelowSalaryRange.mockReturnValue(of({ items: [], month: null, nextCursor: null }));
    const second = await mount(['comp.salary.read'], '/reports/hr-metrics/alerts', false);
    expect($(second.el, '[data-test="below-no-snapshot"]')).not.toBeNull();
    expect($(second.el, '[data-test="below-empty"]')).toBeNull();
    expect($(second.el, '[data-test="below-month"]')).toBeNull();
  });

  it('F-303/2: reports.alert.pay без comp.salary.read — реєстр не читається; відмова реєстру очищує рядки', async () => {
    api.listHrMetricAlerts.mockReturnValue(of({ items: [alert('a1')], nextCursor: null }));
    const a = await mount(['reports.alert.pay'], '/reports/hr-metrics/alerts', false);
    expect($(a.el, '[data-test="home-queue-cnb"]')).not.toBeNull();
    expect($(a.el, '[data-test="below-range"]')).toBeNull();
    expect(comp.listBelowSalaryRange).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    comp.listBelowSalaryRange.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const b = await mount(['comp.salary.read'], '/reports/hr-metrics/alerts', false);
    expect($(b.el, '[data-test="below-forbidden"]')).not.toBeNull();
    expect($(b.el, '[data-test="below-table"]')).toBeNull();
    expect($(b.el, '[data-test="below-month"]')).toBeNull();
  });
});
