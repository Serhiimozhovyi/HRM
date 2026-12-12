import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PsychDashboard } from './psych-dashboard';

describe('PsychDashboard', () => {
  it('показує розклад на сьогодні без імен: час, стан і формат', async () => {
    const dashboard = {
      todayBookings: 1, upcomingBookings: 2, draftConsultations: 0, freeSlots: 3, nextStartsAt: null,
      today: [
        { slotId: 's1', startsAt: '2026-12-10T08:00:00Z', endsAt: '2026-12-10T08:50:00Z', format: 'online', state: 'booked' },
        { slotId: 's2', startsAt: '2026-12-10T09:00:00Z', endsAt: '2026-12-10T09:50:00Z', format: 'online,phone', state: 'free' },
      ],
    };
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
        { provide: PsychologyService, useValue: { getPsychDashboard: () => of(dashboard) } }],
    });
    const fixture = TestBed.createComponent(PsychDashboard);
    fixture.detectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('[data-test="today-item"]');
    expect(items.length).toBe(2);
    expect(items[0].textContent).toContain('10:00');
    expect(items[0].textContent).toContain('Заплановано');
    expect(items[1].textContent).toContain('вільно');
  });

  it('плитки «Найближчі заходи» й «Без підсумку» з позначкою простроченого', async () => {
    const ev = (id: string, title: string, overdue: boolean) => ({ id, kind: 'training', title, startsAt: '2026-12-10T08:00:00Z', endsAt: '2026-12-10T09:00:00Z',
      format: 'online', capacity: null, taken: 0, status: 'announced', overdue });
    const dashboard = { todayBookings: 0, upcomingBookings: 0, draftConsultations: 0, freeSlots: 0, nextStartsAt: null, today: [],
      groups: { upcoming: [ev('a', 'Тестовий тренінг', false)], withoutSummary: [ev('b', 'Тестова лекція', true)], withoutSummaryCount: 3 } };
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
        { provide: PsychologyService, useValue: { getPsychDashboard: () => of(dashboard) } }],
    });
    const fixture = TestBed.createComponent(PsychDashboard);
    fixture.detectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-test="groups-upcoming-item"]')?.textContent).toContain('Тестовий тренінг');
    expect(el.querySelector('[data-test="groups-pending-count"]')?.textContent?.trim()).toBe('3');
    expect(el.querySelector('[data-test="groups-overdue"]')).not.toBeNull();
  });
});
