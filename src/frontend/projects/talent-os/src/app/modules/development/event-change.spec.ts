import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventDto, LearningMyEventDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { EventChange, EventChangeForm } from './event-change';
import { MyTrainingEvent } from './my-event';

const event: LearningEventDto = {
  id: 'e1', courseId: 'c1', courseTitle: 'Вигадана охорона праці', title: 'Група 1', startsAt: '2026-12-29T07:00:00Z', endsAt: '2026-12-29T11:00:00Z', durationHours: 4,
  location: 'Клас', onlineLinkText: null, responsiblePersonId: 'p0', responsibleName: 'Вигаданий Тренер', capacity: 3, participantsCount: 2, freeSeats: 1, status: 'planned',
  cancelReason: null, datesLocked: true, manageable: true, actualDate: null, actualDurationHours: null, attendedCount: 0, canRecordFact: true, rescheduleCount: 0, enterpriseId: 'ent1', enterpriseName: 'Вигадане підприємство', version: 7,
};
const type = (el: HTMLElement, sel: string, value: string) => {
  const input = el.querySelector<HTMLInputElement>(sel)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
};

describe('ТЗ 8: перенесення, скасування й захід відповідального', () => {
  const api = { cancelTrainingEvent: vi.fn(), rescheduleTrainingEvent: vi.fn(), getMyTrainingEvent: vi.fn() };
  beforeEach(() => Object.values(api).forEach((f) => f.mockReset()));

  async function providers() {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth([]), { provide: DevelopmentService, useValue: api }],
    });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
  }
  async function form(mode: EventChange) {
    await providers();
    const fixture = TestBed.createComponent(EventChangeForm);
    fixture.componentRef.setInput('event', event);
    fixture.componentRef.setInput('mode', mode);
    const done = vi.fn();
    fixture.componentInstance.done.subscribe(done);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const button = () => el.querySelector<HTMLButtonElement>('[data-test="evc-submit"]')!;
    const stale = vi.fn();
    fixture.componentInstance.stale.subscribe(stale);
    return { el, done, stale, button, stable: () => fixture.whenStable(), refresh: (e: LearningEventDto) => { fixture.componentRef.setInput('event', e); return fixture.whenStable(); } };
  }
  async function page() {
    await providers();
    const fixture = TestBed.createComponent(MyTrainingEvent);
    const open = async (id: string) => { fixture.componentRef.setInput('id', id); await fixture.whenStable(); };
    await open('e1');
    return { el: fixture.nativeElement as HTMLElement, open };
  }

  it('скасування вимагає причини й надсилає версію', async () => {
    api.cancelTrainingEvent.mockReturnValue(of({ ...event, status: 'cancelled' }));
    const f = await form('cancel');
    expect(f.button().disabled).toBe(true);
    type(f.el, '[data-test="evc-reason"]', '  Вигадана причина ');
    await f.stable();
    f.button().click();
    expect(api.cancelTrainingEvent).toHaveBeenCalledWith({ id: 'e1', body: { reason: 'Вигадана причина', version: 7 } });
    expect(f.done).toHaveBeenCalledOnce();
  });

  it('перенесення показує київський час і передає UTC; кінець раніше за початок не надсилається', async () => {
    api.rescheduleTrainingEvent.mockReturnValue(of(event));
    const f = await form('reschedule');
    expect(f.el.querySelector<HTMLInputElement>('[data-test="evc-from"] input')!.value).toBe('09:00');
    type(f.el, '[data-test="evc-to"] input', '08:00');
    await f.stable();
    expect(f.button().disabled).toBe(true);
    type(f.el, '[data-test="evc-day"] input', '30.12.2026');
    type(f.el, '[data-test="evc-to"] input', '12:00');
    await f.stable();
    f.button().click();
    expect(api.rescheduleTrainingEvent).toHaveBeenCalledWith({ id: 'e1', body: {
      startsAt: '2026-12-30T07:00:00.000Z', endsAt: '2026-12-30T10:00:00.000Z', durationHours: null, reason: null, version: 7 } });
  });

  it('фонове оновлення картки не затирає введеного, а розбіжність версій просить перечитати захід', async () => {
    api.rescheduleTrainingEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const f = await form('reschedule');
    type(f.el, '[data-test="evc-to"] input', '15:00');
    await f.refresh({ ...event, version: 8 });
    expect(f.el.querySelector<HTMLInputElement>('[data-test="evc-to"] input')!.value).toBe('15:00');
    f.button().click();
    expect(api.rescheduleTrainingEvent.mock.calls[0][0].body.version).toBe(8);
    expect(f.stale).toHaveBeenCalledOnce();
    expect(f.done).not.toHaveBeenCalled();
  });

  it('відповідальний першими бачить людей, яких HRM не сповістить', async () => {
    const person = (personId: string, fullName: string, hasAccount: boolean, working = true, hasTelegram = false) => ({ personId, fullName, departmentName: null, positionName: null, hasAccount, working, hasTelegram });
    const data: LearningMyEventDto = { event, withoutAccount: 1, participants: [person('p3', 'Вигаданий Телеграмний', false, true, true), person('p0', 'Вигаданий Звільнений', false, false), person('p1', 'Вигаданий Перший', true), person('p2', 'Вигаданий Другий', false)] };
    api.getMyTrainingEvent.mockReturnValue(of(data));
    const { el, open } = await page();
    expect(el.querySelector('[data-test="my-warn"]')).not.toBeNull();
    expect(el.querySelector('[data-test="my-person"]')?.textContent).toContain('Вигаданий Другий');
    expect(el.querySelector('[data-test="my-when"]')?.textContent).toContain('29.12.2026, 09:00–13:00');
    expect(el.textContent).toContain('Не працює');
    expect([...el.querySelectorAll('[data-test="my-person"]')].find((r) => r.textContent.includes('Телеграмний'))!.textContent).toContain('у Telegram за день і за годину');
    // Перехід на інший захід тією ж сторінкою перечитує дані.
    await open('e2');
    expect(api.getMyTrainingEvent).toHaveBeenLastCalledWith({ id: 'e2' });
  });

  it('чужий захід — пояснення замість порожньої сторінки', async () => {
    api.getMyTrainingEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    expect((await page()).el.querySelector('[data-test="my-missing"]')).not.toBeNull();
  });
});
