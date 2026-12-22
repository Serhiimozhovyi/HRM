import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PsychSchedule } from './psych-schedule';
import { addDays, kyivInstant, kyivToday, weekStart } from './psych-common';

describe('PsychSchedule', () => {
  const monday = weekStart(kyivToday());
  const at = (dayOffset: number, hm: string) => kyivInstant(addDays(monday, dayOffset), hm).toISOString();
  const items = [
    { slotId: 'sl1', startsAt: at(1, '10:00'), endsAt: at(1, '10:50'), formats: ['online'], slotStatus: 'open', booking: { id: 'b1', clientId: 'cl1', clientName: 'Тестовий Клієнт', consultationId: null, format: 'online', hasMeetingLink: false, status: 'booked' } },
    { slotId: 'sl2', startsAt: at(2, '11:00'), endsAt: at(2, '11:50'), formats: ['in_person'], slotStatus: 'open', booking: null },
  ];
  const cancel = vi.fn(() => of(undefined));
  const del = vi.fn(() => of(undefined));
  const noShow = vi.fn(() => of(undefined));
  const link = vi.fn(() => of(undefined));
  const create = vi.fn(() => of({ id: 'c9' }));
  const schedule = vi.fn(() => of({ staffId: 's1', items }));
  const readName = vi.fn();
  const moveSlots = vi.fn(() => of([{ id: 'n1', startsAt: '2030-01-10T08:00:00Z', endsAt: '2030-01-10T08:50:00Z' }]));
  const move = vi.fn((): unknown => of(undefined));

  async function setup() {
    [cancel, del, noShow, link, create, schedule].forEach((m) => m.mockClear());
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } },
        { provide: PsychologyService, useValue: { getPsychSchedule: schedule, listPsychTeam: () => of([{ id: 's1', name: 'Тестова Спеціалістка', kind: 'psychologist' }]),
          cancelPsychBookingByStaff: cancel, deletePsychSlot: del, markPsychBookingNoShow: noShow, setPsychMeetingLink: link, createPsychConsultation: create, readPsychClientName: readName, listPsychMoveSlots: moveSlots, movePsychBookingByStaff: move } }],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(PsychSchedule);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (sel: string, i = 0) => { (el.querySelectorAll(sel)[i] as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click, navigate };
  }

  it('тиждень із 7 колонок: записи без імені клієнта й вільні слоти; запит із межами тижня', async () => {
    const { el } = await setup();
    expect(el.querySelectorAll('.col').length).toBe(7);
    expect(el.querySelectorAll('[data-test="slot"]').length).toBe(2);
    expect(el.textContent).not.toContain('Тестовий Клієнт');
    expect(schedule).toHaveBeenCalledWith(expect.objectContaining({ from: kyivInstant(monday).toISOString(), to: kyivInstant(addDays(monday, 7)).toISOString() }));
  });

  it('запис: посилання, «не прийшов», скасування з підтвердженням, відкриття картки створює її із запису', async () => {
    const { el, click, fixture, navigate } = await setup();
    await click('[data-test="slot"]', 0);
    const input = el.querySelector('[data-test="meeting-link"]') as HTMLInputElement;
    input.value = 'https://meet.example.test/room'; input.dispatchEvent(new Event('input')); fixture.detectChanges();
    await click('[data-test="save-link"]');
    expect(link).toHaveBeenCalledWith({ id: 'b1', body: { link: 'https://meet.example.test/room' } });
    await click('[data-test="slot"]', 0);
    await click('[data-test="no-show"]');
    expect(noShow).toHaveBeenCalledWith({ id: 'b1' });
    await click('[data-test="slot"]', 0);
    await click('[data-test="cancel-booking"]');
    expect(cancel).not.toHaveBeenCalled();
    await click('[data-test="confirm-action"]');
    expect(cancel).toHaveBeenCalledWith({ id: 'b1' });
    await click('[data-test="slot"]', 0);
    await click('[data-test="open-card"]');
    expect(create).toHaveBeenCalledWith({ body: expect.objectContaining({ bookingId: 'b1' }) });
    expect(navigate).toHaveBeenCalledWith(['/psych/consultations', 'c9']);
  });

  it('перенесення: вільний час спеціаліста, без вибору кнопка неактивна; зайнятий час — список перечитано, успіх — розклад оновлено', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date(at(0, '08:00')) });
    try {
      const { el, click } = await setup();
      await click('[data-test="slot"]', 0);
      await click('[data-test="move-booking"]');
      expect(moveSlots).toHaveBeenCalledWith({ id: 'b1' });
      expect((el.querySelector('[data-test="move-save"]') as HTMLButtonElement).disabled).toBe(true);
      expect(el.querySelector('[data-test="drawer"]')!.textContent).not.toContain('Тестовий Клієнт');
      move.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'slot_taken' } })));
      await click('[data-test="move-slot"]');
      await click('[data-test="move-save"]');
      expect(moveSlots).toHaveBeenCalledTimes(2);
      schedule.mockClear();
      await click('[data-test="move-slot"]');
      await click('[data-test="move-save"]');
      expect(move).toHaveBeenLastCalledWith({ id: 'b1', body: { slotId: 'n1' } });
      expect(schedule).toHaveBeenCalled();
      expect(el.querySelector('[data-test="drawer"]')).toBeNull();
    } finally { vi.useRealTimers(); }
  });

  it('вільний слот видаляється після підтвердження; переходи тижнів перезапитують розклад', async () => {
    const { click } = await setup();
    await click('[data-test="slot"]', 1);
    await click('[data-test="delete-slot"]');
    await click('[data-test="confirm-action"]');
    expect(del).toHaveBeenCalledWith({ id: 'sl2' });
    schedule.mockClear();
    await click('[data-test="week-next"]');
    expect(schedule).toHaveBeenCalledWith(expect.objectContaining({ from: kyivInstant(addDays(monday, 7)).toISOString() }));
  });

  it('F-106/1: панель запису без імені й без запиту імені; «Показати ім\'я» — один виклик; закриття панелі забуває ім\'я', async () => {
    readName.mockReset().mockReturnValue(of({ fullName: 'Тестовий Клієнт', department: null, enterprise: null, position: null }));
    const { el, click } = await setup();
    await click('[data-test="slot"]', 0);
    expect(el.querySelector('[data-test="slot-panel"]')).not.toBeNull();
    expect(el.querySelector('[data-test="client-name"]')!.textContent).not.toContain('Тестовий Клієнт');
    expect(readName).not.toHaveBeenCalled();
    await click('[data-test="reveal-name"]');
    expect(readName).toHaveBeenCalledTimes(1);
    expect(readName.mock.calls[0][0]).toEqual({ id: 'cl1' });
    expect(el.querySelector('[data-test="client-name"]')!.textContent).toContain('Тестовий Клієнт');
    expect(el.querySelector('[data-test="reveal-name"]')).toBeNull();
    await click('[data-test="panel-close"]');
    expect(el.textContent).not.toContain('Тестовий Клієнт');
    await click('[data-test="slot"]', 0);
    expect(el.querySelector('[data-test="client-name"]')!.textContent).not.toContain('Тестовий Клієнт');
    expect(readName).toHaveBeenCalledTimes(1);
  });

  it.each([403, 503])('F-106/1: %s на запит імені — дані лишаються прихованими', async (status) => {
    readName.mockReset().mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
    const { el, click } = await setup();
    await click('[data-test="slot"]', 0);
    await click('[data-test="reveal-name"]');
    expect(el.textContent).not.toContain('Тестовий Клієнт');
    expect(el.querySelector('[data-test="reveal-failed"]')).not.toBeNull();
  });
});
