import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventDto, LearningMyEventDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { EventChange, EventChangeForm } from './event-change';
import { MyTrainingEvent } from './my-event';

const event: LearningEventDto = {
  id: 'e1', courseId: 'c1', courseTitle: 'Вигадана охорона праці', title: 'Група 1', startsAt: '2026-12-29T07:00:00Z', endsAt: '2026-12-29T11:00:00Z', durationHours: 4,
  location: 'Клас', onlineLinkText: null, responsiblePersonId: 'p0', responsibleName: 'Вигаданий Тренер', capacity: 3, participantsCount: 2, freeSeats: 1, status: 'planned',
  cancelReason: null, rescheduleCount: 0, enterpriseId: 'ent1', enterpriseName: 'Вигадане підприємство', version: 7,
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
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth([]), { provide: DevelopmentService, useValue: api },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'e1' }) } } }],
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
    return { el, done, button, stable: () => fixture.whenStable() };
  }
  async function page() {
    await providers();
    const fixture = TestBed.createComponent(MyTrainingEvent);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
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
    expect(f.el.querySelector<HTMLInputElement>('[data-test="evc-from"]')!.value).toBe('09:00');
    type(f.el, '[data-test="evc-to"]', '08:00');
    await f.stable();
    expect(f.button().disabled).toBe(true);
    type(f.el, '[data-test="evc-day"]', '2026-12-30');
    type(f.el, '[data-test="evc-to"]', '12:00');
    await f.stable();
    f.button().click();
    expect(api.rescheduleTrainingEvent).toHaveBeenCalledWith({ id: 'e1', body: {
      startsAt: '2026-12-30T07:00:00.000Z', endsAt: '2026-12-30T10:00:00.000Z', durationHours: null, reason: null, version: 7 } });
  });

  it('відповідальний першими бачить людей, яких HRM не сповістить', async () => {
    const person = (personId: string, fullName: string, hasAccount: boolean) => ({ personId, fullName, departmentName: null, positionName: null, hasAccount });
    const data: LearningMyEventDto = { event, withoutAccount: 1, participants: [person('p1', 'Вигаданий Перший', true), person('p2', 'Вигаданий Другий', false)] };
    api.getMyTrainingEvent.mockReturnValue(of(data));
    const el = await page();
    expect(el.querySelector('[data-test="my-warn"]')).not.toBeNull();
    expect(el.querySelector('[data-test="my-person"]')?.textContent).toContain('Вигаданий Другий');
    expect(el.querySelector('[data-test="my-when"]')?.textContent).toContain('29.12.2026, 09:00–13:00');
  });

  it('чужий захід — пояснення замість порожньої сторінки', async () => {
    api.getMyTrainingEvent.mockReturnValue(throwError(() => ({ status: 404 })));
    expect((await page()).querySelector('[data-test="my-missing"]')).not.toBeNull();
  });
});
