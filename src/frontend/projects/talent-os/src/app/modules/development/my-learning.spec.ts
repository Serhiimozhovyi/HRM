import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { assignmentFx, mineFx } from '../../../testing/development-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { DevelopmentFeatures } from './development-features';
import { MyLearning } from './my-learning';

describe('MyLearning', () => {
  function setup(api: Record<string, unknown>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.learning.self']), { provide: DevelopmentService, useValue: api }],
    });
    const fixture = TestBed.createComponent(MyLearning);
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

  it('групи «Призначено», «Рекомендовано», «Пройдено»; дедлайн, статус, посилання на LMS і кнопка «Почати» лише для рекомендованого', async () => {
    const { fixture, el } = setup({ getMyLearning: vi.fn(() => of(mineFx())) });
    await fixture.whenStable();
    const mandatory = Array.from(el.querySelectorAll('[data-test="group-mandatory"] [data-test="assignment-card"]'));
    expect(mandatory.length).toBe(2);
    expect(text(mandatory[0])).toContain('Охорона праці: щорічний інструктаж');
    expect(text(mandatory[0])).toContain('до 20.12.2026');
    expect(text(mandatory[0].querySelector('[data-test="status"]'))).toBe('Призначено');
    expect(mandatory[0].querySelector('[data-test="open-lms"]')?.getAttribute('href')).toBe('https://lms.example.com/course/1');
    expect(mandatory[0].querySelector('[data-test="start"]')).toBeNull();
    expect(text(mandatory[1].querySelector('[data-test="status"]'))).toBe('Прострочено');
    expect(mandatory[1].querySelector('[data-test="open-lms"]')).toBeNull();
    expect(el.querySelector('[data-test="overdue-notice"]')).not.toBeNull();
    const rec = el.querySelectorAll('[data-test="group-recommended"] [data-test="assignment-card"]');
    expect(rec.length).toBe(1);
    expect(rec[0].querySelector('[data-test="start"]')).not.toBeNull();
    expect(text(rec[0])).toContain('1,5 год');
    const done = el.querySelectorAll('[data-test="completion-row"]');
    expect(done.length).toBe(1);
    expect(text(done[0])).toContain('15.11.2026');
    expect(text(done[0])).toContain('4 год');
    expect(el.querySelector('[data-test="completions"] th:nth-child(4)')?.textContent).not.toContain('Оцінка');
  });

  it('«Почати» викликає сервер із id призначення й перезавантажує екран', async () => {
    const start = vi.fn(() => of(assignmentFx({ id: 'a3', status: 'in_progress' })));
    const get = vi.fn(() => of(mineFx()));
    const { fixture, el } = setup({ getMyLearning: get, startMyLearning: start });
    const toast = TestBed.inject(UiToastService);
    const success = vi.spyOn(toast, 'success');
    await fixture.whenStable();
    (el.querySelector('[data-test="start"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(start).toHaveBeenCalledWith({ id: 'a3' });
    expect(get).toHaveBeenCalledTimes(2);
    expect(success).toHaveBeenCalledWith('Курс розпочато.');
  });

  it('без зв\'язку з працівником — пояснення без даних (Q-33)', async () => {
    const { fixture, el } = setup({ getMyLearning: vi.fn(() => of(mineFx({ linked: false, name: null, position: null, mandatory: [], recommended: [], completed: [] }))) });
    await fixture.whenStable();
    expect(text(el.querySelector('[data-test="not-linked"]'))).toContain('не пов\'язано з працівником');
    expect(el.querySelector('[data-test="group-mandatory"]')).toBeNull();
  });

  it('404 (тогл вимкнено) — порожній стан і позначка вимкненого модуля', async () => {
    const { fixture, el } = setup({ getMyLearning: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="learning-off"]')).not.toBeNull();
    expect(TestBed.inject(DevelopmentFeatures).moduleOn()).toBe(false);
  });
});
