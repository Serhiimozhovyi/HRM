import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HrEventsService, OrgService } from 'api';
import { Subject, of, throwError } from 'rxjs';
import { hrEventCard, hrEventItem, noEventActions } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { ManagerInbox } from '../manager/manager-common';
import { HR_EVENT_ROUTES } from './hr-events.routes';

const HANDLE = ['hradmin.hr-event.read', 'hradmin.hr-event.handle'];
const READ = ['hradmin.hr-event.read'];

describe('Журнал кадрових подій', () => {
  const api = {
    getHrEventsSummary: vi.fn(), listHrEvents: vi.fn(), getHrEvent: vi.fn(), claimHrEvent: vi.fn(), listHrEventExchanges: vi.fn(),
  };
  const refresh = vi.fn();
  const inboxChanged$ = new Subject<void>();
  const summary = { unfinished: 7, overdueSteps: 2, missingDocuments: 1, awaitingOneC: 3, mismatches: 4 };

  async function open(url: string, perms: string[] = HANDLE, card = hrEventCard()) {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
    refresh.mockReset();
    api.getHrEventsSummary.mockReturnValue(of(summary));
    api.listHrEvents.mockReturnValue(of({ items: [hrEventItem(), hrEventItem({ id: 'e2', number: 'HE-000124', overdue: true, mismatchCode: 'date_differs', mine: true, currentStep: 'confirm', currentStepName: 'Зміна в копії 1С' })], nextCursor: null }));
    api.getHrEvent.mockReturnValue(of(card));
    api.listHrEventExchanges.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'hr-events', children: HR_EVENT_ROUTES }, { path: 'forbidden', children: [] }], withComponentInputBinding()), provideTestI18n(), provideFakeAuth(perms),
        { provide: HrEventsService, useValue: api }, { provide: OrgService, useValue: { listDepartments: () => of([{ id: 'd1', name: 'Склад 2', parentId: null, headName: null, path: '/01a27b/c3d4' }]) } },
        { provide: RealtimeService, useValue: { inboxChanged$ } }, { provide: ManagerInbox, useValue: { refresh } },
      ],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await harness.fixture.whenStable();
    return { harness, el: harness.routeNativeElement as HTMLElement, router: TestBed.inject(Router) };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;
  const text = (el: HTMLElement, sel: string) => (q(el, sel)?.textContent ?? '').replace(/\s+/g, ' ').trim();
  const lastList = () => api.listHrEvents.mock.calls.at(-1)?.[0];

  it('плитки з серверного зведення: усі п\'ять — фільтри-кнопки', async () => {
    const { el } = await open('/hr-events');
    expect(text(el, '[data-test="tile-unfinished"] .n')).toBe('7');
    expect(text(el, '[data-test="tile-overdue"] .n')).toBe('2');
    expect(text(el, '[data-test="tile-onec"] .n')).toBe('3');
    expect(text(el, '[data-test="tile-missing"] .n')).toBe('1');
    expect(text(el, '[data-test="tile-mismatch"] .n')).toBe('4');
    for (const k of ['unfinished', 'overdue', 'missing', 'onec', 'mismatch']) {
      expect(q(el, `[data-test="tile-${k}"]`)?.tagName).toBe('BUTTON');
      expect(text(el, `[data-test="tile-${k}"] .k`)).toBe('фільтр журналу');
    }
    expect(el.textContent).not.toContain('F-704');
  });

  it('плитка «Розбіжності» ставить серверний mismatch, виключає інші плитки, повторний клік і «Скинути» знімають, не-live статус скидає', async () => {
    const { harness, el } = await open('/hr-events');
    const pick = async (sel: string, v: string) => { const s = q(el, sel) as HTMLSelectElement; s.value = v; s.dispatchEvent(new Event('change')); await harness.fixture.whenStable(); };
    expect(lastList().mismatch).toBeUndefined();
    q(el, '[data-test="tile-mismatch"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ mismatch: true, status: 'live' });
    expect(lastList().overdue).toBeUndefined();
    expect(lastList().missingDocuments).toBeUndefined();
    expect(q(el, '[data-test="tile-mismatch"]')?.getAttribute('aria-pressed')).toBe('true');
    q(el, '[data-test="tile-missing"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ missingDocuments: true });
    expect(lastList().mismatch).toBeUndefined();
    q(el, '[data-test="tile-mismatch"]')?.click();
    await harness.fixture.whenStable();
    q(el, '[data-test="tile-mismatch"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList().mismatch).toBeUndefined();
    expect(q(el, '[data-test="tile-unfinished"]')?.getAttribute('aria-pressed')).toBe('true');
    q(el, '[data-test="tile-mismatch"]')?.click();
    await harness.fixture.whenStable();
    q(el, '[data-test="filters-reset"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList().mismatch).toBeUndefined();
    q(el, '[data-test="tile-mismatch"]')?.click();
    await harness.fixture.whenStable();
    await pick('[data-test="filter-status"]', 'all');
    expect(lastList().mismatch).toBeUndefined();
    expect(lastList().status).toBe('all');
  });

  it('плитка-фільтр «Прострочені кроки» й «Чекає 1С» ставлять серверні фільтри, повторний клік знімає', async () => {
    const { harness, el } = await open('/hr-events');
    expect(lastList()).toMatchObject({ status: 'live', limit: 25 });
    q(el, '[data-test="tile-overdue"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ overdue: true, status: 'live' });
    expect(q(el, '[data-test="tile-overdue"]')?.getAttribute('aria-pressed')).toBe('true');
    q(el, '[data-test="tile-onec"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ step: 'onec' });
    expect(lastList().overdue).toBeUndefined();
    q(el, '[data-test="tile-onec"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList().step).toBeUndefined();
    expect(q(el, '[data-test="tile-unfinished"]')?.getAttribute('aria-pressed')).toBe('true');
  });

  it('плитка «Прострочено підготовку документів» ставить серверний missingDocuments, виключає інші плитки, повторний клік знімає', async () => {
    const { harness, el } = await open('/hr-events');
    expect(lastList().missingDocuments).toBeUndefined();
    q(el, '[data-test="tile-missing"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ missingDocuments: true, status: 'live' });
    expect(lastList().overdue).toBeUndefined();
    expect(q(el, '[data-test="tile-missing"]')?.getAttribute('aria-pressed')).toBe('true');
    expect(q(el, '[data-test="filters-reset"]')).not.toBeNull();
    q(el, '[data-test="tile-overdue"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ overdue: true });
    expect(lastList().missingDocuments).toBeUndefined();
    q(el, '[data-test="tile-missing"]')?.click();
    await harness.fixture.whenStable();
    q(el, '[data-test="tile-missing"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList().missingDocuments).toBeUndefined();
    expect(q(el, '[data-test="tile-unfinished"]')?.getAttribute('aria-pressed')).toBe('true');
  });

  it('зміна статусу на не-live скидає плитки-фільтри «прострочені» і «підготовка документів»', async () => {
    const { harness, el } = await open('/hr-events');
    const pick = async (v: string) => { const sel = q(el, '[data-test="filter-status"]') as HTMLSelectElement; sel.value = v; sel.dispatchEvent(new Event('change')); await harness.fixture.whenStable(); };
    q(el, '[data-test="tile-missing"]')?.click();
    await harness.fixture.whenStable();
    await pick('all');
    expect(lastList().missingDocuments).toBeUndefined();
    q(el, '[data-test="tile-overdue"]')?.click();
    await harness.fixture.whenStable();
    expect(lastList().overdue).toBe(true);
    await pick('cancelled');
    expect(lastList().overdue).toBeUndefined();
    expect(lastList()).toMatchObject({ status: 'cancelled' });
  });

  it('фільтри за видом, статусом, кроком, підрозділом і «лише мої» йдуть у запит; «Скинути» повертає початковий стан', async () => {
    const { harness, el } = await open('/hr-events');
    const pick = async (sel: string, v: string) => { const s = q(el, sel) as HTMLSelectElement; s.value = v; s.dispatchEvent(new Event('change')); await harness.fixture.whenStable(); };
    await pick('[data-test="filter-kind"]', 'hire');
    await pick('[data-test="filter-status"]', 'all');
    await pick('[data-test="filter-step"]', 'docnet');
    await pick('[data-test="filter-department"]', 'd1');
    const mine = q(el, '[data-test="filter-mine"]') as HTMLInputElement;
    mine.checked = true; mine.dispatchEvent(new Event('change'));
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ kind: 'hire', status: 'all', step: 'docnet', departmentId: 'd1', mine: true });
    (q(el, '[data-test="filters-reset"]') as HTMLButtonElement).click();
    await harness.fixture.whenStable();
    expect(lastList()).toMatchObject({ status: 'live' });
    expect(lastList().kind).toBeUndefined();
  });

  it('таблиця: номер, вид, крок, строк із позначкою «прострочено», виконавець; ПІБ і суми в списку немає', async () => {
    const { el } = await open('/hr-events');
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('HE-000123');
    expect(rows[0].textContent).toContain('Наказ у 1С');
    expect(rows[0].textContent).toContain('Кадровик Т.');
    expect(rows[1].querySelector('[data-test="row-overdue"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-test="row-mismatch"]')).not.toBeNull();
    expect(rows[1].textContent).toContain('Ви');
    expect(el.textContent).not.toContain('Працівник Вигаданий');
    expect(q(el, 'tbody')?.textContent).not.toMatch(/оклад|грн/i);
  });

  it('кадровик: «Нова подія» і «Пакетне закриття»; читач (HRBP, C&B): лише перегляд, без них', async () => {
    const hr = await open('/hr-events');
    expect(q(hr.el, '[data-test="new-event"]')?.getAttribute('href')).toBe('/hr-events/new');
    expect(q(hr.el, '[data-test="batch-open"]')?.getAttribute('href')).toBe('/hr-events/batch');
    const ro = await open('/hr-events', READ);
    expect(q(ro.el, '[data-test="new-event"]')).toBeNull();
    expect(q(ro.el, '[data-test="batch-open"]')).toBeNull();
    expect(q(ro.el, '[data-test="journal-readonly"]')).not.toBeNull();
  });

  it('модуль вимкнено (404): «Кадрові події вимкнено»; збій завантаження — повідомлення з «Повторити»', async () => {
    TestBed.resetTestingModule();
    const off = await open('/hr-events');
    api.getHrEventsSummary.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    api.listHrEvents.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    inboxChanged$.next();
    await off.harness.fixture.whenStable();
    expect(q(off.el, '[data-test="events-off"]')).not.toBeNull();

    const err = await open('/hr-events');
    api.listHrEvents.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    (q(err.el, '[data-test="tile-overdue"]') as HTMLButtonElement).click();
    await err.harness.fixture.whenStable();
    expect(q(err.el, '[data-test="journal-error"]')).not.toBeNull();
    api.listHrEvents.mockReturnValue(of({ items: [hrEventItem()], nextCursor: null }));
    (q(err.el, '[data-test="journal-retry"]') as HTMLButtonElement).click();
    await err.harness.fixture.whenStable();
    expect(q(err.el, '[data-test="journal-error"]')).toBeNull();
  });

  it('клік по рядку журналу відкриває панель події (без помилки routeConfig у конструкторі панелі)', async () => {
    const { harness, el, router } = await open('/hr-events');
    expect(q(el, '[data-test="event-panel"]')).toBeNull();
    const errors: unknown[] = [];
    const spy = vi.spyOn(console, 'error').mockImplementation((...a) => { errors.push(a); });
    (q(el, '[data-row="e1"]') as HTMLElement).click();
    await harness.fixture.whenStable();
    await new Promise((r) => setTimeout(r, 0));
    await harness.fixture.whenStable();
    spy.mockRestore();
    expect(router.url).toBe('/hr-events/e1');
    expect(text(el, '[data-test="event-panel"] h2')).toContain('HE-000123');
    expect(JSON.stringify(errors)).not.toContain('routeConfig');
  });

  it('фільтр «Підрозділ» показує назви підрозділів, а не шляхи з ідентифікаторів', async () => {
    const { el } = await open('/hr-events');
    const options = [...(q(el, '[data-test="filter-department"]') as HTMLSelectElement).options].map((o) => o.textContent?.trim());
    expect(options).toContain('Склад 2');
  });

  it('/hr-events/{id} відкриває панель поверх журналу; закриття повертає на журнал і фокус на рядок події', async () => {
    const { harness, el, router } = await open('/hr-events/e1');
    expect(api.getHrEvent).toHaveBeenCalledWith({ id: 'e1' }, expect.anything());
    expect(text(el, '[data-test="event-panel"] h2')).toContain('HE-000123');
    expect(q(el, '[data-row="e1"]')?.classList.contains('active')).toBe(true);
    (q(el, '[data-test="drawer-close"]') as HTMLButtonElement).click();
    await harness.fixture.whenStable();
    await new Promise((r) => setTimeout(r, 0));
    await harness.fixture.whenStable();
    expect(router.url).toBe('/hr-events');
    expect(q(el, '[data-test="event-panel"]')).toBeNull();
    expect(document.activeElement).toBe(q(el, '[data-row="e1"]'));
  });

  it('дія в панелі оновлює таблицю й плитки журналу та лічильник «Вхідних»', async () => {
    const { harness, el } = await open('/hr-events/e1', HANDLE, hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(of(hrEventCard({ version: 4 })));
    api.getHrEventsSummary.mockClear();
    api.listHrEvents.mockClear();
    (q(el, '[data-test="act-claim"]') as HTMLButtonElement).click();
    await harness.fixture.whenStable();
    expect(api.claimHrEvent).toHaveBeenCalled();
    expect(api.getHrEventsSummary).toHaveBeenCalledTimes(1);
    expect(api.listHrEvents).toHaveBeenCalledTimes(1);
    expect(refresh).toHaveBeenCalled();
  });

  it('перемикання вкладок не перестворює панель: той самий drawer, картка не перечитується, фокус лишається на посиланні вкладки', async () => {
    const { harness, el, router } = await open('/hr-events/e1');
    const drawer = q(el, '[data-test="event-panel"]');
    api.getHrEvent.mockClear();
    const link = q(el, '[data-test="tab-reconcile"]') as HTMLAnchorElement;
    link.focus();
    link.click();
    await harness.fixture.whenStable();
    expect(router.url).toBe('/hr-events/e1/reconcile');
    expect(q(el, '[data-test="event-panel"]')).toBe(drawer);
    expect(api.getHrEvent).not.toHaveBeenCalled();
    expect(q(el, '[data-test="tab-reconcile"]')?.getAttribute('aria-current')).toBe('page');
    expect(q(el, '[data-test="reconcile"]')).not.toBeNull();
    expect(document.activeElement).toBe(q(el, '[data-test="tab-reconcile"]'));
  });

  describe('прямі маршрути без права .handle', () => {
    it.each(['/hr-events/e1/exchanges', '/hr-events/new', '/hr-events/batch'])('%s для читача (HRBP, C&B) закритий: /forbidden', async (url) => {
      const { router } = await open(url, READ);
      expect(router.url).toBe('/forbidden');
    });

    it('читач бачить панель події й звірку, але не обміни; кадровик — усі три вкладки', async () => {
      const ro = await open('/hr-events/e1/reconcile', READ);
      expect(ro.router.url).toBe('/hr-events/e1/reconcile');
      expect(q(ro.el, '[data-test="tab-reconcile"]')).not.toBeNull();
      expect(q(ro.el, '[data-test="tab-exchanges"]')).toBeNull();
      const hr = await open('/hr-events/e1/exchanges');
      expect(hr.router.url).toBe('/hr-events/e1/exchanges');
      expect(q(hr.el, '[data-test="tab-exchanges"]')?.getAttribute('aria-current')).toBe('page');
      expect(api.listHrEventExchanges).toHaveBeenCalled();
    });
  });
});
