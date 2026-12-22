import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ManagerCabinetService, ManagerPeopleDto } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ManagerPeople } from './manager-people';

const dto = (over: Partial<ManagerPeopleDto> = {}): ManagerPeopleDto => ({
  asOf: '2026-12-10', minGroup: 5,
  adaptation: { active: 4, overdue: 1, withoutMentor: 2, decisionDue: 0, early: [
    { days: 90, state: 'hidden', percent: null, left: null, hired: null }, { days: 183, state: 'shown', percent: 20, left: 2, hired: 10 }] },
  succession: { keyPositions: 2, covered: 1, readyNow: 1, items: [
    { keyPositionId: 'k1', positionName: 'Головний агроном', departmentName: 'Елеватор', successors: 1, readyNow: 1, inOneYear: 0, later: 0 },
    { keyPositionId: 'k2', positionName: 'Інженер', departmentName: 'Склад', successors: 0, readyNow: 0, inOneYear: 0, later: 0 }] },
  learning: { employees: 20, assigned: 3, inProgress: 5, completed: 7, overdue: 1, mandatoryCompletionPercent: 80 }, ...over,
});

async function mount(getManagerPeople: unknown): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['manager.cabinet.read']), { provide: ManagerCabinetService, useValue: { getManagerPeople } }] });
  const fixture = TestBed.createComponent(ManagerPeople);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}
const text = (e: Element | null) => (e?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('ManagerPeople', () => {
  it('показує три блоки, малу групу приховано, посаду без наступника позначено', async () => {
    const el = await mount(() => of(dto()));
    const a = text(el.querySelector('[data-test="people-adaptation"]'));
    expect(a).toContain('Зараз адаптуються: 4');
    expect(a).toContain('Пішли за перші 90 днів: приховано');
    expect(a).toContain('Пішли за перші 183 днів: 2 з 10');
    const rows = el.querySelectorAll('[data-test="key-position"]');
    expect(rows.length).toBe(2);
    expect(text(rows[0])).not.toContain('немає наступника');
    expect(text(rows[1])).toContain('немає наступника');
    expect(text(el.querySelector('[data-test="people-learning"]'))).toContain('80%');
  });

  it('без дозволів джерел блоків немає; вимкнений показник плинності пояснено', async () => {
    let el = await mount(() => of(dto({ succession: null, learning: null, adaptation: null })));
    expect(el.querySelector('[data-test="people-empty"]')).not.toBeNull();
    TestBed.resetTestingModule();
    el = await mount(() => of(dto({ succession: null, adaptation: { active: 0, overdue: 0, withoutMentor: 0, decisionDue: 0, early: null } })));
    expect(el.querySelector('[data-test="early-off"]')).not.toBeNull();
    expect(el.querySelector('[data-test="people-succession"]')).toBeNull();
  });

  it('вимкнено й помилка: різні стани', async () => {
    let el = await mount(() => throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } })));
    expect(el.querySelector('[data-test="people-off"]')).not.toBeNull();
    TestBed.resetTestingModule();
    el = await mount(() => throwError(() => new HttpErrorResponse({ status: 500 })));
    expect(el.querySelector('[data-test="people-failed"]')).not.toBeNull();
  });
});
