import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventsService } from 'api';
import { of } from 'rxjs';
import { hrEventCard, hrEventItem } from '../../../testing/hr-event-fixtures';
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
    api.listHrEvents.mockReturnValue(of({ items: ['a', 'b', 'c'].map((x, i) => hrEventItem({ id: x, number: `HE-00010${i}` })), nextCursor: null }));
    api.getHrEvent.mockImplementation(({ id }: { id: string }) => of(hrEventCard({ version: id === 'c' ? 9 : 3 }, { id })));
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
  const type = (row: HTMLElement, sel: string, v: string) => { const f = row.querySelector(sel) as HTMLInputElement; f.value = v; f.dispatchEvent(new Event('input')); };

  it('вибірка — події з поточним кроком «Наказ у 1С»; результат по кожному рядку, помилки пов\'язані з полями, повтор лише невдалих', async () => {
    const { fixture, el, changed } = setup();
    await fixture.whenStable();
    expect(api.listHrEvents).toHaveBeenCalledWith({ step: 'onec', status: 'live', limit: 100 }, expect.anything());
    expect(rows(el).length).toBe(3);
    type(rows(el)[0], '[data-test="batch-ref"]', '101-к');
    type(rows(el)[1], '[data-test="batch-ref"]', '102-к');
    type(rows(el)[2], '[data-test="batch-ref"]', '');
    (q(el, '[data-test="batch-date"]') as HTMLInputElement).value = '2026-12-11';
    (q(el, '[data-test="batch-date"]') as HTMLInputElement).dispatchEvent(new Event('input'));
    api.completeHrEventSteps.mockReturnValue(of({
      completed: 1, failed: 2,
      items: [{ id: 'a', status: 'ok', code: null, version: 4 }, { id: 'b', status: 'error', code: 'note_required', version: null }, { id: 'c', status: 'error', code: 'reference_required', version: null }],
    }));
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    // версії беремо з карток: у списку їх немає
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

    // повтор: лише невдалі, з виправленими полями
    type(r[1], '[data-test="batch-note"]', 'Чекаємо відповіді 1С');
    type(r[2], '[data-test="batch-ref"]', '103-к');
    api.completeHrEventSteps.mockReturnValue(of({ completed: 2, failed: 0, items: [{ id: 'b', status: 'ok', code: null, version: 4 }, { id: 'c', status: 'ok', code: null, version: 10 }] }));
    (q(el, '[data-test="batch-retry"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const second = api.completeHrEventSteps.mock.calls[1][0].body.items;
    expect(second.map((i: { id: string }) => i.id)).toEqual(['b', 'c']);
    expect(second[0]).toMatchObject({ note: 'Чекаємо відповіді 1С' });
    expect(q(el, '[data-test="batch-summary"]')?.textContent).toContain('Закрито: 3');
    expect(q(el, '[data-test="batch-retry"]')).toBeNull();
  });

  it('без номера дата наказу для 1С обов\'язкова: порожня дата блокує відправку', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    (q(el, '[data-test="batch-date"]') as HTMLInputElement).value = '';
    (q(el, '[data-test="batch-date"]') as HTMLInputElement).dispatchEvent(new Event('input'));
    type(rows(el)[0], '[data-test="batch-ref"]', '1-к');
    (q(el, '[data-test="batch-run"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.completeHrEventSteps).not.toHaveBeenCalled();
    expect(q(el, '[data-test="batch-date"]')?.getAttribute('aria-invalid')).toBe('true');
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
