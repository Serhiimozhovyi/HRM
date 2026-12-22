import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { AccessChangeItemDto, HrEventsService } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { provideTestI18n } from '../../../testing/test-providers';
import { ManagerInbox } from '../manager/manager-common';
import { AccessChanges } from './access-changes';

const item = (over: Partial<AccessChangeItemDto> = {}): AccessChangeItemDto => ({
  id: 'e1', number: 'HE-000001', personName: 'Працівник Вигаданий', departmentName: 'Склад', targetDepartmentName: 'Продажі', targetPositionName: 'Менеджер',
  effectiveDate: '2026-12-21', temporaryUntil: null, status: 'open', dueOn: '2026-12-22', overdue: true, doneAt: null, doneByName: null, version: 7, ...over,
});

async function mount(over: Record<string, unknown> = {}) {
  const api = { listAccessChanges: vi.fn(() => of({ items: [item()], nextCursor: null })), completeAccessChange: vi.fn(() => of(item({ status: 'done' }))), ...over };
  const toast = { success: vi.fn(), error: vi.fn() };
  const inbox = { refresh: vi.fn(() => Promise.resolve()) };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), { provide: HrEventsService, useValue: api }, { provide: UiToastService, useValue: toast }, { provide: ManagerInbox, useValue: inbox }],
  });
  const f = TestBed.createComponent(AccessChanges);
  await f.whenStable();
  const el = f.nativeElement as HTMLElement;
  const click = async (s: string) => { el.querySelector<HTMLButtonElement>(s)!.click(); await f.whenStable(); };
  return { el, api, toast, inbox, click };
}

describe('AccessChanges (БВ-2)', () => {
  it('показує, кого й куди переводять, і закриває задачу після підтвердження', async () => {
    const { el, api, inbox, click } = await mount();
    expect(el.textContent).toContain('Працівник Вигаданий');
    expect(el.textContent).toContain('Продажі');
    expect(el.textContent).toContain('Прострочено');
    await click('[data-test="done"]');
    expect(api.completeAccessChange).not.toHaveBeenCalled();
    await click('[data-test="confirm"]');
    expect(api.completeAccessChange).toHaveBeenCalledWith({ id: 'e1', body: { version: 7 } }, expect.anything());
    expect(inbox.refresh).toHaveBeenCalled();
    expect(el.querySelector('[data-test="empty"]')).not.toBeNull();
  });

  it('409: пояснення сервера й оновлений список', async () => {
    const error = new HttpErrorResponse({ status: 409, error: { code: 'access_change_closed', title: 'Доступи вже позначено як змінені' } });
    const { api, toast, click } = await mount({ completeAccessChange: vi.fn(() => throwError(() => error)) });
    await click('[data-test="done"]');
    await click('[data-test="confirm"]');
    expect(toast.error).toHaveBeenCalledWith('Доступи вже позначено як змінені');
    expect(api.listAccessChanges).toHaveBeenCalledTimes(2);
  });

  it('вимкнена функція і збій мають різні пояснення; фільтр просить виконані', async () => {
    const off = await mount({ listAccessChanges: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    expect(off.el.querySelector('[data-test="off"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const failed = await mount({ listAccessChanges: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 500 }))) });
    expect(failed.el.querySelector('[data-test="retry"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const ok = await mount();
    await ok.click('[data-test="show-done"]');
    expect(ok.api.listAccessChanges).toHaveBeenLastCalledWith({ status: 'done', cursor: undefined }, expect.anything());
  });
});
