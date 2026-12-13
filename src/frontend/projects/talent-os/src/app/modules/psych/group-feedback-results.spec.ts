import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { GroupEventDto, PsychologyService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { GroupFeedbackResults } from './group-feedback-results';

@Component({ imports: [GroupFeedbackResults], template: `<app-group-feedback-results [event]="event()" />` })
class Host { readonly event = signal<GroupEventDto>({} as GroupEventDto); }

const base = { id: 'g1', status: 'held', feedbackClosesAt: '2026-12-17T08:00:00Z', feedbackClosedAt: null } as unknown as GroupEventDto;

describe('GroupFeedbackResults', () => {
  async function setup(event: GroupEventDto, result: unknown = null) {
    const get = vi.fn(() => of(result));
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), { provide: PsychologyService, useValue: { getPsychGroupFeedback: get } }],
    });
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.event.set(event);
    await fixture.whenStable();
    return { el: fixture.nativeElement as HTMLElement, get };
  }

  it('поки вікно відкрите — лише строк, без запиту й без кількості', async () => {
    const { el, get } = await setup(base);
    expect(el.querySelector('[data-test="feedback-open"]')).not.toBeNull();
    expect(el.querySelector('[data-test="feedback-count"]')).toBeNull();
    expect(get).not.toHaveBeenCalled();
  });

  it('після закриття — кількість, середня, розподіл і коментарі', async () => {
    const { el, get } = await setup({ ...base, feedbackClosedAt: '2026-12-17T08:01:00Z' } as GroupEventDto, {
      state: 'shown', closedAt: '2026-12-17T08:01:00Z', minGroup: 5, count: 9, avg: 4.22, distribution: [0, 0, 1, 5, 3], commentsState: 'shown', comments: ['Добре', 'Корисно'],
    });
    expect(get).toHaveBeenCalledWith({ id: 'g1' });
    expect(el.querySelector('[data-test="feedback-count"]')?.textContent?.trim()).toBe('9');
    expect(el.querySelector('[data-test="feedback-avg"]')?.textContent?.trim()).toBe('4.22');
    expect(el.querySelectorAll('[data-test="feedback-distribution"] li').length).toBe(5);
    expect(el.querySelectorAll('[data-test="feedback-comment"]').length).toBe(2);
  });

  it('замало відповідей — «недостатньо відповідей» без цифр; коментарі за порогом приховано', async () => {
    const closed = { ...base, feedbackClosedAt: '2026-12-17T08:01:00Z' } as GroupEventDto;
    const few = await setup(closed, { state: 'too_few', closedAt: '', minGroup: 5, count: null, avg: null, distribution: null, commentsState: 'none', comments: null });
    expect(few.el.querySelector('[data-test="feedback-too-few"]')).not.toBeNull();
    expect(few.el.querySelector('[data-test="feedback-count"]')).toBeNull();
    TestBed.resetTestingModule();
    const hidden = await setup(closed, { state: 'shown', closedAt: '', minGroup: 5, count: 6, avg: 3, distribution: [1, 1, 2, 1, 1], commentsState: 'too_few', comments: null });
    expect(hidden.el.querySelector('[data-test="feedback-comments-hidden"]')).not.toBeNull();
    expect(hidden.el.querySelector('[data-test="feedback-comment"]')).toBeNull();
    TestBed.resetTestingModule();
    const noDist = await setup(closed, { state: 'shown', closedAt: '', minGroup: 5, count: 6, avg: 3, distribution: null, commentsState: 'too_few', comments: null });
    expect(noDist.el.querySelector('[data-test="feedback-distribution"]')).toBeNull();
    expect(noDist.el.querySelector('[data-test="feedback-distribution-hidden"]')).not.toBeNull();
  });
});
