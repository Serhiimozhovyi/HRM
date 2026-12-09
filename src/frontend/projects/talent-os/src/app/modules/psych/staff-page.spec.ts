import { TestBed } from '@angular/core/testing';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { StaffPage } from './staff-page';

const staff = [
  { id: 's1', userId: 'u1', kind: 'lead', displayName: 'Тестовий Головний', formats: ['online'], officeLocation: null, about: null, active: true },
  { id: 's2', userId: 'u2', kind: 'psychologist', displayName: 'Тестова Колега', formats: ['in_person', 'phone'], officeLocation: null, about: null, active: true },
];

describe('StaffPage', () => {
  const add = vi.fn(() => of(staff[1]));
  const deactivate = vi.fn(() => of(undefined));
  async function setup() {
    add.mockClear(); deactivate.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace', 'psych.staff.manage']),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { listPsychStaff: () => of(staff), listPsychRetentionPending: () => of([{ id: 'c1', heldOn: '2023-12-20', purgeOn: '2026-12-20', status: 'final', isMine: true, staffId: 's1', topicCode: null }]),
          addPsychStaff: add, deactivatePsychStaff: deactivate } }],
    });
    const fixture = TestBed.createComponent(StaffPage);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (sel: string, i = 0) => { (el.querySelectorAll(sel)[i] as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click };
  }

  it('склад і список до видалення; додавання лише з коректним UUID користувача', async () => {
    const { fixture, el, click } = await setup();
    expect(el.textContent).toContain('Тестова Колега');
    expect(el.querySelector('[data-test="retention"]')?.textContent).toContain('20.12.2026');
    await click('[data-test="staff-add"]');
    const id = el.querySelector('[data-test="staff-user-id"]') as HTMLInputElement;
    const confirm = () => el.querySelector('[data-test="staff-add-confirm"]') as HTMLButtonElement;
    id.value = 'не-uuid'; id.dispatchEvent(new Event('input')); fixture.detectChanges();
    expect(confirm().disabled).toBe(true);
    id.value = '11111111-2222-3333-4444-555555555555'; id.dispatchEvent(new Event('input')); fixture.detectChanges();
    await click('[data-test="staff-add-confirm"]');
    expect(add).toHaveBeenCalledWith({ body: { userId: '11111111-2222-3333-4444-555555555555', kind: 'psychologist', displayName: null } });
  });

  it('деактивація потребує підтвердження', async () => {
    const { click } = await setup();
    await click('[data-test="staff-deactivate"]', 1);
    expect(deactivate).not.toHaveBeenCalled();
    await click('[data-test="staff-deactivate-confirm"]');
    expect(deactivate).toHaveBeenCalledWith({ id: 's2' });
  });
});
