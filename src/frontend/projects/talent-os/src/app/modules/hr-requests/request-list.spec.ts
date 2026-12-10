import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrRequestsService } from 'api';
import { of, throwError } from 'rxjs';
import { hrListItem } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RequestList } from './request-list';

describe('RequestList', () => {
  function setup(list: ReturnType<typeof vi.fn>, perms: string[]) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: HrRequestsService, useValue: { listHrRequests: list } }],
    });
    return TestBed.createComponent(RequestList);
  }

  it('керівник: лише вкладка «Мої», кнопка «Новий запит», рядки зі статусом, строком і позначкою очікування', async () => {
    const list = vi.fn(() => of({ items: [hrListItem({ overdue: true, awaiting: 'initiator' }), hrListItem({ id: 'r2', status: 'approved', typeCode: 'salary_change', typeName: 'Зміна окладу' })], nextCursor: null }));
    const fixture = setup(list, ['hradmin.request.read', 'hradmin.request.create']);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelectorAll('[role="tab"]').length).toBe(1);
    expect(el.querySelector('[data-test="request-new"]')).not.toBeNull();
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ view: 'mine' }), expect.anything());
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('HR-000001');
    expect(el.textContent).toContain('На погодженні');
    expect(el.textContent).toContain('Погоджено');
    expect(el.textContent).toContain('20.12.2026');
    expect(el.querySelector('[data-test="row-overdue"]')).not.toBeNull();
    expect(el.querySelector('[data-test="row-awaiting"]')?.textContent).toContain('очікує відповіді ініціатора');
  });

  it('кадровик: черга за замовчуванням, три вкладки, без кнопки створення; фільтр і вкладка перезавантажують список', async () => {
    const list = vi.fn(() => of({ items: [hrListItem({ handlerUserId: 'h1' })], nextCursor: 'k' }));
    const fixture = setup(list, ['hradmin.request.read', 'hradmin.request.handle']);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelectorAll('[role="tab"]').length).toBe(3);
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ view: 'queue' }), expect.anything());
    expect(el.querySelector('[data-test="request-new"]')).toBeNull();
    expect(el.querySelector('[data-test="row-claimed"]')).not.toBeNull();
    expect(el.querySelector('.more-btn')).not.toBeNull();

    const status = el.querySelector('[data-test="filter-status"]') as HTMLSelectElement;
    status.value = 'approved';
    status.dispatchEvent(new Event('change'));
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ view: 'queue', status: 'approved', cursor: undefined }), expect.anything());
    (el.querySelector('[data-test="tab-mine"]') as HTMLButtonElement).click();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ view: 'mine', status: 'approved' }), expect.anything());
  });

  it('модуль вимкнено (404): повідомлення «Розділ вимкнено»', async () => {
    const list = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    const fixture = setup(list, ['hradmin.request.read']);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('[data-test="requests-off"]')).not.toBeNull();
    expect(el.querySelector('ui-data-table')).toBeNull();
  });
});
