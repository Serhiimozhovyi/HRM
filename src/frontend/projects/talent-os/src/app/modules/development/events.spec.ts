import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { monthGrid, TrainingEvents, weekOf } from './events';
import { kyivDay, kyivIso } from './kyiv-time';

const today = kyivDay(new Date().toISOString());
const at = (time: string) => kyivIso(today, time);
const ev = (over: Partial<LearningEventDto> = {}): LearningEventDto => ({
  id: 'e1', courseId: 'c1', courseTitle: 'Вигадана охорона праці', title: 'Група 1', startsAt: at('09:00'), endsAt: at('13:00'), durationHours: 4, location: 'Клас',
  onlineLinkText: null, responsiblePersonId: 'p0', responsibleName: 'Вигаданий Тренер', capacity: 3, participantsCount: 1, freeSeats: 2, status: 'planned',
  cancelReason: null, datesLocked: true, manageable: true, actualDate: null, actualDurationHours: null, attendedCount: 0, canRecordFact: true,
  rescheduleCount: 0, enterpriseId: 'ent1', enterpriseName: 'Вигадане підприємство', version: 7, ...over,
});

describe('ТЗ 8: заходи обов\'язкового навчання', () => {
  const api = {
    listTrainingEvents: vi.fn(), getTrainingEvent: vi.fn(), getTrainingEventFill: vi.fn(), listTrainingEventParticipants: vi.fn(), listTrainingEventDepartments: vi.fn(),
    addTrainingEventParticipants: vi.fn(), removeTrainingEventParticipant: vi.fn(), createTrainingEvent: vi.fn(), updateTrainingEvent: vi.fn(), listTrainingTypes: vi.fn(),
    searchTrainingEventPeople: vi.fn(), listNeedCalcs: vi.fn(),
  };

  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
    api.getTrainingEvent.mockReturnValue(of(ev()));
    api.getTrainingEventFill.mockReturnValue(of({ eventId: 'e1', capacity: 3, participantsCount: 2, freeSeats: 1, otherCount: 1,
      rows: [{ departmentId: 'd1', departmentName: 'Вигаданий цех', enterpriseName: 'Вигадане підприємство', count: 1 }] }));
    api.listTrainingEventParticipants.mockReturnValue(of({ items: [{ personId: 'p1', fullName: 'Вигаданий Учасник', departmentName: 'Вигаданий цех', positionName: null,
      addedAt: '2026-12-14T10:00:00Z', addedByMe: true, removable: true, planned: true, attended: null }], nextCursor: null }));
    api.listTrainingEventDepartments.mockReturnValue(of([{ id: 'd1', parentId: null, name: 'Вигаданий цех', depth: 0, enterpriseName: null },
      { id: 'd2', parentId: 'd1', name: 'Вигадана дільниця', depth: 1, enterpriseName: null }]));
    api.listNeedCalcs.mockReturnValue(of({ items: [] }));
    api.listTrainingTypes.mockReturnValue(of({ items: [], nextCursor: null, mandatoryCount: 0 }));
  });
  afterEach(() => vi.restoreAllMocks());

  async function mount(permissions: string[]) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(permissions), { provide: DevelopmentService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const fixture = TestBed.createComponent(TrainingEvents);
    await fixture.whenStable();
    return { el: fixture.nativeElement as HTMLElement, stable: () => fixture.whenStable() };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);
  const $$ = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll<HTMLElement>(sel));

  it('сітка місяця починається з понеділка, київський час переводиться в UTC з урахуванням літнього часу', () => {
    const grid = monthGrid(2026, 12);
    expect(grid[0].slice(0, 2)).toEqual(['2026-11-30', '2026-12-01'].map((d) => (d.startsWith('2026-12') ? d : null)));
    expect(grid.flat().filter(Boolean)).toHaveLength(31);
    expect(kyivIso('2026-12-14', '09:00')).toBe('2026-12-14T07:00:00.000Z');
    expect(kyivIso('2026-07-14', '09:00')).toBe('2026-07-14T06:00:00.000Z');
  });

  it('показує захід у клітинці дня з наповненням, кнопку створення — лише адміністратору', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev()], truncated: false }));
    const { el } = await mount(['development.events.read']);
    expect(api.listTrainingEvents).toHaveBeenCalledWith(expect.objectContaining({ from: `${today.slice(0, 7)}-01` }));
    expect($(el, '[data-test="ev-chip"]')?.textContent).toContain('Група 1 · 1/3');
    expect($(el, '[data-test="ev-create"]')).toBeNull();
  });

  it('порожній місяць пояснює, що робити; вимкнений тогл — пояснення', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [], truncated: false }));
    const a = await mount(['development.events.manage', 'development.events.read']);
    expect($(a.el, '[data-test="ev-empty"]')?.textContent).toContain('Створіть захід');
    TestBed.resetTestingModule();
    api.listTrainingEvents.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const b = await mount(['development.events.read']);
    expect($(b.el, '[data-test="ev-off"]')).not.toBeNull();
  });

  it('керівник бачить наповнення з «іншими» й записує обрані підрозділи свого піддерева', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev()], truncated: false }));
    api.addTrainingEventParticipants.mockReturnValue(of({ added: 2, skippedExisting: 0, skippedInactive: 0, freeSeats: 0 }));
    const { el, stable } = await mount(['development.events.read', 'development.events.fact']);
    $(el, '[data-test="ev-chip"]')!.click();
    await stable();
    expect($(el, '[data-test="ev-fill-total"]')?.textContent).toContain('2 з 3');
    expect($(el, '[data-test="ev-fill-other"]')).not.toBeNull();
    expect($(el, '[data-test="ev-add-need"]')).toBeNull();
    expect(api.listNeedCalcs).not.toHaveBeenCalled();
    const deps = $$(el, '[data-test="ev-dep"]');
    expect(deps).toHaveLength(2);
    deps[1].click();
    await stable();
    $(el, '[data-test="ev-add"]')!.click();
    await stable();
    expect(api.addTrainingEventParticipants).toHaveBeenCalledWith({ id: 'e1', body: { departmentIds: ['d2'], positionIds: null, personIds: [], fromNeed: null, allowOver: false } }, expect.anything());
  });

  it('адміністратор записує з потреби року за курсом заходу', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev()], truncated: false }));
    api.listNeedCalcs.mockReturnValue(of({ items: [{ id: 'k1', year: Number(today.slice(0, 4)), courseId: null, status: 'done', requestedAt: '', calculatedAt: '', failReason: null }] }));
    api.addTrainingEventParticipants.mockReturnValue(of({ added: 1, skippedExisting: 1, skippedInactive: 0, freeSeats: 0 }));
    const { el, stable } = await mount(['development.events.read', 'development.events.manage']);
    $(el, '[data-test="ev-chip"]')!.click();
    await stable();
    $(el, '[data-test="ev-add-need"]')!.click();
    await stable();
    expect(api.addTrainingEventParticipants).toHaveBeenCalledWith({ id: 'e1', body: { departmentIds: null, positionIds: null, personIds: null, fromNeed: { calcId: 'k1', enterpriseId: 'ent1' }, allowOver: false } }, expect.anything());
  });

  it('немає вільних місць — запис не пропонується', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev({ freeSeats: 0, participantsCount: 3 })], truncated: false }));
    api.getTrainingEvent.mockReturnValue(of(ev({ freeSeats: 0, participantsCount: 3 })));
    const { el, stable } = await mount(['development.events.read', 'development.events.fact']);
    $(el, '[data-test="ev-chip"]')!.click();
    await stable();
    expect($(el, '[data-test="ev-no-seats"]')).not.toBeNull();
    expect($(el, '[data-test="ev-add"]')).toBeNull();
  });

  it('створення: без відповідального кнопка неактивна; після вибору — запит з київським часом', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [], truncated: false }));
    api.listTrainingTypes.mockReturnValue(of({ items: [{ courseId: 'c1', title: 'Вигадана охорона праці' }], nextCursor: null, mandatoryCount: 1 }));
    api.searchTrainingEventPeople.mockReturnValue(of([{ personId: 'p9', fullName: 'Вигаданий Тренер', departmentName: 'Цех', positionName: null }]));
    api.createTrainingEvent.mockReturnValue(of(ev()));
    const { el, stable } = await mount(['development.events.read', 'development.events.manage']);
    $(el, '[data-test="ev-create"]')!.click();
    await stable();
    const course = $(el, '[data-test="ev-f-course"]') as HTMLSelectElement;
    course.value = 'c1';
    course.dispatchEvent(new Event('change'));
    await stable();
    expect(($(el, '[data-test="ev-save"]') as HTMLButtonElement).disabled).toBe(true);
    const who = $(el, '[data-test="ev-f-responsible"]') as HTMLInputElement;
    who.value = 'Виг';
    who.dispatchEvent(new Event('input'));
    await stable();
    $(el, '[data-test="ev-hit"]')!.click();
    await stable();
    $(el, '[data-test="ev-save"]')!.click();
    await stable();
    const body = api.createTrainingEvent.mock.calls[0][0].body;
    expect(body).toMatchObject({ courseId: 'c1', responsiblePersonId: 'p9', capacity: 20 });
    expect(kyivDay(body.startsAt)).toBe(today); // у показаному місяці є сьогодні — воно й пропонується
  });

  it('тиждень: сім днів від понеділка, запит лише за них; перегортання йде тижнями', async () => {
    expect(weekOf('2026-12-27')).toEqual(['2026-12-21', '2026-12-22', '2026-12-23', '2026-12-24', '2026-12-25', '2026-12-26', '2026-12-27']);
    expect(weekOf('2027-01-01')[0]).toBe('2026-12-28');
    api.listTrainingEvents.mockReturnValue(of({ items: [ev()], truncated: false }));
    const { el, stable } = await mount(['development.events.read']);
    $(el, '[data-test="ev-view-week"]')!.click();
    await stable();
    const days = weekOf(today);
    expect(api.listTrainingEvents).toHaveBeenLastCalledWith({ from: days[0], to: days[6] });
    expect($$(el, '[data-test="ev-calendar"] tbody tr')).toHaveLength(1);
    expect($(el, '[data-test="ev-chip"]')?.textContent).toContain('Записано 1 з 3');
    $(el, '[data-test="ev-next"]')!.click();
    await stable();
    const from = api.listTrainingEvents.mock.lastCall![0].from as string;
    expect(Date.parse(from) - Date.parse(days[0])).toBe(7 * 86_400_000);
    $(el, '[data-test="ev-today"]')!.click();
    await stable();
    expect(api.listTrainingEvents).toHaveBeenLastCalledWith({ from: days[0], to: days[6] });
  });

  it('фільтри виду й підприємства звужують календар; якщо збігів немає — скидання одним натисканням', async () => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev(), ev({ id: 'e2', courseId: 'c2', courseTitle: 'Інший вид', title: 'Група 2', enterpriseId: 'ent2', enterpriseName: 'Друге' })], truncated: false }));
    const { el, stable } = await mount(['development.events.read']);
    const pick = async (key: string, value: string) => {
      const s = $(el, `[data-test="ev-filter-${key}"]`) as HTMLSelectElement;
      s.value = value;
      s.dispatchEvent(new Event('change'));
      await stable();
    };
    expect($$(el, '[data-test="ev-chip"]')).toHaveLength(2);
    await pick('course', 'c2');
    expect($$(el, '[data-test="ev-chip"]').map((c) => c.textContent)).toEqual([expect.stringContaining('Група 2')]);
    await pick('enterprise', 'ent1');
    $(el, '[data-test="ev-reset"]')!.click();
    await stable();
    expect($$(el, '[data-test="ev-chip"]')).toHaveLength(2);
  });

  it.each([['development.events.manage', true], ['development.events.fact', false]] as const)('понад місткість (%s): окреме підтвердження — %s', async (perm, asks) => {
    api.listTrainingEvents.mockReturnValue(of({ items: [ev()], truncated: false }));
    api.addTrainingEventParticipants
      .mockImplementationOnce(() => throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'capacity_exceeded', title: 'Вільних місць 0' } })))
      .mockReturnValue(of({ added: 1, skippedExisting: 0, skippedInactive: 0, freeSeats: 0 }));
    const { el, stable } = await mount([perm, 'development.events.read']);
    $(el, '[data-test="ev-chip"]')!.click();
    await stable();
    $(document.body, '[data-test="ev-dep"]')!.click();
    await stable();
    $(document.body, '[data-test="ev-add"]')!.click();
    await stable();
    const confirm = $(document.body, '[data-test="ev-over-confirm"]');
    expect(!!confirm).toBe(asks);
    confirm?.click();
    await stable();
    expect(api.addTrainingEventParticipants.mock.calls.map((c) => c[0].body.allowOver)).toEqual(asks ? [false, true] : [false]);
  });
});
