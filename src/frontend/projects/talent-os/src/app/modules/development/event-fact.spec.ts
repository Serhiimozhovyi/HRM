import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventFactDto } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { BriefingsPage } from './briefings';
import { EventFact } from './event-fact';

const person = (personId: string, attended: boolean | null = null, planned = true) => ({ personId, fullName: `Вигадана ${personId}`, departmentName: 'Цех', positionName: null, planned, attended });
const fact = (over: Partial<LearningEventFactDto> = {}, status = 'in_progress'): LearningEventFactDto => ({
  event: { id: 'e1', courseId: 'c1', courseTitle: 'Вигаданий курс', title: null, startsAt: '2026-12-01T07:00:00Z', endsAt: '2026-12-01T11:00:00Z', durationHours: 4, location: null,
    onlineLinkText: null, responsiblePersonId: 'p0', responsibleName: 'Вигаданий Тренер', capacity: 5, participantsCount: 2, freeSeats: 3, status, cancelReason: null, datesLocked: true,
    manageable: false, actualDate: null, actualDurationHours: null, attendedCount: 0, canRecordFact: true, rescheduleCount: 0, enterpriseId: 'x', enterpriseName: 'Вигадане', version: 7 },
  editable: true, editableUntil: null, participants: [person('p1'), person('p2')], ...over,
});

