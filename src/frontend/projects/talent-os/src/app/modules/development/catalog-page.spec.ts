import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of } from 'rxjs';
import { courseFx } from '../../../testing/development-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { CatalogPage } from './catalog-page';

describe('CatalogPage', () => {
  function setup(perms: string[], over: Record<string, unknown> = {}) {
    const api = {
      listLearningCourses: vi.fn(() => of({ items: [courseFx(), courseFx({ id: 'c2', title: 'Охорона праці', source: 'lms:test', fromLms: true, direction: 'safety', format: 'online', hours: 2 })], nextCursor: null })),
      createLearningCourse: vi.fn(() => of(courseFx())),
      updateLearningCourse: vi.fn(() => of(courseFx())),
      archiveLearningCourse: vi.fn(() => of(courseFx({ status: 'archived' }))),
      restoreLearningCourse: vi.fn(() => of(courseFx())),
      ...over,
    };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: DevelopmentService, useValue: api }] });
    const fixture = TestBed.createComponent(CatalogPage);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
  const type = (el: HTMLElement, sel: string, v: string) => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event('input')); };

  it('курс LMS позначено «з LMS» і без архівування; без дозволу керування кнопок немає', async () => {
    const { fixture, el } = setup(['development.catalog.read', 'development.catalog.manage']);
    await fixture.whenStable();
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].querySelector('[data-test="from-lms"]')).toBeNull();
    expect(rows[0].querySelector('[data-test="course-archive"]')).not.toBeNull();
    expect(text(rows[0])).toContain('8 год');
    expect(rows[1].querySelector('[data-test="from-lms"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-test="course-archive"]')).toBeNull();
    expect(rows[1].querySelector('[data-test="course-edit"]')).not.toBeNull();

    TestBed.resetTestingModule();
    const ro = setup(['development.catalog.read']);
    await ro.fixture.whenStable();
    expect(ro.el.querySelector('[data-test="course-create"]')).toBeNull();
    expect(ro.el.querySelector('[data-test="course-edit"]')).toBeNull();
  });

  it('створення курсу HRM: перевірка назви й https, потім POST із тілом форми', async () => {
    const { fixture, api, el } = setup(['development.catalog.read', 'development.catalog.manage']);
    await fixture.whenStable();
    (el.querySelector('[data-test="course-create"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('[data-test="course-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.createLearningCourse).not.toHaveBeenCalled();
    expect(text(el.querySelector('ui-dialog'))).toContain('Обов\'язкове поле');
    type(el, '[data-test="course-title"]', 'Курс Excel');
    type(el, '[data-test="course-url"]', 'http://insecure.example.com');
    (el.querySelector('[data-test="course-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(text(el.querySelector('ui-dialog'))).toContain('https://');
    type(el, '[data-test="course-url"]', 'https://example.com/c');
    type(el, '[data-test="course-hours"]', '2,5');
    (el.querySelector('[data-test="course-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.createLearningCourse).toHaveBeenCalledWith({ body: expect.objectContaining({ title: 'Курс Excel', url: 'https://example.com/c', hours: 2.5, format: 'online', direction: 'other', version: null }) });
  });

  it('редагування курсу LMS: поля вимкнені, до сервера йдуть лише напрям і строк за замовчуванням', async () => {
    const { fixture, api, el } = setup(['development.catalog.read', 'development.catalog.manage']);
    await fixture.whenStable();
    (el.querySelectorAll('[data-test="course-edit"]')[1] as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="lms-readonly"]')).not.toBeNull();
    expect((el.querySelector('[data-test="course-title"]') as HTMLInputElement).disabled).toBe(true);
    type(el, '[data-test="course-due-days"]', '45');
    (el.querySelector('[data-test="course-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.updateLearningCourse).toHaveBeenCalledWith({
      id: 'c2', body: { title: null, provider: null, format: null, hours: null, url: null, description: null, direction: 'safety', defaultDueDays: 45, version: 1 },
    });
  });

  it('архівування й відновлення курсу HRM', async () => {
    const { fixture, api, el } = setup(['development.catalog.read', 'development.catalog.manage']);
    await fixture.whenStable();
    (el.querySelector('[data-test="course-archive"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.archiveLearningCourse).toHaveBeenCalledWith({ id: 'c1' });
    expect(api.listLearningCourses).toHaveBeenCalledTimes(2);
  });
});
