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
  const search = vi.fn((params: { q: string }) => of(params.q ? [{ userId: '11111111-2222-3333-4444-555555555555', name: 'Тестовий Новачок' }] : []));
  async function setup() {
    add.mockClear(); deactivate.mockClear(); search.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace', 'psych.staff.manage']),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { listPsychStaff: () => of(staff), listPsychRetentionPending: () => of([{ id: 'c1', heldOn: '2023-12-20', purgeOn: '2026-12-20', status: 'final', isMine: true, staffId: 's1', topicCode: null }]),
          addPsychStaff: add, deactivatePsychStaff: deactivate, searchPsychStaffCandidates: search } }],
    });
    const fixture = TestBed.createComponent(StaffPage);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const click = async (sel: string, i = 0) => { (el.querySelectorAll(sel)[i] as HTMLElement).click(); fixture.detectChanges(); await fixture.whenStable(); };
    return { fixture, el, click };
  }

  it('склад і список до видалення; користувача для додавання обирають пошуком за іменем', async () => {
    const { fixture, el, click } = await setup();
    expect(el.textContent).toContain('Тестова Колега');
    expect(el.querySelector('[data-test="retention"]')?.textContent).toContain('20.12.2026');
    await click('[data-test="staff-add"]');
    vi.useFakeTimers();
    try {
      const confirm = () => el.querySelector('[data-test="staff-add-confirm"]') as HTMLButtonElement;
      expect(confirm().disabled).toBe(true);
      const q = el.querySelector('[data-test="staff-user-search"]') as HTMLInputElement;
      q.value = 'Т'; q.dispatchEvent(new Event('input')); vi.advanceTimersByTime(400); fixture.detectChanges();
      expect(search).not.toHaveBeenCalled();
      q.value = 'Тест'; q.dispatchEvent(new Event('input')); vi.advanceTimersByTime(400); fixture.detectChanges();
      expect(search).toHaveBeenCalledWith({ q: 'Тест' });
      (el.querySelector('[data-test="staff-user-hit"]') as HTMLButtonElement).click(); fixture.detectChanges();
      expect(confirm().disabled).toBe(false);
      confirm().click(); fixture.detectChanges();
      expect(add).toHaveBeenCalledWith({ body: { userId: '11111111-2222-3333-4444-555555555555', kind: 'psychologist', displayName: null } });
    } finally { vi.useRealTimers(); }
  });

  it('деактивація потребує підтвердження', async () => {
    const { click } = await setup();
    await click('[data-test="staff-deactivate"]', 1);
    expect(deactivate).not.toHaveBeenCalled();
    await click('[data-test="staff-deactivate-confirm"]');
    expect(deactivate).toHaveBeenCalledWith({ id: 's2' });
  });
});