describe('ТЗ 8: факт заходу й інструктажі', () => {
  const api = {
    getTrainingEventFact: vi.fn(), recordTrainingEventFact: vi.fn(), withdrawTrainingEventFact: vi.fn(), searchTrainingFactPeople: vi.fn(),
    listBriefings: vi.fn(), getBriefingOptions: vi.fn(), listBriefingCandidates: vi.fn(), recordBriefing: vi.fn(), deleteBriefing: vi.fn(), listBriefingPeople: vi.fn(),
  };
  beforeEach(async () => {
    Object.values(api).forEach((f) => f.mockReset());
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.briefing.record']), { provide: DevelopmentService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
  });
  const $ = <T extends HTMLElement>(el: HTMLElement, sel: string) => el.querySelector<T>(`[data-test="${sel}"]`)!;
  const type = (input: HTMLInputElement, value: string) => { input.value = value; input.dispatchEvent(new Event('input')); };

  async function page() {
    const f = TestBed.createComponent(EventFact);
    f.componentRef.setInput('id', 'e1');
    await f.whenStable();
    return { el: f.nativeElement as HTMLElement, stable: () => f.whenStable() };
  }

  it('спершу присутні всі заплановані й планові дата та тривалість; зберігає зняття відмітки й незапланованого', async () => {
    api.getTrainingEventFact.mockReturnValue(of(fact()));
    api.searchTrainingFactPeople.mockReturnValue(of([{ personId: 'p9', fullName: 'Вигаданий Гість', departmentName: 'Цех', positionName: null }]));
    api.recordTrainingEventFact.mockReturnValue(of(fact({ editableUntil: '2027-01-31' }, 'done')));
    const { el, stable } = await page();
    const boxes = el.querySelectorAll<HTMLInputElement>('[data-test="fact-person"]');
    expect([...boxes].every((b) => b.checked)).toBe(true);
    boxes[0].click();
    type($(el, 'fact-search'), 'Гість');
    await stable();
    $(el, 'fact-hit').click();
    await stable();
    $(el, 'fact-save').click();
    expect(api.recordTrainingEventFact).toHaveBeenCalledWith({ id: 'e1', body: { actualDate: '2026-12-01', actualDurationHours: 4, attended: ['p2'], extra: ['p9'], version: 7 } });
    await stable();
    expect($(el, 'fact-until').textContent).toContain('31.01.2027');
  });

  it('захід ще не почався — нікого не позначено; вилучення факту — після підтвердження', async () => {
    const future = fact();
    future.event = { ...future.event, startsAt: '2099-01-10T07:00:00Z', endsAt: '2099-01-10T11:00:00Z' };
    api.getTrainingEventFact.mockReturnValue(of(future));
    const early = await page();
    expect([...early.el.querySelectorAll<HTMLInputElement>('[data-test="fact-person"]')].some((b) => b.checked)).toBe(false);
    api.getTrainingEventFact.mockReturnValue(of(fact({ editableUntil: '2027-01-31' }, 'done')));
    api.withdrawTrainingEventFact.mockReturnValue(of(fact()));
    const { el, stable } = await page();
    $(el, 'fact-withdraw').click();
    await stable();
    expect(api.withdrawTrainingEventFact).not.toHaveBeenCalled();
    $(el, 'fact-withdraw-confirm').click();
    expect(api.withdrawTrainingEventFact).toHaveBeenCalledWith({ id: 'e1', version: 7 });
  });

  it('після строку — лише перегляд; без права — пояснення', async () => {
    api.getTrainingEventFact.mockReturnValue(of(fact({ editable: false, editableUntil: '2026-11-30', participants: [person('p1', true), person('p2', false)] }, 'done')));
    const { el } = await page();
    expect($(el, 'fact-save')).toBeNull();
    expect($(el, 'fact-locked').textContent).toContain('30.11.2026');
    expect([...el.querySelectorAll<HTMLInputElement>('[data-test="fact-person"]')].map((b) => b.checked)).toEqual([true, false]);
    TestBed.inject(DevelopmentService);
    api.getTrainingEventFact.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const denied = await page();
    expect($(denied.el, 'fact-problem').textContent).toContain('поза вашою областю');
  });

  it('інструктаж: єдиний підрозділ обрано, працівники поіменно, кількістю — лише поза системою', async () => {
    api.listBriefings.mockReturnValue(of({ items: [], nextCursor: null }));
    api.getBriefingOptions.mockReturnValue(of({ departments: [{ id: 'd1', parentId: null, name: 'Вигаданий цех', depth: 0, enterpriseName: null }], courses: [] }));
    api.listBriefingCandidates.mockReturnValue(of([{ personId: 'p1', fullName: 'Вигаданий Перший', departmentName: 'Цех', positionName: null }]));
    api.recordBriefing.mockReturnValue(of({}));
    const f = TestBed.createComponent(BriefingsPage);
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    expect($(el, 'br-empty')).not.toBeNull();
    $(el, 'br-create').click();
    await f.whenStable();
    expect(api.listBriefingCandidates).toHaveBeenCalledWith({ departmentId: 'd1' });
    type($(el, 'br-f-topic'), 'Вигадана тема');
    await f.whenStable();
    expect($<HTMLButtonElement>(el, 'br-save').disabled).toBe(true);
    $(el, 'br-f-person').click();
    type($(el, 'br-f-outside'), '2');
    await f.whenStable();
    $(el, 'br-save').click();
    expect(api.recordBriefing).toHaveBeenCalledWith({ body: expect.objectContaining({ departmentId: 'd1', courseId: null, topic: 'Вигадана тема', durationHours: 0.5, personIds: ['p1'], outsideCount: 2 }) });
  });

  it('вилучення інструктажу — після підтвердження', async () => {
    api.listBriefings.mockReturnValue(of({ items: [{ id: 'b1', departmentId: 'd1', departmentName: 'Цех', courseId: null, courseTitle: null, topic: 'Вигадана тема', heldOn: '2026-12-10',
      durationHours: 1, participantsCount: 3, namedCount: 1, outsideCount: 2, deletable: true }], nextCursor: null }));
    api.deleteBriefing.mockReturnValue(of(undefined));
    const f = TestBed.createComponent(BriefingsPage);
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    $(el, 'br-remove').click();
    await f.whenStable();
    expect(api.deleteBriefing).not.toHaveBeenCalled();
    $(el, 'br-remove-confirm').click();
    expect(api.deleteBriefing).toHaveBeenCalledWith({ id: 'b1' });
  });
});
