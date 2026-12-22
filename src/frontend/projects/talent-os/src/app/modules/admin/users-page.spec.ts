import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AccessService, AccessUserDto, OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { UsersPage } from './users-page';

// Лише вигадані дані.
const user = (over: Partial<AccessUserDto> = {}): AccessUserDto => ({
  id: 'u1', name: 'Вигадана Людина', email: 'fake@example.test', isActive: true, isMe: false, linkedToEmployee: true,
  roles: [{ assignmentId: 'a1', roleCode: 'employee', roleName: 'Працівник', scope: 'own', rootDepartmentId: null, rootDepartmentName: null, canRevoke: true }], ...over,
});
const api = { searchAccessUsers: vi.fn(), listAssignableRoles: vi.fn(), assignRole: vi.fn(), revokeRole: vi.fn() };
const org = { listDepartments: vi.fn() };
const toast = { success: vi.fn(), error: vi.fn() };
const $ = (test: string) => document.body.querySelector<HTMLElement>(`[data-test="${test}"]`);

beforeEach(() => {
  for (const f of [...Object.values(api), org.listDepartments, toast.success, toast.error]) f.mockReset();
  api.searchAccessUsers.mockReturnValue(of({ items: [user()], nextOffset: null }));
  api.listAssignableRoles.mockReturnValue(of([{ code: 'hrbp', name: 'HRBP', canAll: false }, { code: 'cnb', name: 'C&B', canAll: true }]));
  api.assignRole.mockReturnValue(of(undefined));
  api.revokeRole.mockReturnValue(of(undefined));
  org.listDepartments.mockReturnValue(of([{ id: 'e', name: 'Підприємство', parentId: null, path: '', headName: null }, { id: 'd', name: 'Відділ', parentId: 'e', path: '', headName: null }]));
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['access.assignment.write', 'org.department.read']),
      { provide: AccessService, useValue: api }, { provide: OrgService, useValue: org }, { provide: UiToastService, useValue: toast }],
  });
});

async function open() {
  const f = TestBed.createComponent(UsersPage);
  document.body.appendChild(f.nativeElement as HTMLElement);
  await f.whenStable();
  $('users-open')?.click();
  await f.whenStable();
  const pick = async (test: string, value: string) => {
    const el = $(test) as HTMLSelectElement;
    el.value = value;
    el.dispatchEvent(new Event('change'));
    await f.whenStable();
  };
  return { f, pick };
}
const options = (test: string) => [...($(test) as HTMLSelectElement).options].map((o) => o.value).filter(Boolean);

describe('Користувачі й ролі (БВ-22)', () => {
  it('призначає роль на підприємство; «усі підрозділи» — лише де сервер дозволяє', async () => {
    const { f, pick } = await open();
    await pick('user-new-role', 'hrbp');
    expect(options('user-new-scope')).not.toContain('all');
    await pick('user-new-scope', 'enterprise');
    expect((($('user-assign')) as HTMLButtonElement).disabled).toBe(true);
    expect(options('user-new-root')).toEqual(['e']);
    await pick('user-new-root', 'e');
    $('user-assign')!.click();
    await f.whenStable();
    expect(api.assignRole).toHaveBeenCalledWith({ body: { userId: 'u1', roleCode: 'hrbp', scope: 'enterprise', rootDepartmentId: 'e' } }, expect.anything());
    expect(api.searchAccessUsers).toHaveBeenCalledTimes(2);
    await pick('user-new-role', 'cnb');
    expect(options('user-new-scope')).toContain('all');
  });

  it('знімає роль лише після підтвердження', async () => {
    const { f } = await open();
    $('user-revoke')!.click();
    await f.whenStable();
    expect(api.revokeRole).not.toHaveBeenCalled();
    $('user-revoke-yes')!.click();
    await f.whenStable();
    expect(api.revokeRole).toHaveBeenCalledWith({ id: 'a1' }, expect.anything());
  });

  it('власні ролі й ролі без права зняти не змінюються', async () => {
    api.searchAccessUsers.mockReturnValue(of({ items: [user({ isMe: true, roles: [{ ...user().roles[0], canRevoke: false }] })], nextOffset: null }));
    await open();
    expect($('user-me')).toBeTruthy();
    expect($('user-revoke')).toBeNull();
    expect($('user-assign')).toBeNull();
  });

  it('вимкнений розділ — пояснення замість списку', async () => {
    api.searchAccessUsers.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    await open();
    expect($('users-off')).toBeTruthy();
  });
});
