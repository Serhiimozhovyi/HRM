import { HttpErrorResponse } from '@angular/common/http';
import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAdminRowDto, LearningCourseDto, OrgService } from 'api';
import { firstValueFrom, of } from 'rxjs';
import { vi } from 'vitest';
import { provideFakeAuth, provideTestI18n } from './test-providers';

/** Спільне для тестів керування навчанням: вигадані записи, підміна API й дії на сторінці. */
export const PERM = {
  assign: 'development.assignment.manage', record: 'development.completion.record', read: 'development.catalog.read', manage: 'development.catalog.manage',
  program: 'development.program.manage', rule: 'development.rule.manage', lms: 'development.lms.import', events: 'development.events.manage',
};
export const conflict = () => new HttpErrorResponse({ status: 409, error: { code: 'concurrency', title: 'Запис змінено' } });
export const switchedOff = () => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } });
export const page = <T>(items: T[], extra: object = {}) => of({ items, nextCursor: null, ...extra });

export const course = (id: string, over: Partial<LearningCourseDto> = {}): LearningCourseDto => ({
  id, title: `Вигаданий курс ${id}`, provider: 'Тестовий центр', direction: 'safety', format: 'online', hours: 2, defaultDueDays: null, description: null, url: null,
  extRef: null, fromLms: false, source: 'hrm', status: 'active', archivedFromSourceAt: null, version: 5, ...over,
});
export const assignment = (id: string, over: Partial<LearningAdminRowDto> = {}): LearningAdminRowDto => ({
  id, courseId: 'c1', courseTitle: 'Вигаданий курс c1', departmentName: 'Тестовий підрозділ', displayStatus: 'assigned', status: 'assigned', dueOn: null, hasAccount: true,
  kind: 'recommended', lmsEnrolStatus: 'not_needed', personId: 'p1', personName: `Тест Працівник ${id}`, version: 7, ...over,
});

/** Довідники, які читають форми: один курс, одна людина, один підрозділ, одна посада. */
export function directoryApi() {
  return {
    listLearningCourses: vi.fn(() => page([course('c1')])),
    searchTrainingEventPeople: vi.fn(() => of([{ personId: 'p1', fullName: 'Тест Працівник', positionName: 'Агроном', departmentName: 'Тестовий підрозділ' }])),
    listTrainingEventDepartments: vi.fn(() => of([{ id: 'd1', name: 'Тестовий підрозділ', depth: 0 }])),
    listLearningPositions: vi.fn(() => of([{ id: 'pos1', name: 'Агроном', people: 3 }])),
  };
}

export async function mountAdmin(component: Type<unknown>, api: object, permissions: string[], query = '') {
  TestBed.configureTestingModule({ providers: [
    provideRouter([{ path: 'page', component }, { path: '**', children: [] }]), provideTestI18n(), provideFakeAuth(permissions),
    { provide: DevelopmentService, useValue: api }, { provide: OrgService, useValue: { listDepartments: vi.fn(() => of([])) } },
  ] });
  await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
  const harness = await RouterTestingHarness.create();
  await harness.navigateByUrl('/page' + query);
  const stable = () => harness.fixture.whenStable();
  await stable();
  const el = harness.fixture.nativeElement as HTMLElement;
  const $ = (key: string) => (el.querySelector<HTMLElement>(`[data-test="${key}"]`) ?? document.querySelector<HTMLElement>(`[data-test="${key}"]`));
  const change = async (key: string, value: string, event = 'change') => {
    const host = $(key)!;
    const field = (host.matches('input, select, textarea') ? host : host.querySelector('input'))! as HTMLInputElement;
    field.value = value;
    field.dispatchEvent(new Event(event));
    await stable();
  };
  return {
    el, $, stable, change, url: () => decodeURIComponent(TestBed.inject(Router).url),
    text: (key: string) => $(key)?.textContent ?? '',
    type: (key: string, value: string) => change(key, value, 'input'),
    click: async (key: string) => { $(key)!.click(); await stable(); },
    /** Кнопка надсилання форми стоїть поза формою, тож форму надсилаємо подією. */
    submit: async (key: string) => { $(key)!.dispatchEvent(new Event('submit', { cancelable: true })); await stable(); },
    openRow: async (n = 0) => { el.querySelectorAll<HTMLElement>('ui-data-table tbody tr')[n].click(); await stable(); },
    /** Вибрати перший знайдений запис у полі пошуку. */
    pick: async (key: string, query = 'тест') => {
      const input = $(key)!.querySelector<HTMLInputElement>('input')!;
      input.value = query;
      input.dispatchEvent(new Event('input'));
      await new Promise((r) => setTimeout(r, 300));
      await stable();
      $(key)!.querySelector<HTMLElement>('[data-test="pick-option"]')!.click();
      await stable();
    },
    check: async (key: string, id: string) => { $(key)!.querySelector<HTMLInputElement>(`[data-id="${id}"]`)!.click(); await stable(); },
  };
}
