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
  async function setup(list: () => unknown = () => of(bookings)) {
    cancel.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { listMyPsychBookings: list, cancelMyPsychBooking: cancel, listMyPsychGroupFeedback: () => of([]) } }],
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

  it('скасування — через підтвердження; перенесення веде на вибір слота з ?reschedule', async () => {
    const { fixture, el, navigate } = await setup();
    (el.querySelector('[data-test="reschedule"]') as HTMLElement).click();
    expect(navigate).toHaveBeenCalledWith(['/care'], { queryParams: { reschedule: 'b1' } });
    (el.querySelector('[data-test="cancel"]') as HTMLElement).click();
    fixture.detectChanges();
    (el.querySelector('[data-test="cancel-confirm"]') as HTMLElement).click();
    expect(cancel).toHaveBeenCalledWith({ id: 'b1' });
  });

  it('503 від сервісу — зрозуміле повідомлення замість порожнього списку', async () => {
    const { el } = await setup(() => throwError(() => new HttpErrorResponse({ status: 503, error: { code: 'psych_unavailable' } })));
    expect(el.querySelector('[data-test="psych-unavailable"]')).not.toBeNull();
    expect(el.textContent).toContain('тимчасово недоступна');
  });
});
