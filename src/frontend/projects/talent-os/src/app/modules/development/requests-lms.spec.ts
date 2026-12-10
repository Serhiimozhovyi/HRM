import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { courseFx, importReportFx, lmsStatusFx, requestFx } from '../../../testing/development-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { LmsPage } from './lms-page';
import { LearningRequestCard } from './request-card';
import { RequestsPage } from './requests-page';

const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLElement).click();

describe('RequestsPage', () => {
  it('черга нових запитів із посиланням на картку; вкладка передає статус', async () => {
    const api = { listLearningRequests: vi.fn(() => of({ items: [requestFx(), requestFx({ id: 'r2', hrRequestNumber: 'HR-000124', overdue: true })] })) };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.request.handle']), { provide: DevelopmentService, useValue: api }] });
    const fixture = TestBed.createComponent(RequestsPage);
    const el = fixture.nativeElement as HTMLElement;
    await fixture.whenStable();
    expect(api.listLearningRequests).toHaveBeenLastCalledWith({ status: 'new' }, expect.anything());
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].querySelector('[data-test="request-link"]')?.getAttribute('href')).toBe('/development/requests/r1');
    expect(text(rows[0])).toContain('Курс бухгалтера');
    expect(rows[1].querySelector('[data-test="request-overdue"]')).not.toBeNull();
    click(el, '[data-test="tab-returned"]');
    await fixture.whenStable();
    expect(api.listLearningRequests).toHaveBeenLastCalledWith({ status: 'returned' }, expect.anything());
  });

  it('запити HR вимкнено (404) — порожній стан', async () => {
    const api = { listLearningRequests: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.request.handle']), { provide: DevelopmentService, useValue: api }] });
    const fixture = TestBed.createComponent(RequestsPage);
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-test="requests-off"]')).not.toBeNull();
  });
});

describe('LearningRequestCard', () => {
  function setup(over: Record<string, unknown> = {}) {
    const api = {
      getLearningRequest: vi.fn(() => of(requestFx())),
      assignLearningRequest: vi.fn(() => of(requestFx({ status: 'assigned', assignmentId: 'a9' }))),
      returnLearningRequest: vi.fn(() => of(requestFx({ status: 'returned' }))),
      listLearningCourses: vi.fn(() => of({ items: [courseFx()], nextCursor: null })),
      ...over,
    };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.request.handle']), { provide: DevelopmentService, useValue: api }] });
    const fixture = TestBed.createComponent(LearningRequestCard);
    fixture.componentRef.setInput('id', 'r1');
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }

  it('картка: дані запиту, посилання на запит HR; новий курс HRM попередньо заповнено назвою й провайдером із запиту', async () => {
    const { fixture, api, el } = setup();
    const toast = TestBed.inject(UiToastService);
    const success = vi.spyOn(toast, 'success');
    await fixture.whenStable();
    expect(el.querySelector('[data-test="hr-request-link"]')?.getAttribute('href')).toBe('/hr-requests/h1');
    expect(text(el.querySelector('[data-test="request-program"]'))).toBe('Курс бухгалтера');
    expect(text(el.querySelector('[data-test="request-card"]'))).toContain('10.01.2027 — 20.01.2027');
    click(el, '[data-test="request-assign"]');
    await fixture.whenStable();
    click(el, '[data-test="mode-new"]');
    await fixture.whenStable();
    expect((el.querySelector('[data-test="new-title"]') as HTMLInputElement).value).toBe('Курс бухгалтера');
    expect((el.querySelector('[data-test="new-provider"]') as HTMLInputElement).value).toBe('Навчальний центр');
    expect((el.querySelector('[data-test="assign-due-on"]') as HTMLInputElement).value).toBe('2027-01-20');
    click(el, '[data-test="assign-confirm"]');
    await fixture.whenStable();
    expect(api.assignLearningRequest).toHaveBeenCalledWith({
      id: 'r1',
      body: { courseId: null, dueOn: '2027-01-20', newCourse: expect.objectContaining({ title: 'Курс бухгалтера', provider: 'Навчальний центр', format: 'external' }) },
    }, expect.anything());
    expect(success).toHaveBeenCalled();
    expect(text(el.querySelector('[data-test="request-status"]'))).toBe('Призначено');
    expect(el.querySelector('[data-test="request-assign"]')).toBeNull();
  });

  it('призначення курсу з каталогу вимагає вибору курсу', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    click(el, '[data-test="request-assign"]');
    await fixture.whenStable();
    click(el, '[data-test="assign-confirm"]');
    await fixture.whenStable();
    expect(api.assignLearningRequest).not.toHaveBeenCalled();
    await new Promise((r) => setTimeout(r, 300));
    await fixture.whenStable();
    const select = el.querySelector('[data-test="course-select"]') as HTMLSelectElement;
    select.value = 'c1';
    select.dispatchEvent(new Event('change'));
    click(el, '[data-test="assign-confirm"]');
    await fixture.whenStable();
    expect(api.assignLearningRequest).toHaveBeenCalledWith({ id: 'r1', body: { courseId: 'c1', dueOn: '2027-01-20', newCourse: null } }, expect.anything());
  });

  it('«Повернути кадровику» просить підтвердження, викликає сервер і повертає до черги', async () => {
    const { fixture, api, el } = setup();
    const nav = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    await fixture.whenStable();
    click(el, '[data-test="request-return"]');
    await fixture.whenStable();
    expect(api.returnLearningRequest).not.toHaveBeenCalled();
    click(el, '[data-test="return-confirm"]');
    await fixture.whenStable();
    expect(api.returnLearningRequest).toHaveBeenCalledWith({ id: 'r1' });
    expect(nav).toHaveBeenCalledWith('/development/requests');
  });

  it('чужий або відсутній запит (404) — «не знайдено»', async () => {
    const { fixture, el } = setup({ getLearningRequest: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="request-not-found"]')).not.toBeNull();
  });
});

