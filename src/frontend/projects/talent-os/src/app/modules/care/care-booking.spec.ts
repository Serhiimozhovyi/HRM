import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { CareBooking } from './care-booking';

const staff = { id: 's1', name: 'Тестова Спеціалістка', formats: ['online', 'phone'], about: null, officeLocation: null };
const slot = { id: 'sl1', staffId: 's1', staffName: staff.name, startsAt: '2026-12-15T08:00:00Z', endsAt: '2026-12-15T08:50:00Z', formats: ['online'] };

describe('CareBooking', () => {
  const created = vi.fn(() => of({ id: 'b1' }));
  const rescheduled = vi.fn(() => of({ id: 'b2' }));
  const slots = vi.fn(() => of([slot]));

  async function setup(query: Record<string, string> = {}, groups: () => unknown = () => of([])) {
    created.mockClear(); rescheduled.mockClear(); slots.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } },
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: { get: (k: string) => query[k] ?? null } } } },
        { provide: PsychologyService, useValue: {
          listPsychStaffPublic: () => of([staff]), getPsychConsent: () => of({ text: 'Тестовий текст згоди', version: 3 }),
          listPsychFreeSlots: slots, createPsychBooking: created, reschedulePsychBooking: rescheduled, listMyPsychGroups: groups } }],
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
});
