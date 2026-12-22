import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventsService } from 'api';
import { of, throwError } from 'rxjs';
import { hrEventItem } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ManagerInbox } from '../manager/manager-common';
import { EventBatch } from './event-batch';

describe('EventBatch (пакетне закриття)', () => {
  const api = { listHrEvents: vi.fn(), getHrEvent: vi.fn(), completeHrEventSteps: vi.fn(), exportHrEventPackages$Response: vi.fn() };
  const refresh = vi.fn();

  function setup() {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
    refresh.mockReset();
    api.listHrEvents.mockReturnValue(of({ items: ['a', 'b', 'c'].map((x, i) => hrEventItem({ id: x, number: `HE-00010${i}`, version: x === 'c' ? 9 : 3 })), nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.hr-event.handle']), { provide: HrEventsService, useValue: api }, { provide: ManagerInbox, useValue: { refresh } }],
    });
    const fixture = TestBed.createComponent(EventBatch);
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    return { fixture, el: fixture.nativeElement as HTMLElement, changed };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;
  const rows = (el: HTMLElement) => Array.from(el.querySelectorAll('[data-test="batch-row"]')) as HTMLElement[];
  const pick = (el: HTMLElement) => rows(el).forEach((r) => (r.querySelector('[data-test="batch-select"]') as HTMLInputElement).click());
  const type = (row: HTMLElement, sel: string, v: string) => { const f = row.querySelector(sel) as HTMLInputElement; f.value = v; f.dispatchEvent(new Event('input')); };

  it('вибірка — події з поточним кроком «Наказ у 1С»; результат по кожному рядку, помилки пов\'язані з полями, повтор лише невдалих', async () => {
    const { fixture, el, changed } = setup();
    await fixture.whenStable();
    expect(api.listHrEvents).toHaveBeenCalledWith({ step: 'onec', status: 'live', limit: 100 }, expect.anything());
    expect(rows(el).length).toBe(3);
    // рядки за замовчуванням не вибрані; карток не читаємо — версія в рядку списку
    expect(api.getHrEvent).not.toHaveBeenCalled();
    expect(q(el, '[data-test="batch-run"]')?.hasAttribute('disabled')).toBe(true);
    expect(rows(el).every((r) => !(r.querySelector('[data-test="batch-select"]') as HTMLInputElement).checked)).toBe(true);
    (q(el, '[data-test="batch-select-all"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(rows(el).every((r) => (r.querySelector('[data-test="batch-select"]') as HTMLInputElement).checked)).toBe(true);
    type(rows(el)[0], '[data-test="batch-ref"]', '101-к');
    type(rows(el)[1], '[data-test="batch-ref"]', '102-к');
    type(rows(el)[2], '[data-test="batch-ref"]', '');
    (q(el, '[data-test="batch-date"] input') as HTMLInputElement).value = '2026-12-11';
    (q(el, '[data-test="batch-date"] input') as HTMLInputElement).dispatchEvent(new Event('input'));
    // список після пакета (перечитування): невдалі рядки мають нові версії, закритого вже немає
    api.listHrEvents.mockReturnValue(of({ items: [hrEventItem({ id: 'b', version: 5 }), hrEventItem({ id: 'c', version: 11 })], nextCursor: null }));
    api.completeHrEventSteps.mockReturnValue(of({
      completed: 1, failed: 2,
      items: [{ id: 'a', status: 'ok', code: null, version: 4 }, { id: 'b', status: 'error', code: 'note_required', version: null }, { id: 'c', status: 'error', code: 'reference_required', version: null }],
    }));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    // версії — з рядків списку на момент показу
    expect(api.completeHrEventSteps.mock.calls[0][0].body).toEqual({
      code: 'onec', items: [
        { id: 'a', version: 3, reference: '101-к', referenceDate: '2026-12-11', note: null },
        { id: 'b', version: 3, reference: '102-к', referenceDate: '2026-12-11', note: null },
        { id: 'c', version: 9, reference: null, referenceDate: '2026-12-11', note: null },
      ],
    });
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('Закрито: 1, не вдалося: 2.');
    expect(document.activeElement).toBe(q(el, '[data-test="batch-summary"]'));
    const r = rows(el);
    expect(r[0].querySelector('[data-test="batch-result"]')?.textContent?.trim()).toBe('Закрито');
    expect(r[1].querySelector('[data-test="batch-result"]')?.textContent).toContain('Додайте примітку');
    expect(r[2].querySelector('[data-test="batch-result"]')?.textContent).toContain('Вкажіть номер');
    const noteField = r[1].querySelector('[data-test="batch-note"]') as HTMLElement;
    expect(noteField.getAttribute('aria-invalid')).toBe('true');
    expect(noteField.getAttribute('aria-describedby')).toBe('br-b');
    expect((r[2].querySelector('[data-test="batch-ref"]') as HTMLElement).getAttribute('aria-invalid')).toBe('true');
    expect((r[0].querySelector('[data-test="batch-ref"]') as HTMLInputElement).disabled).toBe(true);
    expect(changed).toHaveBeenCalled();
    expect(refresh).toHaveBeenCalled();
    expect(api.getHrEvent).not.toHaveBeenCalled();
    expect(api.listHrEvents).toHaveBeenCalledTimes(2); // після пакета список перечитано (свіжі версії для повтору)
    expect(rows(el).length).toBe(3); // закритий рядок лишається з результатом
    const firstKey = api.completeHrEventSteps.mock.calls[0][0]['Idempotency-Key'];
    expect(firstKey).toBeTruthy();

    // повтор: лише невдалі, з виправленими полями
    type(r[1], '[data-test="batch-note"]', 'Чекаємо відповіді 1С');
    type(r[2], '[data-test="batch-ref"]', '103-к');
    api.completeHrEventSteps.mockReturnValue(of({ completed: 2, failed: 0, items: [{ id: 'b', status: 'ok', code: null, version: 4 }, { id: 'c', status: 'ok', code: null, version: 10 }] }));
    (q(el, '[data-test="batch-retry"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const second = api.completeHrEventSteps.mock.calls[1][0].body.items;
    expect(second.map((i: { id: string }) => i.id)).toEqual(['b', 'c']);
    expect(second[0]).toMatchObject({ note: 'Чекаємо відповіді 1С' });
    expect(second.map((i: { version: number }) => i.version)).toEqual([5, 11]); // версії — зі списку, перечитаного після першої спроби
    expect(api.completeHrEventSteps.mock.calls[1][0]['Idempotency-Key']).not.toBe(firstKey); // «Повторити невдалі» — нова спроба
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('Закрито: 3');
    expect(q(el, '[data-test="batch-retry"]')).toBeNull();
  });

  it('показано перші 100: підказка при nextCursor; усі рядки одразу вибираються без запитів карток', async () => {
    const { fixture, el } = setup();
    api.listHrEvents.mockReturnValue(of({ items: Array.from({ length: 12 }, (_, i) => hrEventItem({ id: `z${i}`, number: `HE-0002${i}` })), nextCursor: 'c' }));
    fixture.componentInstance['load']();
    await fixture.whenStable();
    expect(q(el, '[data-test="batch-truncated"]')?.textContent).toContain('перші 12');
    (q(el, '[data-test="batch-select-all"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(q(el, '[data-test="batch-run"]')?.hasAttribute('disabled')).toBe(false);
    expect(api.getHrEvent).not.toHaveBeenCalled();
  });

  it('застаріла версія рядка — version_conflict по рядку, решта закрита; після помилки мережі та сама спроба йде з тим самим ключем', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    pick(el);
    rows(el).forEach((r) => type(r, '[data-test="batch-ref"]', '7-к'));
    await fixture.whenStable();
    api.completeHrEventSteps.mockReturnValueOnce(throwError(() => new Error('offline')));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(q(el, '[data-test="batch-error"]')).not.toBeNull();
    api.completeHrEventSteps.mockReturnValue(of({
      completed: 2, failed: 1,
      items: [{ id: 'a', status: 'ok', code: null, version: 4 }, { id: 'b', status: 'error', code: 'version_conflict', version: null }, { id: 'c', status: 'ok', code: null, version: 10 }],
    }));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const [first, second] = api.completeHrEventSteps.mock.calls;
    expect(second[0]['Idempotency-Key']).toBe(first[0]['Idempotency-Key']);
    expect(second[0].body).toEqual(first[0].body);
    expect(rows(el)[1].querySelector('[data-test="batch-result"]')?.textContent).toContain('змін');
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('Закрито: 2, не вдалося: 1.');
    expect(api.getHrEvent).not.toHaveBeenCalled();
  });

  it('зміна тіла запиту після збою — новий Idempotency-Key', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    pick(el);
    type(rows(el)[0], '[data-test="batch-ref"]', '1-к');
    await fixture.whenStable();
    api.completeHrEventSteps.mockReturnValue(throwError(() => new Error('offline')));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    type(rows(el)[0], '[data-test="batch-ref"]', '2-к');
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const [first, second] = api.completeHrEventSteps.mock.calls;
    expect(first[0]['Idempotency-Key']).toBeTruthy();
    expect(second[0]['Idempotency-Key']).not.toBe(first[0]['Idempotency-Key']);
  });

  it('збій перечитування списку після пакета нічого не ламає: результат і рядки на місці, кнопка повтору доступна', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    pick(el);
    rows(el).forEach((r) => type(r, '[data-test="batch-ref"]', '7-к'));
    await fixture.whenStable();
    api.listHrEvents.mockReturnValue(throwError(() => new Error('offline')));
    api.completeHrEventSteps.mockReturnValue(of({
      completed: 2, failed: 1,
      items: [{ id: 'a', status: 'ok', code: null, version: 4 }, { id: 'b', status: 'error', code: 'version_conflict', version: null }, { id: 'c', status: 'ok', code: null, version: 10 }],
    }));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(rows(el).length).toBe(3);
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('Закрито: 2, не вдалося: 1.');
    expect(q(el, '[data-test="batch-load-error"]')).toBeNull();
    expect((q(el, '[data-test="batch-retry"]') as HTMLButtonElement).disabled).toBe(false);
  });

  it('рядка вже немає серед показаних — повтор дає зрозумілий результат «не знайдено», а не тишу', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    pick(el);
    rows(el).forEach((r) => type(r, '[data-test="batch-ref"]', '7-к'));
    await fixture.whenStable();
    api.completeHrEventSteps.mockReturnValue(of({ completed: 0, failed: 3, items: ['a', 'b', 'c'].map((id) => ({ id, status: 'error', code: 'version_conflict', version: null })) }));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.componentInstance['rows'].set([]);
    api.completeHrEventSteps.mockClear();
    (q(el, '[data-test="batch-retry"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.completeHrEventSteps).not.toHaveBeenCalled();
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('не вдалося: 3');
  });

  it('без номера дата наказу для 1С обов\'язкова: порожня дата блокує відправку', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    (q(el, '[data-test="batch-date"] input') as HTMLInputElement).value = '';
    (q(el, '[data-test="batch-date"] input') as HTMLInputElement).dispatchEvent(new Event('input'));
    type(rows(el)[0], '[data-test="batch-ref"]', '1-к');
    pick(el);
    await fixture.whenStable();
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.completeHrEventSteps).not.toHaveBeenCalled();
    expect(q(el, '[data-test="batch-date"] input')?.getAttribute('aria-invalid')).toBe('true');
  });

  it('DocNet: код docnet, дати немає; порожній список — пояснення', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    api.listHrEvents.mockReturnValue(of({ items: [], nextCursor: null }));
    const s = q(el, '[data-test="batch-code"]') as HTMLSelectElement;
    s.value = 'docnet'; s.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(api.listHrEvents).toHaveBeenLastCalledWith({ step: 'docnet', status: 'live', limit: 100 }, expect.anything());
    expect(q(el, '[data-test="batch-date"]')).toBeNull();
    expect(q(el, '[data-test="batch-empty"]')).not.toBeNull();
  });
});