describe('LmsPage', () => {
  function setup(over: Record<string, unknown> = {}) {
    const api = {
      getLmsStatus: vi.fn(() => of(lmsStatusFx())),
      listLmsExchanges: vi.fn(() => of({ items: [{ id: 'x1', adapter: 'manual', source: 'file', kind: 'import', startedAt: '2026-12-10T08:00:00Z', finishedAt: null, dryRun: false, created: 3, updated: 0, archived: 0, restored: 0, rejected: 1 }], nextCursor: null })),
      importLms: vi.fn(() => of(importReportFx())),
      exportLmsPendingEnrolments: vi.fn(() => of(new Blob(['x']))),
      markLmsEnrolmentsDone: vi.fn(() => of({ marked: 3 })),
      pullLms: vi.fn(() => of(importReportFx({ dryRun: false }))),
      ...over,
    };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.lms.import']), { provide: DevelopmentService, useValue: api }] });
    URL.createObjectURL = vi.fn(() => 'blob:test');
    URL.revokeObjectURL = vi.fn();
    const fixture = TestBed.createComponent(LmsPage);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  function pickFile(el: HTMLElement, name = 'lms.csv'): File {
    const input = el.querySelector('[data-test="lms-file"]') as HTMLInputElement;
    const file = new File(['x'], name);
    Object.defineProperty(input, 'files', { value: { item: () => file }, configurable: true });
    input.dispatchEvent(new Event('change'));
    return file;
  }

  it('стан адаптера, лічильники й журнал обмінів', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    expect(text(el.querySelector('[data-test="lms-adapter"]'))).toBe('manual');
    expect(text(el.querySelector('[data-test="cnt-pending"]'))).toContain('3');
    expect(text(el.querySelector('[data-test="cnt-no-learner"]'))).toContain('1');
    expect(el.querySelector('[data-test="lms-pull"]')).toBeNull();
    const rows = el.querySelectorAll('[data-test="exchange-row"]');
    expect(rows.length).toBe(1);
    expect(text(rows[0])).toContain('Імпорт файлу');
  });

  it('імпорт у два кроки: пробний запуск не зберігає, «Застосувати» доступне лише після перевірки', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    click(el, '[data-test="lms-check"]');
    await fixture.whenStable();
    expect(api.importLms).not.toHaveBeenCalled();
    expect(text(el)).toContain('Оберіть файл');
    const file = pickFile(el);
    const dataset = el.querySelector('[data-test="lms-dataset"]') as HTMLSelectElement;
    dataset.value = 'courses';
    dataset.dispatchEvent(new Event('change'));
    expect((el.querySelector('[data-test="lms-apply"]') as HTMLButtonElement).disabled).toBe(true);
    click(el, '[data-test="lms-check"]');
    await fixture.whenStable();
    expect(api.importLms).toHaveBeenCalledWith({ body: { file }, dryRun: true, dataset: 'courses' }, expect.anything());
    expect(text(el.querySelector('[data-test="lms-dry-note"]'))).toContain('нічого не збережено');
    expect(text(el.querySelector('[data-test="lms-check-report"] [data-test="cnt-created"]'))).toBe('3');
    click(el, '[data-test="lms-apply"]');
    await fixture.whenStable();
    expect(api.importLms).toHaveBeenLastCalledWith({ body: { file }, dataset: 'courses' }, expect.anything());
    expect(el.querySelector('[data-test="lms-report"]')).not.toBeNull();
  });

  it('409 confirmation_required: показує підтвердження, застосування лише з прапорцем і confirmArchive', async () => {
    const conflict = importReportFx({ confirmationRequired: true, archived: 6 });
    const importLms = vi.fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409, error: conflict })))
      .mockReturnValue(of(importReportFx({ dryRun: false, archived: 6 })));
    const { fixture, el } = setup({ importLms });
    await fixture.whenStable();
    const file = pickFile(el, 'lms.xlsx');
    click(el, '[data-test="lms-check"]');
    await fixture.whenStable();
    expect(text(el.querySelector('[data-test="lms-confirm-text"]'))).toContain('6');
    const apply = el.querySelector('[data-test="lms-apply"]') as HTMLButtonElement;
    expect(apply.disabled).toBe(true);
    const check = el.querySelector('[data-test="lms-confirm-check"]') as HTMLInputElement;
    check.checked = true;
    check.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(apply.disabled).toBe(false);
    apply.click();
    await fixture.whenStable();
    expect(importLms).toHaveBeenLastCalledWith({ body: { file }, confirmArchive: true }, expect.anything());
  });

  it('звіт показує лише коди помилок рядків', async () => {
    const report = importReportFx({ rejected: 1, errors: [{ sheet: 'completions', row: 4, code: 'learner_not_matched' }] });
    const { fixture, el } = setup({ importLms: vi.fn(() => of(report)) });
    await fixture.whenStable();
    pickFile(el);
    click(el, '[data-test="lms-check"]');
    await fixture.whenStable();
    const err = el.querySelector('[data-test="lms-error"]');
    expect(text(err)).toBe('completions4учня не зіставлено');
  });

  it('очікує запису: вивантаження за видом і «Внесено в LMS»', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    click(el, '[data-test="enrol-export"]');
    await fixture.whenStable();
    expect(api.exportLmsPendingEnrolments).toHaveBeenCalledWith({ kind: 'enrol' });
    expect(URL.createObjectURL).toHaveBeenCalled();
    click(el, '[data-test="enrol-done"]');
    await fixture.whenStable();
    expect(api.markLmsEnrolmentsDone).toHaveBeenCalledWith({ body: { kind: 'enrol', ids: null } });
    expect(api.getLmsStatus).toHaveBeenCalledTimes(2);
  });

  it('адаптер із синхронізацією показує «Синхронізувати зараз»', async () => {
    const { fixture, api, el } = setup({ getLmsStatus: vi.fn(() => of(lmsStatusFx({ adapter: 'stub', pullCourses: true, pullCompletions: true, enrol: true, syncOn: true }))) });
    await fixture.whenStable();
    click(el, '[data-test="lms-pull"]');
    await fixture.whenStable();
    expect(api.pullLms).toHaveBeenCalledWith({}, expect.anything());
  });
});
