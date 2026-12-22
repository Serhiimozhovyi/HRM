import { TestBed } from '@angular/core/testing';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { SlotDialog } from './slot-dialog';

describe('SlotDialog', () => {
  const pattern = vi.fn(() => of({ created: 4, skipped: 1 }));
  const slot = vi.fn(() => of({ id: 's' }));
  function setup(mode: 'slot' | 'pattern') {
    pattern.mockClear(); slot.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { createPsychSlotPattern: pattern, createPsychSlot: slot } }],
    });
    const fixture = TestBed.createComponent(SlotDialog);
    fixture.componentRef.setInput('mode', mode);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const type = (el: HTMLElement, sel: string, value: string) => { const i = el.querySelector(sel) as HTMLInputElement; i.value = value; i.dispatchEvent(new Event('input')); };

  it('шаблон: дні, період, проміжок часу й формати йдуть у запит', async () => {
    const { fixture, el } = setup('pattern');
    (el.querySelector('[data-test="weekday-1"]') as HTMLInputElement).click(); // зняти пн
    (el.querySelector('[data-test="weekday-2"]') as HTMLInputElement).click(); // додати вт
    type(el, '[data-test="pattern-from"] input', '2026-12-15');
    type(el, '[data-test="pattern-to"] input', '2027-01-31');
    type(el, '[data-test="pattern-times"]', '09:00-13:00, 14:00');
    type(el, '[data-test="pattern-duration"]', '45');
    fixture.detectChanges();
    (el.querySelector('[data-test="slot-save"]') as HTMLElement).click();
    expect(pattern).toHaveBeenCalledWith({ body: { weekdays: [2, 3], from: '2026-12-15', to: '2027-01-31', durationMin: 45, formats: ['in_person', 'online'], staffId: null, times: ['09:00-13:00', '14:00'] } });
  });

  it('разовий слот: час у Києві перетворюється на момент UTC; кінець раніше початку блокує збереження', async () => {
    const { fixture, el } = setup('slot');
    type(el, '[data-test="slot-date"] input', '2026-12-15');
    type(el, '[data-test="slot-start"] input', '10:00');
    type(el, '[data-test="slot-end"] input', '09:00');
    fixture.detectChanges();
    expect((el.querySelector('[data-test="slot-save"]') as HTMLButtonElement).disabled).toBe(true);
    type(el, '[data-test="slot-end"] input', '10:50');
    fixture.detectChanges();
    (el.querySelector('[data-test="slot-save"]') as HTMLElement).click();
    expect(slot).toHaveBeenCalledWith({ body: { startsAt: '2026-12-15T08:00:00.000Z', endsAt: '2026-12-15T08:50:00.000Z', formats: ['in_person', 'online'], staffId: null } });
  });
});
