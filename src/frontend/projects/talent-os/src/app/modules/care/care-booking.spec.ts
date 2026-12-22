import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { CareBooking } from './care-booking';

const staff = { id: 's1', name: 'Тестова Спеціалістка', formats: ['online', 'phone'], about: null, officeLocation: null };
const staff2 = { id: 's2', name: 'Друга Спеціалістка', formats: ['online'], about: null, officeLocation: null };
const slot2 = { id: 'sl2', staffId: 's2', staffName: staff2.name, startsAt: '2026-12-16T09:00:00Z', endsAt: '2026-12-16T09:50:00Z', formats: ['online'] };
const slot = { id: 'sl1', staffId: 's1', staffName: staff.name, startsAt: '2026-12-15T08:00:00Z', endsAt: '2026-12-15T08:50:00Z', formats: ['online'] };

describe('CareBooking', () => {
  const created = vi.fn(() => of({ id: 'b1' }));
  const rescheduled = vi.fn(() => of({ id: 'b2' }));
  const slots = vi.fn(() => of([slot]));

  let staffList: unknown[] = [staff];

  async function setup(query: Record<string, string> = {}, groups: () => unknown = () => of([])) {
    created.mockClear(); rescheduled.mockClear(); slots.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } },
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: { get: (k: string) => query[k] ?? null } } } },
        { provide: PsychologyService, useValue: {
          listPsychStaffPublic: () => of(staffList), getPsychConsent: () => of({ text: 'Тестовий текст згоди', version: 3 }),
          listPsychFreeSlots: slots, createPsychBooking: created, reschedulePsychBooking: rescheduled, listMyPsychGroups: groups, listMyPsychMaterials: () => of([]) } }],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(CareBooking);
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r)); fixture.detectChanges(); await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (sel: string) => { (el.querySelector(sel) as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click, navigate };
  }

  it('показує, що керівник і HR запису не бачать, і не містить слова «психолог» у службових підписах кроків', async () => {
    const { el } = await setup();
    expect(el.querySelector('[data-test="privacy-note"]')?.textContent).toContain('Керівник і HR не бачать вашого запису');
    expect(el.querySelector('[data-test="step-staff"] h2')?.textContent).not.toMatch(/психолог/i);
  });

  it('крок за кроком: спеціаліст → формат → слот; без згоди підтвердити не можна, зі згодою — запис із версією згоди', async () => {
    const { el, click, fixture, navigate } = await setup();
    await click('[data-test="staff-option"]');
    await click('[data-test="format-option"]'); // online
    expect(slots).toHaveBeenCalledWith(expect.objectContaining({ staffId: 's1', format: 'online' }));
    await click('[data-test="slot-option"]');
    const confirm = el.querySelector('[data-test="confirm"]') as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);
    const request = el.querySelector('[data-test="request"]') as HTMLTextAreaElement;
    request.value = 'Тестовий запит'; request.dispatchEvent(new Event('input'));
    await click('[data-test="consent-check"]');
    expect(el.querySelector('[data-test="consent-text"]')?.textContent).toContain('Тестовий текст згоди');
    expect((el.querySelector('[data-test="confirm"]') as HTMLButtonElement).disabled).toBe(false);
    await click('[data-test="confirm"]');
    await fixture.whenStable();
    expect(created).toHaveBeenCalledWith({ body: { slotId: 'sl1', format: 'online', request: 'Тестовий запит', consentVersion: 3 } });
    expect(navigate).toHaveBeenCalledWith(['/care/bookings']);
  });

  it('перенесення (?reschedule): без згоди й опису, викликає reschedule', async () => {
    const { el, click } = await setup({ reschedule: 'b1' });
    await click('[data-test="staff-option"]');
    await click('[data-test="format-option"]');
    await click('[data-test="slot-option"]');
    expect(el.querySelector('[data-test="step-consent"]')).toBeNull();
    await click('[data-test="confirm"]');
    expect(rescheduled).toHaveBeenCalledWith({ id: 'b1', body: { slotId: 'sl1' } });
    expect(created).not.toHaveBeenCalled();
  });
  it('кнопка «Заходи» — лише коли самозапис на заходи доступний', async () => {
    const on = await setup();
    expect(on.el.querySelector('[data-test="to-groups"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const off = await setup({}, () => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(off.el.querySelector('[data-test="to-groups"]')).toBeNull();
  });

  it('порожній стан: «найближчий час в інших» показує слоти лише інших фахівців у тому ж форматі, без автоперемикання', async () => {
    staffList = [staff, staff2];
    slots.mockImplementation(((p: { staffId?: string }) => of(p.staffId === 's1' ? [] : [slot, slot2])) as never);
    const { el, click, fixture } = await setup();
    await click('[data-test="staff-option"]');
    await click('[data-test="format-option"]'); // online
    expect(el.querySelector('[data-test="no-slots"]')).not.toBeNull();
    await click('[data-test="show-others"]');
    expect(slots).toHaveBeenLastCalledWith(expect.objectContaining({ format: 'online' }));
    const rows = el.querySelectorAll('[data-test="other-slot"]');
    expect(rows.length).toBe(1);
    expect(el.querySelector('[data-test="others"]')?.textContent).toContain('Друга Спеціалістка');
    expect(el.querySelector('[data-test="others"]')?.textContent).not.toContain('Тестова Спеціалістка');
    expect(created).not.toHaveBeenCalled();
    expect((el.querySelector('[data-test="staff-option"]') as HTMLInputElement).checked).toBe(true);
    slots.mockImplementation(((p: { staffId?: string }) => of(p.staffId === 's2' ? [slot2] : [])) as never);
    await click('[data-test="other-slot"]');
    expect(el.querySelector('[data-test="step-request"]')).not.toBeNull();
    expect(el.querySelector('[data-test="step-consent"]')).not.toBeNull();
    await click('[data-test="consent-check"]');
    await click('[data-test="confirm"]');
    await fixture.whenStable();
    expect(created).toHaveBeenCalledWith(expect.objectContaining({ body: expect.objectContaining({ slotId: 'sl2', format: 'online', consentVersion: 3 }) }));
  });

  it('біля спеціаліста показано найближчий вільний час', async () => {
    staffList = [staff, staff2];
    slots.mockImplementation((() => of([slot, slot2])) as never);
    const { el } = await setup();
    expect(el.querySelectorAll('[data-test="nearest-hint"]').length).toBe(2);
    slots.mockImplementation((() => of([slot])) as never);
    staffList = [staff];
  });
});
