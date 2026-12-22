import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { EventRating } from './event-rating';
import { MyRatings } from './my-ratings';
import { TrainingRatings } from './training-ratings';

async function render<T>(component: new () => T, api: Record<string, unknown>, inputs: Record<string, unknown> = {}) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.learning.self', 'development.events.manage']), { provide: DevelopmentService, useValue: api }] });
  const fixture = TestBed.createComponent(component);
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement };
}
const $ = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-test="${id}"]`);
const text = (e: Element | null) => (e?.textContent ?? '').replace(/\s+/g, ' ').trim();
const status = (s: number) => throwError(() => new HttpErrorResponse({ status: s }));
const mine = { eventId: 'e1', courseTitle: 'Охорона праці', title: null, heldOn: '2026-12-20', rateUntil: '2027-01-20', stars: null, comment: null };

describe('Оцінка навчання', () => {
  it('без оцінки зберегти не можна; збережена оцінка з\'являється в рядку', async () => {
    const rateTrainingEvent = vi.fn(() => of({ ...mine, stars: 4, comment: 'Корисно' }));
    const { el, fixture } = await render(MyRatings, { listMyTrainingRatings: () => of([mine]), rateTrainingEvent });
    $(el, 'rate-open')!.click();
    await fixture.whenStable();
    expect(($(el, 'rate-save') as HTMLButtonElement).disabled).toBe(true);
    $(el, 'star-4')!.click();
    const area = $(el, 'rate-comment') as HTMLTextAreaElement;
    area.value = ' Корисно ';
    area.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    $(el, 'rate-save')!.click();
    await fixture.whenStable();
    expect(rateTrainingEvent).toHaveBeenCalledTimes(1);
    expect(rateTrainingEvent).toHaveBeenCalledWith({ eventId: 'e1', body: { stars: 4, comment: 'Корисно' } });
    expect(text($(el, 'my-stars'))).toContain('4');
    expect($(el, 'rate-form')).toBeNull();
  });

  it('помилка збереження лишає введене; вимкнено: блока немає', async () => {
    const { el, fixture } = await render(MyRatings, { listMyTrainingRatings: () => of([mine]), rateTrainingEvent: () => status(409) });
    $(el, 'rate-open')!.click();
    await fixture.whenStable();
    $(el, 'star-2')!.click();
    await fixture.whenStable();
    $(el, 'rate-save')!.click();
    await fixture.whenStable();
    expect(($(el, 'star-2') as HTMLInputElement).checked).toBe(true);
    const off = await render(MyRatings, { listMyTrainingRatings: () => status(404) });
    expect(text(off.el)).toBe('');
    const failed = await render(MyRatings, { listMyTrainingRatings: () => status(500) });
    expect($(failed.el, 'rate-failed')).not.toBeNull();
  });

  it('координатор: мало оцінок сказано словами, коментарі лише з середнім', async () => {
    const few = await render(EventRating, { getTrainingEventRating: () => of({ minCount: 3, attended: 5, count: 2, average: null, comments: [] }) }, { eventId: 'e1' });
    expect(text($(few.el, 'er-count'))).toContain('2 з 5');
    expect($(few.el, 'er-few')).not.toBeNull();
    const full = await render(EventRating, { getTrainingEventRating: () => of({ minCount: 3, attended: 5, count: 3, average: 4.3, comments: ['Більше практики'] }) }, { eventId: 'e1' });
    expect(text($(full.el, 'er-average'))).toContain('4.3');
    expect(text($(full.el, 'er-comments'))).toBe('Більше практики');
  });

  it('сторінка за рік: види, заходи, приховане середнє й порожні стани', async () => {
    const event = { eventId: 'e1', title: null, heldOn: '2026-12-20', attended: 5, count: 2, average: null };
    const get = vi.fn(() => of({ year: 2026, minCount: 3, types: [{ courseId: 'c1', courseTitle: 'Охорона праці', attended: 5, count: 2, average: null, events: [event] }] }));
    const { el, fixture } = await render(TrainingRatings, { listTrainingRatings: get, getTrainingEventRating: () => of({ minCount: 3, attended: 5, count: 2, average: null, comments: [] }) });
    expect(text($(el, 'rt-average'))).toBe('замало оцінок');
    $(el, 'rt-event')!.click();
    await fixture.whenStable();
    expect(document.querySelector('[data-test="er-count"]')).not.toBeNull();
    const none = await render(TrainingRatings, { listTrainingRatings: () => of({ year: 2026, minCount: 3, types: [] }) });
    expect($(none.el, 'rt-empty')).not.toBeNull();
    expect($((await render(TrainingRatings, { listTrainingRatings: () => status(404) })).el, 'rt-off')).not.toBeNull();
    expect($((await render(TrainingRatings, { listTrainingRatings: () => status(500) })).el, 'rt-failed')).not.toBeNull();
  });
});
