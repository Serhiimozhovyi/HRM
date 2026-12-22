import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MyBookings } from './my-bookings';

const base = { format: 'online', meetingLink: null, request: null, rescheduledFromId: null, staffId: 's1', staffName: 'Тестова Спеціалістка', staffOffice: null };
const bookings = [
  { ...base, id: 'b1', startsAt: '2026-12-15T08:00:00Z', status: 'booked', canChange: true, meetingLink: 'https://meet.example.test/x' },
  { ...base, id: 'b2', startsAt: '2026-12-10T08:00:00Z', status: 'booked', canChange: false },
  { ...base, id: 'b3', startsAt: '2026-12-01T08:00:00Z', status: 'cancelled_by_client', canChange: false },
];

describe('MyBookings', () => {
  const cancel = vi.fn(() => of(undefined));
  const calendar = vi.fn(() => of(new Blob(['ics'])));
  const accept = vi.fn(() => of({}));
  async function setup(list: () => unknown = () => of(bookings), groups: () => unknown = () => of([])) {
    cancel.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { listMyPsychBookings: list, cancelMyPsychBooking: cancel, getMyPsychBookingCalendar: calendar, getMyPsychGroupCalendar: calendar, listMyPsychGroups: groups, acceptMyPsychGroupOffer: accept, listMyPsychGroupFeedback: () => of([]) } }],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(MyBookings);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement, navigate };
  }

  it('дії лише для записів, які ще можна змінити; пізніше — підказка звернутися до спеціаліста', async () => {
    const { el } = await setup();
    const rows = el.querySelectorAll('[data-test="booking"]');
    expect(rows.length).toBe(3);
    expect(rows[0].querySelector('[data-test="cancel"]')).not.toBeNull();
    expect(rows[0].querySelector('[data-test="meeting-link"]')?.getAttribute('href')).toBe('https://meet.example.test/x');
    expect(rows[1].querySelector('[data-test="cancel"]')).toBeNull();
    expect(rows[1].querySelector('[data-test="too-late"]')).not.toBeNull();
    expect(rows[2].querySelector('[data-test="cancel"]')).toBeNull();
  });

  it('«Додати в календар» — лише для чинного запису; файл має нейтральну назву', async () => {
    const { el } = await setup();
    const rows = el.querySelectorAll('[data-test="booking"]');
    expect(rows[1].querySelector('[data-test="ics"]')).not.toBeNull();
    expect(rows[2].querySelector('[data-test="ics"]')).toBeNull();
    let name = '';
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { name = this.download; });
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    (rows[0].querySelector('[data-test="ics"]') as HTMLElement).click();
    expect(calendar).toHaveBeenCalledWith({ id: 'b1' });
    expect(name).toBe('zustrich.ics');
    click.mockRestore();
  });

  it('скасування — через підтвердження; перенесення веде на вибір слота з ?reschedule', async () => {
    const { fixture, el, navigate } = await setup();
    (el.querySelector('[data-test="reschedule"]') as HTMLElement).click();
    expect(navigate).toHaveBeenCalledWith(['/care'], { queryParams: { reschedule: 'b1' } });
    (el.querySelector('[data-test="cancel"]') as HTMLElement).click();
    fixture.detectChanges();
    (el.querySelector('[data-test="cancel-confirm"]') as HTMLElement).click();
    expect(cancel).toHaveBeenCalledWith({ id: 'b1' });
  });

  it('заходи з власною участю — окремим розділом; анонси без участі не показуються', async () => {
    const g = { kind: 'training', title: 'Тестовий захід', endsAt: '2026-12-20T10:00:00Z', format: 'online', location: null, capacity: 10, freeSeats: 5,
      registrationClosesAt: null, status: 'announced', description: null, meetingLink: null, canRegister: false, canCancel: true };
    const { el } = await setup(() => of(bookings), () => of([
      { ...g, id: 'g1', startsAt: '2026-12-20T08:00:00Z', myStatus: 'registered', meetingLink: 'https://meet.example.test/g' },
      { ...g, id: 'g2', startsAt: '2026-12-21T08:00:00Z', myStatus: null, canRegister: true },
    ]));
    expect(el.querySelector('[data-test="groups-section"]')).not.toBeNull();
    expect(el.querySelectorAll('[data-test="my-group"]').length).toBe(1);
    expect(el.querySelector('[data-test="group-link"]')?.getAttribute('href')).toBe('https://meet.example.test/g');
  });

  it('лист очікування — позиція в черзі; пропозиція — «Прийняти місце» зі строком', async () => {
    const g = { kind: 'training', title: 'Тестовий захід', endsAt: '2026-12-20T10:00:00Z', format: 'online', location: null, capacity: 1, freeSeats: 0,
      registrationClosesAt: null, status: 'announced', description: null, meetingLink: null, canRegister: false, canCancel: true };
    const { el, fixture } = await setup(() => of([]), () => of([
      { ...g, id: 'g1', startsAt: '2026-12-20T08:00:00Z', myStatus: 'waitlisted', waitlistPosition: 3 },
      { ...g, id: 'g2', startsAt: '2026-12-21T08:00:00Z', myStatus: 'offered', offerExpiresAt: '2026-12-19T08:00:00Z', canAcceptOffer: true },
    ]));
    const rows = el.querySelectorAll('[data-test="my-group"]');
    expect(rows[0].querySelector('[data-test="group-position"]')?.textContent).toContain('3');
    expect(rows[0].querySelector('[data-test="group-accept"]')).toBeNull();
    expect(rows[1].querySelector('[data-test="group-offer-until"]')?.textContent).toContain('19.12.2026');
    (rows[1].querySelector('[data-test="group-accept"]') as HTMLElement).click();
    fixture.detectChanges();
    expect(accept).toHaveBeenCalledWith({ id: 'g2' });
  });

  it('вимкнений самозапис на заходи (404) — розділу заходів немає', async () => {
    const { el } = await setup(() => of(bookings), () => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(el.querySelector('[data-test="groups-section"]')).toBeNull();
    expect(el.querySelectorAll('[data-test="booking"]').length).toBe(3);
  });

  it('503 від сервісу — зрозуміле повідомлення замість порожнього списку', async () => {
    const { el } = await setup(() => throwError(() => new HttpErrorResponse({ status: 503, error: { code: 'psych_unavailable' } })));
    expect(el.querySelector('[data-test="psych-unavailable"]')).not.toBeNull();
    expect(el.textContent).toContain('тимчасово недоступна');
  });
});
