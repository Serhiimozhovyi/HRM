import { HttpErrorResponse, HttpHeaders, HttpResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventCardDto, HrEventsService } from 'api';
import { Subject, of, throwError } from 'rxjs';
import { hrEventCard, hrEventStep, hrExchange, noEventActions } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { HrEventsFeatures } from './hr-events-features';
import { EventPanel, PanelTab } from './event-panel';

const problem = (status: number, code: string, title = 'Помилка') => throwError(() => new HttpErrorResponse({ status, error: { code, title } }));
const HANDLE = ['hradmin.hr-event.read', 'hradmin.hr-event.handle'];

describe('EventPanel', () => {
  const api = {
    getHrEvent: vi.fn(), claimHrEvent: vi.fn(), completeHrEventStep: vi.fn(), skipHrEventStep: vi.fn(), reopenHrEventStep: vi.fn(), retryHrEventStep: vi.fn(),
    cancelHrEvent: vi.fn(), listHrEventExchanges: vi.fn(), exportHrEventPackage$Response: vi.fn(),
  };
  const refresh = vi.fn();

  function setup(card: HrEventCardDto, perms: string[] = HANDLE, tab: PanelTab = 'steps') {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
    refresh.mockReset();
    api.getHrEvent.mockReturnValue(of(card));
    api.listHrEventExchanges.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: HrEventsService, useValue: api }, { provide: ManagerInbox, useValue: { refresh } },
        { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } }, { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
        { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } }, { provide: HrEventsFeatures, useValue: { moduleOn: signal(true) } }, { provide: ManagerScope, useValue: { off: signal(false) } },
      ],
    });
    const fixture = TestBed.createComponent(EventPanel);
    fixture.componentRef.setInput('id', 'e1');
    fixture.componentRef.setInput('tabOverride', tab);
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    return { fixture, el: fixture.nativeElement as HTMLElement, changed };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;
  const click = (el: HTMLElement, sel: string) => (q(el, sel) as HTMLButtonElement).click();
  const type = (el: HTMLElement, sel: string, value: string) => {
    const f = q(el, sel) as HTMLInputElement;
    f.value = value;
    f.dispatchEvent(new Event('input'));
  };
  const text = (el: HTMLElement, sel: string) => (q(el, sel)?.textContent ?? '').replace(/\s+/g, ' ').trim();

  it('читач (лише .read): кроки, строки й джерело видно; жодних дій, вкладки «Обміни» й запитів журналу обмінів немає', async () => {
    const card = hrEventCard({ sourceRef: 'HR-00041', actions: { ...noEventActions, canClaim: true, canComplete: true } }, { origin: 'request' });
    const { fixture, el } = setup(card, ['hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(text(el, '[data-test="event-panel"] h2')).toContain('HE-000123 · Переведення');
    expect(el.querySelectorAll('[data-test="step"]').length).toBe(4);
    expect(text(el, '[data-test="fact-source"]')).toBe('Запит HR-00041');
    expect(q(el, '[data-test="readonly"]')).not.toBeNull();
    expect(q(el, '[data-test="actions"]')).toBeNull();
    expect(q(el, '[data-test="tab-exchanges"]')).toBeNull();
    expect(api.listHrEventExchanges).not.toHaveBeenCalled();
    expect(el.textContent).not.toMatch(/оклад|грн/i);
  });

  it('дії лише за серверними прапорцями: без прапорців кнопок немає, з canClaim — лише «Узяти в роботу»', async () => {
    const { fixture, el } = setup(hrEventCard());
    await fixture.whenStable();
    expect(el.querySelectorAll('[data-test="actions"] button').length).toBe(0);

    const second = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    await second.fixture.whenStable();
    const labels = Array.from(second.el.querySelectorAll('[data-test="actions"] button')).map((b) => b.textContent?.trim());
    expect(labels).toEqual(['Узяти в роботу']);
  });

  it('«Узяти в роботу»: версія в тілі, картка замінюється, «Вхідні» оновлюються, фокус — на результаті', async () => {
    const { fixture, el, changed } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(of(hrEventCard({ version: 4, actions: noEventActions }, { handlerName: 'Кадровик Тест', mine: true })));
    await fixture.whenStable();
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    expect(api.claimHrEvent).toHaveBeenCalledWith({ id: 'e1', body: { version: 3 } }, expect.anything());
    expect(q(el, '[data-test="act-claim"]')).toBeNull();
    expect(text(el, '[data-test="fact-handler"]')).toBe('Кадровик Тест');
    expect(text(el, '[data-test="panel-result"]')).toBe('Подію взято в роботу');
    expect(document.activeElement).toBe(q(el, '[data-test="panel-result"]'));
    expect(refresh).toHaveBeenCalled();
    expect(changed).toHaveBeenCalled();
  });

  it('1С: номер і дата обов\'язкові; порожнє поле блокує відправку, помилка пов\'язана через aria-describedby; після збереження наступний крок з відповіді', async () => {
    const actions = { ...noEventActions, canComplete: true, referenceRequired: true, referenceDateRequired: true };
    const { fixture, el } = setup(hrEventCard({ actions }));
    const next = hrEventCard({
      version: 4, actions: { ...noEventActions, canComplete: true, referenceRequired: true },
      steps: [hrEventStep(), hrEventStep({ code: 'onec', name: 'Наказ у 1С', seq: 2, reference: '118-к', referenceDate: '2026-12-10' }),
        hrEventStep({ code: 'docnet', name: 'Підписання в DocNet', seq: 3, status: 'active', dueOn: '2026-12-19', doneAt: null, doneOrigin: null })],
    }, { currentStep: 'docnet', currentStepName: 'Підписання в DocNet' });
    api.completeHrEventStep.mockReturnValue(of(next));
    await fixture.whenStable();
    click(el, '[data-test="act-complete"]');
    await fixture.whenStable();
    expect(q(el, '[data-test="field-reference"]')).not.toBeNull();
    expect(q(el, '[data-test="field-date"]')).not.toBeNull();
    type(el, '[data-test="field-date"] input', '');
    click(el, '[data-test="complete-save"]');
    await fixture.whenStable();
    expect(api.completeHrEventStep).not.toHaveBeenCalled();
    const bad = q(el, '[aria-invalid="true"]') as HTMLElement;
    expect(bad).not.toBeNull();
    expect(q(el, `#${bad.getAttribute('aria-describedby')}`)?.textContent).toContain('Вкажіть номер');
    expect(document.activeElement).toBe(bad);

    type(el, '[data-test="field-reference"]', '118-к');
    type(el, '[data-test="field-date"] input', '2026-12-10');
    click(el, '[data-test="complete-save"]');
    await fixture.whenStable();
    expect(api.completeHrEventStep).toHaveBeenCalledWith(
      { id: 'e1', code: 'onec', body: { version: 3, reference: '118-к', referenceDate: '2026-12-10', note: null } }, expect.anything());
    expect(q(el, '[data-test="complete-form"]')).toBeNull();
    expect(text(el, '[data-test="panel-result"]')).toBe('Крок позначено виконаним');
    expect(q(el, '[data-step="docnet"]')?.getAttribute('data-status')).toBe('active');
    expect(el.querySelector('[data-step="onec"] [data-test="step-reference"]')?.textContent).toContain('Наказ 118-к від 10.12.2026');
  });

  it('DocNet: лише номер документа (без дати); сервер: 422 reference_required → текст у полі через aria-describedby', async () => {
    const actions = { ...noEventActions, canComplete: true, referenceRequired: true };
    const card = hrEventCard({ actions }, { currentStep: 'docnet', currentStepName: 'Підписання в DocNet' });
    const { fixture, el } = setup(card);
    api.completeHrEventStep.mockReturnValue(problem(422, 'reference_required'));
    await fixture.whenStable();
    click(el, '[data-test="act-complete"]');
    await fixture.whenStable();
    expect(q(el, '[data-test="field-date"]')).toBeNull();
    type(el, '[data-test="field-reference"]', 'DN-555');
    click(el, '[data-test="complete-save"]');
    await fixture.whenStable();
    expect(api.completeHrEventStep.mock.calls[0][0]).toMatchObject({ code: 'docnet', body: { reference: 'DN-555', referenceDate: null } });
    const err = q(el, '[data-test="complete-error"]');
    expect(err?.textContent).toBe('Вкажіть номер');
    expect(q(el, '[data-test="field-reference"]')?.getAttribute('aria-describedby')).toBe(err?.id);
    expect(document.activeElement).toBe(q(el, '[data-test="field-reference"]'));
  });

  it('крок, що чекає адаптера: примітка обов\'язкова за прапорцем сервера, порожня не йде', async () => {
    const card = hrEventCard({ actions: { ...noEventActions, canComplete: true, referenceRequired: true, referenceDateRequired: true, noteRequired: true },
      steps: [hrEventStep(), hrEventStep({ code: 'onec', seq: 2, status: 'waiting_adapter', doneAt: null, doneOrigin: null })] });
    const { fixture, el } = setup(card);
    await fixture.whenStable();
    expect(q(el, '[data-test="step-waiting"]')).not.toBeNull();
    click(el, '[data-test="act-complete"]');
    await fixture.whenStable();
    expect(q(el, '[data-test="complete-waiting"]')).not.toBeNull();
    type(el, '[data-test="field-reference"]', '1-к');
    click(el, '[data-test="complete-save"]');
    await fixture.whenStable();
    expect(api.completeHrEventStep).not.toHaveBeenCalled();
    expect(q(el, '[data-test="field-note"]')?.getAttribute('aria-invalid')).toBe('true');
  });

  it('пропуск DocNet: потрібна причина, лише за canSkip; запит із кодом docnet', async () => {
    const card = hrEventCard({ actions: { ...noEventActions, canSkip: true, canComplete: true, referenceRequired: true } }, { currentStep: 'docnet', currentStepName: 'Підписання в DocNet' });
    const { fixture, el } = setup(card);
    api.skipHrEventStep.mockReturnValue(of(hrEventCard({ version: 4 })));
    await fixture.whenStable();
    click(el, '[data-test="act-skip"]');
    await fixture.whenStable();
    expect(text(el, '[data-test="skip-form"] legend')).toBe('Пропустити підписання в DocNet?');
    click(el, '[data-test="skip-confirm"]');
    await fixture.whenStable();
    expect(api.skipHrEventStep).not.toHaveBeenCalled();
    expect(q(el, '[data-test="reason"]')?.getAttribute('aria-describedby')).toBe('action-error');
    type(el, '[data-test="reason"]', 'Документ не потрібен');
    click(el, '[data-test="skip-confirm"]');
    await fixture.whenStable();
    expect(api.skipHrEventStep).toHaveBeenCalledWith({ id: 'e1', code: 'docnet', body: { version: 3, reason: 'Документ не потрібен' } }, expect.anything());
    expect(text(el, '[data-test="panel-result"]')).toBe('Крок пропущено');
  });

  it('повернення кроку: лише за reopenStep, спершу підтвердження; без прапорця з кроком від 1С — пояснення', async () => {
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, reopenStep: 'prepare' } }));
    api.reopenHrEventStep.mockReturnValue(of(hrEventCard({ version: 4 })));
    await fixture.whenStable();
    click(el, '[data-test="act-reopen"]');
    await fixture.whenStable();
    expect(api.reopenHrEventStep).not.toHaveBeenCalled();
    expect(text(el, '[data-test="reopen-form"] legend')).toBe('Повернути останній закритий крок?');
    click(el, '[data-test="reopen-confirm"]');
    await fixture.whenStable();
    expect(api.reopenHrEventStep).toHaveBeenCalledWith({ id: 'e1', code: 'prepare', body: { version: 3 } }, expect.anything());

    const locked = setup(hrEventCard({ steps: [hrEventStep({ doneOrigin: 'reconcile' }), hrEventStep({ code: 'onec', seq: 2, status: 'active', doneAt: null, doneOrigin: null })] }));
    await locked.fixture.whenStable();
    expect(text(locked.el, '[data-test="reopen-locked"]')).toBe('Наказ зафіксовано з 1С. Повернення кроку недоступне.');
    expect(q(locked.el, '[data-test="act-reopen"]')).toBeNull();
  });

  it('конфлікт версій: «Подія змінилась. Перегляньте актуальний стан» і «Оновити» перечитує картку', async () => {
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(problem(409, 'version_conflict'));
    await fixture.whenStable();
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    expect(text(el, '[data-test="panel-conflict"]')).toContain('Подія змінилась. Перегляньте актуальний стан');
    api.getHrEvent.mockReturnValue(of(hrEventCard({ version: 5 })));
    click(el, '[data-test="panel-refresh"]');
    await fixture.whenStable();
    expect(api.getHrEvent).toHaveBeenCalledTimes(2);
    expect(q(el, '[data-test="panel-conflict"]')).toBeNull();
  });

  it('помилка дії без поля: текст у role=alert, кнопка пов\'язана через aria-describedby; дані не змінено', async () => {
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(problem(409, 'not_manual_origin'));
    await fixture.whenStable();
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    const err = q(el, '[data-test="action-error"]');
    expect(err?.getAttribute('role')).toBe('alert');
    expect(err?.textContent).toBe('Скасувати можна лише ручну подію без джерела.');
    expect(q(el, '[data-test="act-claim"]')?.getAttribute('aria-describedby')).toBe('action-error');
  });

  it('застаріла відповідь load() не перекриває картку нової події', async () => {
    const { fixture, el } = setup(hrEventCard());
    const first = new Subject<HrEventCardDto>();
    api.getHrEvent.mockReset().mockReturnValueOnce(first).mockReturnValueOnce(of(hrEventCard({}, { id: 'e2', number: 'HE-000222' })));
    fixture.componentRef.setInput('id', 'e1');
    await fixture.whenStable();
    fixture.componentRef.setInput('id', 'e2');
    await fixture.whenStable();
    first.next(hrEventCard({}, { id: 'e1', number: 'HE-000111' }));
    await fixture.whenStable();
    expect(text(el, '[data-test="event-panel"] h2')).toContain('HE-000222');
  });

  it.each(['version_conflict', 'invalid_step', 'hr_event_closed', 'step_closed_by_source', 'order_already_propagated'])('409 %s: повідомлення про застарілий стан і «Оновити»', async (code) => {
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(problem(409, code));
    await fixture.whenStable();
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    expect(q(el, '[data-test="panel-conflict"]')).not.toBeNull();
    expect(q(el, '[data-test="panel-refresh"]')).not.toBeNull();
  });

  it('«Оновити» з помилкою показує її, а не мовчить', async () => {
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }));
    api.claimHrEvent.mockReturnValue(problem(409, 'version_conflict'));
    await fixture.whenStable();
    click(el, '[data-test="act-claim"]');
    await fixture.whenStable();
    api.getHrEvent.mockReturnValue(problem(500, 'x', ''));
    click(el, '[data-test="panel-refresh"]');
    await fixture.whenStable();
    expect(text(el, '[data-test="refresh-error"]')).toBe('Не вдалося виконати дію. Дані не змінено.');
    expect(q(el, '[data-test="panel-conflict"]')).not.toBeNull();
  });

  it('панель — діалог із пасткою фокуса (Tab у циклі) і назвою', async () => {
    const { fixture, el } = setup(hrEventCard());
    await fixture.whenStable();
    const dialog = q(el, '[role="dialog"]');
    expect(dialog?.getAttribute('aria-modal')).toBe('true');
    expect(dialog?.getAttribute('aria-labelledby')).toBeTruthy();
    // CDK-пастка ставить дві якорі навколо діалогу: Tab і Shift+Tab замикаються в панелі.
    expect(el.querySelectorAll('.cdk-focus-trap-anchor').length).toBe(2);
    expect((dialog as HTMLElement).style.width).toBe('640px');
  });

  it('подію не знайдено (404): повідомлення замість картки', async () => {
    const { fixture, el } = setup(hrEventCard());
    api.getHrEvent.mockReturnValue(problem(404, 'hr_event_not_found'));
    fixture.componentRef.setInput('id', 'e2');
    await fixture.whenStable();
    expect(q(el, '[data-test="panel-notfound"]')).not.toBeNull();
  });

  describe('Обміни (лише .handle)', () => {
    const exchangeCard = (flags = {}) => hrEventCard({ actions: { ...noEventActions, ...flags } });

    it('журнал обмінів: рядки з кодами, без реквізитів; вкладка є лише з правом', async () => {
      const { fixture, el } = setup(exchangeCard(), HANDLE, 'exchanges');
      api.listHrEventExchanges.mockReturnValue(of([hrExchange(), hrExchange({ id: 'x2', operation: 'submit', status: 'failed', errorCode: 'timeout', system: 'docnet' })]));
      fixture.componentRef.setInput('id', 'e1');
      await fixture.whenStable();
      expect(q(el, '[data-test="tab-exchanges"]')).not.toBeNull();
      expect(api.listHrEventExchanges).toHaveBeenCalledWith({ id: 'e1' }, expect.anything());
      const rows = el.querySelectorAll('[data-test="exchange-row"]');
      expect(rows.length).toBe(2);
      expect(rows[1].textContent).toContain('timeout');
      expect(rows[1].textContent).toContain('DocNet');
    });

    it('повтор обміну: лише за canRetry, спершу підтвердження, далі нова картка й оновлення «Вхідних»', async () => {
      const { fixture, el, changed } = setup(exchangeCard({ canRetry: true }), HANDLE, 'exchanges');
      api.retryHrEventStep.mockReturnValue(of(hrEventCard({ version: 4 })));
      await fixture.whenStable();
      click(el, '[data-test="retry"]');
      await fixture.whenStable();
      expect(api.retryHrEventStep).not.toHaveBeenCalled();
      click(el, '[data-test="retry-confirm"]');
      await fixture.whenStable();
      expect(api.retryHrEventStep).toHaveBeenCalledWith({ id: 'e1', code: 'onec', body: { version: 3 } }, expect.anything());
      expect(text(el, '[data-test="panel-result"]')).toBe('Обмін повторено');
      expect(refresh).toHaveBeenCalled();
      expect(changed).toHaveBeenCalled();
      const without = setup(exchangeCard(), HANDLE, 'exchanges');
      await without.fixture.whenStable();
      expect(q(without.el, '[data-test="retry"]')).toBeNull();
    });

    it('експорт пакета: формат у запиті, файл завантажується, результат оголошується', async () => {
      const { fixture, el } = setup(exchangeCard(), HANDLE, 'exchanges');
      const url = vi.fn(() => 'blob:x');
      Object.assign(URL, { createObjectURL: url, revokeObjectURL: vi.fn() });
      const click$ = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
      api.exportHrEventPackage$Response.mockReturnValue(of(new HttpResponse({ body: new Blob(['x']), headers: new HttpHeaders({ 'Content-Disposition': 'attachment; filename="hr-events-onec-2026-12-12.json"' }) })));
      await fixture.whenStable();
      (q(el, '[data-test="format-json"]') as HTMLInputElement).click();
      click(el, '[data-test="export"]');
      await fixture.whenStable();
      expect(api.exportHrEventPackage$Response).toHaveBeenCalledWith({ id: 'e1', system: 'onec', format: 'json' }, expect.anything());
      expect(click$).toHaveBeenCalled();
      expect(text(el, '[data-test="export-ok"]')).toContain('hr-events-onec-2026-12-12.json');
      expect(document.activeElement).toBe(q(el, '[data-test="export-ok"]'));
      click$.mockRestore();
    });

    it('помилка експорту (409 у Blob) читається з коду й пов\'язана з кнопкою', async () => {
      const { fixture, el } = setup(exchangeCard(), HANDLE, 'exchanges');
      api.exportHrEventPackage$Response.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409, error: new Blob([JSON.stringify({ code: 'hr_event_package_not_applicable' })]) })));
      await fixture.whenStable();
      click(el, '[data-test="export"]');
      await new Promise((r) => setTimeout(r, 0));
      await fixture.whenStable();
      expect(text(el, '[data-test="export-error"]')).toBe('Для цієї події пакет зараз не потрібен.');
      expect(q(el, '[data-test="export"]')?.getAttribute('aria-describedby')).toBe('export-error');
    });
  });

  describe('Звірка', () => {
    const mismatch = (flags = {}) => hrEventCard({
      actions: { ...noEventActions, ...flags },
      steps: [hrEventStep(), hrEventStep({ code: 'onec', seq: 2, reference: '1-к' }), hrEventStep({ code: 'confirm', name: 'Зміна в копії 1С', seq: 3, status: 'active', doneAt: null, doneOrigin: null })],
    }, { status: 'awaiting_confirmation', currentStep: 'confirm', currentStepName: 'Зміна в копії 1С', mismatchCode: 'date_differs' });

    it('розбіжність: пояснення, примітка обов\'язкова за прапорцем, підтвердження — completeHrEventStep(confirm)', async () => {
      const { fixture, el } = setup(mismatch({ canComplete: true, noteRequired: true }), HANDLE, 'reconcile');
      api.completeHrEventStep.mockReturnValue(of(hrEventCard({ version: 4 }, { status: 'done', currentStep: null, currentStepName: null })));
      await fixture.whenStable();
      expect(text(el, '[data-test="recon-mismatch"]')).toContain('Дата набрання чинності в копії 1С інша');
      expect(text(el, '[data-test="recon-copy"]')).toBe('є розбіжність');
      click(el, '[data-test="recon-confirm"]');
      await fixture.whenStable();
      click(el, '[data-test="complete-save"]');
      await fixture.whenStable();
      expect(api.completeHrEventStep).not.toHaveBeenCalled();
      expect(q(el, '[data-test="field-note"]')?.getAttribute('aria-invalid')).toBe('true');
      type(el, '[data-test="field-note"]', 'Дату перевірено');
      click(el, '[data-test="complete-save"]');
      await fixture.whenStable();
      expect(api.completeHrEventStep).toHaveBeenCalledWith({ id: 'e1', code: 'confirm', body: { version: 3, reference: null, referenceDate: null, note: 'Дату перевірено' } }, expect.anything());
    });

    it('читач: звірку бачить, підтвердити не може', async () => {
      const { fixture, el } = setup(mismatch(), ['hradmin.hr-event.read'], 'reconcile');
      await fixture.whenStable();
      expect(q(el, '[data-test="recon-mismatch"]')).not.toBeNull();
      expect(q(el, '[data-test="recon-confirm"]')).toBeNull();
      expect(q(el, '[data-test="recon-readonly"]')).not.toBeNull();
    });
  });
});
