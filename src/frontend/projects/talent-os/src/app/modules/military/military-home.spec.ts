import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { MilitaryService } from 'api';
import { of, throwError } from 'rxjs';
import { militaryChange, militaryRecord, militarySummary, taskItem } from '../../../testing/control-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MilitaryHome } from './military-home';

describe('MilitaryHome', () => {
  function setup(perms: string[], over: Record<string, unknown> = {}) {
    const api = {
      getMilitarySummary: vi.fn(() => of(militarySummary())),
      listMilitaryRecords: vi.fn(() => of({ items: [militaryRecord(), militaryRecord({ id: 'm2', personName: 'Інша Вигадана', reserved: false, reservedUntil: null, daysLeft: null, steps: [], taskId: null, taskStage: null, serviceStatus: 'mobilized' })], nextCursor: null })),
      listMilitaryChanges: vi.fn(() => of({ items: [militaryChange()], nextCursor: null })),
      listMilitaryTasks: vi.fn(() => of({ items: [taskItem({ id: 'mt1', area: 'military', kind: 'military.reservation', kindName: 'Строк бронювання', stage: 'documents' })], nextCursor: null })),
      ...over,
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: MilitaryService, useValue: api }],
    });
    const fixture = TestBed.createComponent(MilitaryHome);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const clerk = ['hradmin.military.read', 'hradmin.military.handle', 'hradmin.military.import'];

  it('позначка доступу, плитки, реєстр з ланцюжком 60·30·14·7 і етапом; без кнопки «Звіт для ТЦК»', async () => {
    const { fixture, el } = setup(clerk);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="military-access"]')?.textContent).toContain('військово-обліковий стіл');
    expect(el.querySelector('[data-test="tile-liable"]')?.textContent).toContain('12');
    expect(el.querySelector('[data-test="military-last-check"]')?.textContent).toContain('строки бронювання перевірено · 10.12.2026');
    expect(el.querySelector('[data-test="tile-reserved"]')?.textContent).toContain('50 %');
    expect(el.querySelector('[data-test="tile-due"]')?.textContent).toContain('3');
    expect(el.querySelector('[data-test="military-import-link"]')).not.toBeNull();
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('Працівник Вигаданий');
    expect(rows[0].textContent).toContain('17.12.2026');
    expect(rows[0].querySelector('[data-test="record-left"]')?.textContent).toContain('7 дн');
    expect(Array.from(rows[0].querySelectorAll('[data-test="record-steps"] .chip')).map((c) => c.getAttribute('data-state'))).toEqual(['sent', 'sent', 'pending', 'pending']);
    expect(rows[0].querySelector('[data-test="record-stage"]')?.textContent).toContain('Документи зібрано');
    expect(rows[1].textContent).toContain('Мобілізований');
    expect(el.textContent).not.toContain('Звіт для ТЦК');
  });

  it('«відповідальний» без права імпорту не бачить кнопки імпорту; фільтри перезавантажують реєстр', async () => {
    const { fixture, api, el } = setup(['hradmin.military.read']);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="military-import-link"]')).toBeNull();
    const reserved = el.querySelector('[data-test="filter-reserved"]') as HTMLSelectElement;
    reserved.value = 'true';
    reserved.dispatchEvent(new Event('change'));
    expect(api.listMilitaryRecords).toHaveBeenLastCalledWith(expect.objectContaining({ reserved: true }), expect.anything());
    const due = el.querySelector('[data-test="filter-due"]') as HTMLSelectElement;
    due.value = '30';
    due.dispatchEvent(new Event('change'));
    expect(api.listMilitaryRecords).toHaveBeenLastCalledWith(expect.objectContaining({ reserved: true, dueWithin: 30 }), expect.anything());
    const q = el.querySelector('[data-test="filter-q"]') as HTMLInputElement;
    q.value = 'Виг';
    q.dispatchEvent(new Event('input'));
    (el.querySelector('[data-test="filter-apply"]') as HTMLButtonElement).click();
    expect(api.listMilitaryRecords).toHaveBeenLastCalledWith(expect.objectContaining({ q: 'Виг' }), expect.anything());
  });

  it('вкладка «Зміни»: журнал за тиждень зі значеннями «було → стало»', async () => {
    const { fixture, api, el } = setup(clerk);
    await fixture.whenStable();
    (el.querySelector('[data-test="tab-changes"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.listMilitaryChanges).toHaveBeenCalledWith(expect.objectContaining({ from: expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/), to: expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/) }), expect.anything());
    const row = el.querySelector('[data-test="change-row"]') as HTMLElement;
    expect(row.textContent).toContain('Змінено бронювання');
    expect(row.textContent).toContain('Без броні → Заброньовано');
    expect(row.textContent).toContain('— → 17.12.2026');
    expect(el.querySelector('[data-test="week-counts"]')?.textContent).toContain('Мобілізація: 1');
  });

  it('вкладка «Задачі»: військові задачі з етапом', async () => {
    const { fixture, api, el } = setup(clerk);
    await fixture.whenStable();
    (el.querySelector('[data-test="tab-tasks"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(api.listMilitaryTasks).toHaveBeenCalled();
    expect(el.querySelector('[data-test="task-kind"]')?.textContent).toContain('Строк бронювання');
    expect(el.querySelector('[data-test="task-stage"]')?.textContent).toContain('Документи зібрано');
  });

  it('розділ вимкнено (404): «Розділ вимкнено»', async () => {
    const { fixture, el } = setup(clerk, { getMilitarySummary: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="military-off"]')).not.toBeNull();
    expect(el.querySelector('[data-test="military-tiles"]')).toBeNull();
  });
});
