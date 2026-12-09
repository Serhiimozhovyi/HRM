import { TestBed } from '@angular/core/testing';
import { AiTasksService } from 'api';
import { of, throwError } from 'rxjs';
import { AI_TYPES, AiAvailability } from './ai-availability.service';

describe('AiAvailability', () => {
  const get = vi.fn();
  beforeEach(() => {
    get.mockReset();
    TestBed.configureTestingModule({ providers: [{ provide: AiTasksService, useValue: { getAiAvailability: get } }] });
  });

  it('кнопки лише для available; для питань — стан за предметом (вакансія без ПД, заявка із замком)', async () => {
    get.mockReturnValue(of({ types: [
      { type: AI_TYPES.resumeParse, subjectType: null, status: 'available' },
      { type: AI_TYPES.shortlist, subjectType: null, status: 'disabled' },
      { type: AI_TYPES.interviewQuestions, subjectType: null, status: 'not_approved' },
      { type: AI_TYPES.interviewQuestions, subjectType: 'vacancy', status: 'available' },
      { type: AI_TYPES.interviewQuestions, subjectType: 'application', status: 'not_approved' },
    ] }));
    const ai = TestBed.inject(AiAvailability);
    await ai.load();
    expect(ai.isAvailable(AI_TYPES.resumeParse)).toBe(true);
    expect(ai.isAvailable(AI_TYPES.shortlist)).toBe(false);
    expect(ai.isAvailable(AI_TYPES.interviewQuestions, 'vacancy')).toBe(true);
    expect(ai.status(AI_TYPES.interviewQuestions, 'application')).toBe('not_approved');
    expect(ai.status('unknown.type')).toBe('disabled');
  });

  it('запис предмета має перевагу над записом типу (бекенд віддає обидва для кожного предмета)', async () => {
    get.mockReturnValue(of({ types: [
      { type: AI_TYPES.interviewQuestions, subjectType: null, status: 'available' },
      { type: AI_TYPES.interviewQuestions, subjectType: 'vacancy', status: 'available' },
      { type: AI_TYPES.interviewQuestions, subjectType: 'application', status: 'not_approved' },
      { type: AI_TYPES.shortlist, subjectType: null, status: 'not_approved' },
      { type: AI_TYPES.shortlist, subjectType: 'vacancy', status: 'not_approved' },
    ] }));
    const ai = TestBed.inject(AiAvailability);
    await ai.load();
    expect(ai.isAvailable(AI_TYPES.interviewQuestions, 'vacancy')).toBe(true);
    expect(ai.isAvailable(AI_TYPES.interviewQuestions, 'application')).toBe(false);
    expect(ai.status(AI_TYPES.shortlist, 'vacancy')).toBe('not_approved');
  });

  it('помилка завантаження = AI недоступний (кнопок немає)', async () => {
    get.mockReturnValue(throwError(() => new Error('x')));
    const ai = TestBed.inject(AiAvailability);
    await ai.load();
    expect(ai.loaded()).toBe(true);
    expect(ai.isAvailable(AI_TYPES.resumeParse)).toBe(false);
  });

  it('refresh перечитує стан після 404/409', async () => {
    get.mockReturnValueOnce(of({ types: [{ type: AI_TYPES.shortlist, subjectType: null, status: 'available' }] }));
    const ai = TestBed.inject(AiAvailability);
    await ai.load();
    get.mockReturnValueOnce(of({ types: [{ type: AI_TYPES.shortlist, subjectType: null, status: 'disabled' }] }));
    await ai.refresh();
    expect(ai.isAvailable(AI_TYPES.shortlist)).toBe(false);
  });
});
