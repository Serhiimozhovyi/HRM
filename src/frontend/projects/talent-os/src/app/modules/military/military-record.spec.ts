import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { MilitaryService } from 'api';
import { of, throwError } from 'rxjs';
import { militaryCard } from '../../../testing/control-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MilitaryRecord } from './military-record';

describe('MilitaryRecord', () => {
  function setup(get: ReturnType<typeof vi.fn>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.military.read']), { provide: MilitaryService, useValue: { getMilitaryRecord: get } }],
    });
    const fixture = TestBed.createComponent(MilitaryRecord);
    fixture.componentRef.setInput('id', 'm1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('картка показує розшифровані реквізити, ланцюжок, задачі з етапом і журнал змін', async () => {
    const get = vi.fn(() => of(militaryCard()));
    const { fixture, el } = setup(get);
    await fixture.whenStable();
    expect(get).toHaveBeenCalledWith({ id: 'm1' }, expect.anything());
    expect(el.querySelector('[data-test="record-title"]')?.textContent).toContain('Працівник Вигаданий');
    expect(el.querySelector('[data-test="record-sensitive"]')?.textContent).toContain('журнал доступу');
    expect(el.querySelector('[data-test="record-tcc"]')?.textContent).toContain('Тестовий ТЦК');
    expect(el.querySelector('[data-test="record-ref"]')?.textContent).toContain('Рішення № 1');
    expect(el.querySelector('[data-test="record-until"]')?.textContent).toContain('17.12.2026');
    expect(el.querySelector('[data-test="record-chain"]')?.textContent).toContain('60 · задача кадровику');
    expect(el.querySelector('[data-test="record-tasks"]')?.textContent).toContain('Документи зібрано');
    expect(el.querySelector('[data-test="record-task-link"]')?.getAttribute('href')).toBe('/military/tasks/mt1');
    expect(el.querySelector('[data-test="record-journal"]')?.textContent).toContain('Заброньовано');
  });

  it('чужий підрозділ чи вилучений запис (404): порожній стан без даних', async () => {
    const { fixture, el } = setup(vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))));
    await fixture.whenStable();
    expect(el.querySelector('[data-test="record-not-found"]')).not.toBeNull();
    expect(el.querySelector('[data-test="record-details"]')).toBeNull();
  });
});
